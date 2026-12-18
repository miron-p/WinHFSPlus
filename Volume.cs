using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

sealed class Entry {
    public uint Id, Parent, Created, Modified, ChildCount;
    public string Name,OriginalName,UnsupportedReason;
    public bool Aliased;
    public int InternalCount;
    public string CatalogName {get{return OriginalName??Name;}}
    public bool Directory, Unsupported, Invisible;
    public bool MacHidden {get{return Invisible || CatalogName.StartsWith(".",StringComparison.Ordinal);}}
    public long Size,Mapped,InlineAt=-1;
    public byte[] Inline,FinderBytes;
    public Entry ResourceEntry, Inode, Packed;
    public uint LinkRef, Codec, Owner, Group, Changed, Accessed, Backup, Special;
    public int Mode, Flags;
    public long Table,PayloadEnd;
    public Entry Content {get{return Inode??this;}}
    internal void ReleaseIndex() {children=null;}
#if WRITE_LAB
    public long Record;
#endif
    public List<Tuple<long,long>> Runs = new List<Tuple<long,long>>();
    // Catalog children are immutable once loaded. A lab commit creates a new Volume.
    internal Entry[] Listing;
    SortedDictionary<string,Entry> children;
    public SortedDictionary<string,Entry> Children {
        get {return children??(children=new SortedDictionary<string,Entry>(StringComparer.OrdinalIgnoreCase));}
    }
}

sealed partial class Volume {
    readonly Stream source;
    readonly long origin;
    readonly Dictionary<uint,Entry> nodes = new Dictionary<uint,Entry>();
    public long Capacity, Free, Block;
    public int Skipped;
    public bool Journaled;
    public string VolumeId;
    public Entry Root { get { lock(indexLock) return nodes[2]; } }

    static int U16(byte[] b,int i) { return b[i]*256+b[i+1]; }
    static uint U32(byte[] b,int i) { return ((uint)U16(b,i)<<16) | (uint)U16(b,i+2); }
    static long U64(byte[] b,int i) {
        return checked((long)(((ulong)U32(b,i)<<32) | U32(b,i+4)));
    }
    static void Require(bool ok,string why) {
        if (!ok) throw new InvalidDataException(why);
    }
    void ReadAt(long at,byte[] buf,int pos,int count) {
        Require(at>=0 && at<=Capacity-count,"Read outside volume");
        lock(source) {
            source.Position=origin+at;
            while(count>0) {
                int n=source.Read(buf,pos,count);
                if(n==0) throw new EndOfStreamException();
                count-=n; pos+=n;
            }
        }
    }
    byte[] Bytes(long at,int count) {
        var b=new byte[count]; ReadAt(at,b,0,count); return b;
    }
    public Volume(Stream stream,long offset) : this(stream,offset,stream.Length-offset) {}
    public Volume(Stream stream,long offset,long limit,bool onDemand=false) {
        lazy=onDemand;
        source=stream; origin=offset;
        Require(offset>=0 && offset<=stream.Length-2048,"Invalid volume offset");
        Require(limit>=2048 && limit<=stream.Length-offset,"Invalid partition bounds");
        Capacity=limit;
        byte[] h=Bytes(1024,512);
        Require(U16(h,0)==0x482b && U16(h,2)==4,"Expected raw HFS+ at selected offset");
        uint flags=U32(h,4);
        Require((flags & 0x900)==0x100,"Volume dirty or inconsistent. Check a copy in macOS first.");
        Block=U32(h,40);
        long total=checked(Block*U32(h,44));
        Require(Block>=512 && Block<=1048576 && (Block&(Block-1))==0 &&
            total>=4096 && total<=Capacity && U32(h,48)<=U32(h,44),"Invalid volume geometry");
        Capacity=total; Free=Block*U32(h,48);
        // The last eight FinderInfo bytes identify the HFS+ volume across drive letters.
        VolumeId=BitConverter.ToString(h,104,8).Replace("-","");
        if(VolumeId=="0000000000000000") VolumeId=U32(h,16).ToString("X8")+"-"+total.ToString("X");
        Journaled=(flags & 8192)!=0;
        if(Journaled) CheckJournal(U32(h,12));
        LoadExtentTree(h);
        LoadAttributes(h);
        var catalog=new Entry();
        Fork(catalog,h,272,4);
        Require(!catalog.Unsupported,"Catalog requires overflow extents");
#if WRITE_LAB
        LabCatalog=catalog;
#endif
        if(lazy) {
            directoryTree=catalog;
            LoadFolder(1,null);
            Require(nodes.ContainsKey(2) && Root.Directory && Root.Parent==1,"Missing root folder");
            return;
        }
        Catalog(catalog);
        Require(nodes.ContainsKey(2) && Root.Directory && Root.Parent==1,"Missing root folder");
        foreach(var e in nodes.Values) {
            if(e.Id==2) continue;
            Entry parent;
            Require(nodes.TryGetValue(e.Parent,out parent) && parent.Directory,"Invalid parent");
            Link(parent,e);
        }
        ResolveLinks(nodes.Values);
    }
    void Link(Entry parent,Entry e) {
        if(e.Parent==2 && (e.Name==".journal" || e.Name==".journal_info_block" ||
            e.Name==".HFS+ Private Directory Data\r" || e.Name=="\0\0\0\0HFS+ Private Data")) {
            if(e.Directory && e.Name=="\0\0\0\0HFS+ Private Data") privateFiles=e;
            if(lazy) nodes.Remove(e.Id);
            parent.InternalCount++;Skipped++;return;
        }
        string display=MacNames.Windows(e.Name,e.Id);
        if(parent.Children.ContainsKey(display)) display=MacNames.Short(e.Id);
        if(display!=e.Name) {
            e.OriginalName=e.CatalogName;
            e.Name=display;e.Aliased=true;
        }
        parent.Children.Add(display,e);
    }
    void CheckJournal(uint infoBlock) {
        Require(infoBlock!=0,"Missing journal info");
        byte[] info=Bytes(Block*infoBlock,52);
        Require(U32(info,0)==1,"External or uninitialized journal");
        long at=U64(info,36), size=U64(info,44);
        Require(size>=1024 && at<=Capacity-size,"Invalid journal bounds");
        var j=Bytes(at,44);
        bool little=U32(j,4)==0x78563412;
        uint sum=0;
        for(int i=0;i<44;i++) {
            uint v=(i>=36 && i<40)?0u:j[i];
            sum=unchecked((sum<<8)^(sum+v));
        }
        if(little) for(int i=0;i<44;) {
            int width=i>=8 && i<32?8:4;
            Array.Reverse(j,i,width); i+=width;
        }
        Require(U32(j,0)==0x4a4e4c78 && U32(j,4)==0x12345678 &&
            U64(j,24)==size && U32(j,36)==~sum,"Invalid journal header or checksum");
        Require(U32(j,40)>=512 && U64(j,8)>=U32(j,40) && U64(j,8)<=size &&
            U64(j,8)==U64(j,16),"Journal needs replay or has invalid offsets");
    }
    public byte[] Read(Entry e,long offset,int count) {
        Require(offset>=0 && count>=0 && offset<=e.Size-count,"Invalid file range");
        var b=new byte[count];ReadInto(e,offset,b,count);return b;
    }
    public void ReadInto(Entry e,long offset,byte[] b,int count) {
        if(e.Unsupported || e.Directory) throw new NotSupportedException();
        Require(offset>=0 && count>=0 && offset<=e.Size-count && count<=b.Length,"Invalid file range");
        e=e.Content;
        if(e.Packed!=null) {Expand(e,offset,b,count);return;}
        if(e.InlineAt>=0) {ReadInto(Attributes,e.InlineAt+offset,b,count);return;}
        int pos=0;
        if(e.Inline!=null) {Array.Copy(e.Inline,offset,b,0,count);return;}
        foreach(var r in e.Runs) {
            if(offset>=r.Item2) { offset-=r.Item2; continue; }
            int n=(int)Math.Min(count-pos,r.Item2-offset);
            ReadAt(r.Item1+offset,b,pos,n); pos+=n; offset=0;
            if(pos==count) break;
        }
        Require(pos==count,"Incomplete fork");
    }
    Entry ParseRecord(byte[] b,int start,int end,long offset) {
                int chars=U16(b,start+6), p=start+8+2*chars;
                Require(chars<=255 && p+2<=end && U16(b,start)==6+2*chars,"Bad catalog key");
                int type=U16(b,p);
                if(type==3 || type==4) return null;
                Require((type==1 || type==2) && p+(type==1?88:248)<=end,"Bad catalog record");
                string rawName=UnicodeBE.GetString(b,start+8,chars*2);
                string normalized=rawName.Normalize();
                var e=new Entry { Directory=type==1, ChildCount=type==1?U32(b,p+4):0, Parent=U32(b,start+2), Id=U32(b,p+8),
                    Invisible=(U16(b,p+56)&0x4000)!=0,
                    Created=U32(b,p+12), Modified=U32(b,p+16),
                    Changed=U32(b,p+20),Accessed=U32(b,p+24),Backup=U32(b,p+28),
                    Owner=U32(b,p+32),Group=U32(b,p+36),Flags=U16(b,p+40),Mode=U16(b,p+42),Special=U32(b,p+44),
                    Name=normalized, OriginalName=normalized==rawName?null:rawName };
#if WRITE_LAB
                e.Record=offset+p;
#endif
                LoadFinder(e,b,p);
                if(!e.Directory) {
                    int mode=U16(b,p+42)&0xf000;
                    e.Unsupported=(mode!=0 && mode!=0x8000) ||
                        U32(b,p+48)==0x686c6e6b || U32(b,p+48)==0x66647270;
                    if(e.Unsupported) e.UnsupportedReason=(b[p+41]&32)!=0?"Mac compression":mode==0xa000?"Symbolic link":"Hard link or special file";
                    if(U32(b,p+48)==0x686c6e6b && U32(b,p+52)==0x6866732b && (mode==0 || mode==0x8000) && U64(b,p+88)==0 && U64(b,p+168)==0)
                        e.LinkRef=e.Special;
                    Fork(e,b,p+88,e.Id);
                    if(e.Unsupported && e.UnsupportedReason==null) e.UnsupportedReason="Unresolved data fork extents";
                    if(U64(b,p+168)!=0 || U32(b,p+180)!=0) {
                        var resource=new Entry();
                        Fork(resource,b,p+168,e.Id,255);
                        if(lazy) {resource.Id=e.Id;resource.Name=Resource;e.ResourceEntry=resource;}
                        else AddMeta(e.Id,Resource,resource);
                    }
                    if(!e.Unsupported && (e.Flags&32)!=0) PrepareCompression(e);
                }
                Require(!nodes.ContainsKey(e.Id),"Duplicate catalog ID");
                nodes.Add(e.Id,e);
                return e;
    }
    void Catalog(Entry cat) {
        var head=Read(cat,0,120);
        int size=U16(head,32);
        Require(head[8]==1 && size>=4096 && (size&(size-1))==0,"Invalid catalog header");
        uint next=U32(head,24), prev=0;
        var visited=new HashSet<uint>();
        while(next!=0) {
            Require(visited.Add(next) && visited.Count<=cat.Size/size,"Catalog cycle or node limit");
            byte[] b=Read(cat,(long)next*size,size);
            int count=U16(b,10);
            Require(b[8]==255 && U32(b,4)==prev && count>0 && count<size/4,"Bad catalog leaf");
            for(int i=0;i<count;i++) {
                int start=U16(b,size-2*i-2), end=U16(b,size-2*i-4);
                Require(start>=14 && start+10<=end && end<=size-2*(count+1),"Bad record bounds");
                ParseRecord(b,start,end,(long)next*size);
            }
            prev=next; next=U32(b,0);
        }
        Require(prev==U32(head,28),"Catalog leaf chain incomplete");
    }
    public Entry Find(string path) {
        Entry e=Root;
        foreach(string part in path.Normalize().Split(new[]{'\\'},StringSplitOptions.RemoveEmptyEntries))
        {
            if(!e.Directory) return null;
            if(lazy) {
                var entries=Listing(e);
                int lo=0,hi=entries.Length;
                while(lo<hi) {
                    int mid=lo+(hi-lo)/2;
                    if(StringComparer.OrdinalIgnoreCase.Compare(entries[mid].Name,part)<0) lo=mid+1;
                    else hi=mid;
                }
                if(lo==entries.Length || !String.Equals(entries[lo].Name,part,StringComparison.OrdinalIgnoreCase)) return null;
                e=entries[lo];
            } else if(!e.Children.TryGetValue(part,out e)) return null;
        }
        return e;
    }
}

