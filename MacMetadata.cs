using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

sealed partial class Volume {
    public const string Resource="com.apple.ResourceFork", Finder="com.apple.FinderInfo";
    // A logical start block belongs to a specific CNID and fork, not a disk address.
    public readonly Dictionary<Tuple<uint,byte,uint>,byte[]> Overflow=new Dictionary<Tuple<uint,byte,uint>,byte[]>();
    public readonly Dictionary<uint,Dictionary<string,Entry>> Metadata=new Dictionary<uint,Dictionary<string,Entry>>();
    public Entry Attributes,Extents;
    static readonly UnicodeEncoding UnicodeBE=new UnicodeEncoding(true,false,true);
    public Dictionary<string,Entry> Streams(uint id) {
        lock(indexLock) {
            if(lazy) {
                Entry entry;
                if(!nodes.TryGetValue(id,out entry)) throw new IOException("Entry no longer cached");
                return Streams(entry);
            }
            Dictionary<string,Entry> map;
            return Metadata.TryGetValue(id,out map)?map:new Dictionary<string,Entry>(StringComparer.Ordinal);
        }
    }
    // Open handles keep the inline FinderInfo and resource descriptor even if
    // their parent listing is evicted. External attribute pages are reloadable.
    public Dictionary<string,Entry> Streams(Entry entry) {
        entry=entry.Content;
        if(!lazy) return Streams(entry.Id);
        lock(indexLock) {
            uint id=entry.Id;
            if(!attributeIDs.Contains(id)) {
                if(attributeIDs.Count>=4096) {attributeIDs.Clear();Metadata.Clear();}
                try {ReadAttributes(id);attributeIDs.Add(id);}
                catch {Metadata.Remove(id);throw;}
            }
            Dictionary<string,Entry> stored;
            var map=Metadata.TryGetValue(id,out stored)?new Dictionary<string,Entry>(stored,StringComparer.Ordinal):
                new Dictionary<string,Entry>(StringComparer.Ordinal);
            if(entry.FinderBytes!=null) map.Add(Finder,new Entry {Id=id,Name=Finder,Inline=entry.FinderBytes,Size=32});
            if(entry.ResourceEntry!=null) map.Add(Resource,entry.ResourceEntry);
            return map;
        }
    }
    void AddMeta(uint id,string name,Entry value) {
        Dictionary<string,Entry> map;
        if(!Metadata.TryGetValue(id,out map)) Metadata.Add(id,map=new Dictionary<string,Entry>(StringComparer.Ordinal));
        Require(name.Length>0 && !map.ContainsKey(name),"Duplicate or empty attribute name");
        value.Name=name;value.Id=id;map.Add(name,value);
    }
    void Leaves(Entry tree,int min,Action<byte[],int,int,long> record) {
        if(tree.Size==0) return;
        var h=Read(tree,0,48);
        int n=U16(h,32);
        Require(h[8]==1 && n>=min && (n&(n-1))==0,"Invalid metadata B-tree");
        uint next=U32(h,24),prev=0;
        long seen=0,limit=tree.Size/n,records=0;
        while(next!=0) {
            Require(++seen<=limit && next<limit,"Invalid metadata leaf chain");
            long offset=(long)next*n;
            byte[] b=Read(tree,offset,n);
            int k=U16(b,10);
            Require(b[8]==255 && b[9]==1 && U32(b,4)==prev && k>0 && k<n/4,"Bad metadata leaf");
            for(int i=0;i<k;i++) {
                int a=U16(b,n-2-2*i),z=U16(b,n-4-2*i);
                Require(a>=14 && a+12<=z && z<=n-2*(k+1),"Metadata record bounds");
                record(b,a,z,offset);records++;
            }
            prev=next;next=U32(b,0);
        }
        Require(prev==U32(h,28) && records==U32(h,20),"Incomplete metadata B-tree");
    }
    void LoadExtentTree(byte[] h) {
        Extents=new Entry();
        Fork(Extents,h,192);
        Require(!Extents.Unsupported,"Extents tree cannot bootstrap itself");
        if(!lazy) ReadExtents(0);
    }
    void ReadExtents(uint wanted) {
        Records(Extents,512,wanted,delegate(byte[] b,int a,int end,long off) {
            Require(U16(b,a)==10 && a+76<=end && (b[a+2]==0 || b[a+2]==255),"Bad overflow key");
            var key=Tuple.Create(U32(b,a+4),b[a+2],U32(b,a+8));
            Require(!Overflow.ContainsKey(key),"Duplicate extent continuation");
            var runs=new byte[64];Array.Copy(b,a+12,runs,0,64);Overflow.Add(key,runs);
        });
    }
    void AddRuns(Entry e,byte[] b,int at) {
        bool empty=false;
        for(int p=at;p<at+64;p+=8) {
            long start=Block*U32(b,p),length=Block*U32(b,p+4);
            if(length==0) {empty=true;continue;}
            Require(!empty && start<=Capacity-length && e.Mapped<=Capacity-length,"Extent outside volume");
            e.Runs.Add(Tuple.Create(start,length));e.Mapped+=length;
        }
    }
    void Fork(Entry e,byte[] b,int p,uint id=0,byte type=0) {
        e.Size=U64(b,p);
        long expected=Block*U32(b,p+12);
        Require(expected<=Capacity && e.Size<=Capacity,"Invalid fork size");
        AddRuns(e,b,p+16);
        if(lazy && id!=0 && e.Mapped<expected && !extentIDs.Contains(id)) {
            ReadExtents(id);extentIDs.Add(id);
        }
        while(id!=0 && e.Mapped<expected) {
            byte[] next;long last=e.Mapped;
            if(!Overflow.TryGetValue(Tuple.Create(id,type,(uint)(last/Block)),out next)) break;
            AddRuns(e,next,0);
            Require(e.Mapped>last && e.Mapped<=expected,"Bad overflow extent length");
        }
        e.Unsupported|=e.Mapped<e.Size || (expected!=0 && e.Mapped!=expected);
    }
    void LoadAttributes(byte[] h) {
        Attributes=new Entry();Fork(Attributes,h,352,8);
        Require(!Attributes.Unsupported,"Cannot resolve attributes fork");
        if(!lazy) ReadAttributes(0);
    }
    void ReadAttributes(uint wanted) {
        Entry current=null;long expected=0;
        Records(Attributes,4096,wanted,delegate(byte[] b,int a,int end,long off) {
            Require(a+14<=end,"Short attribute key");
            int chars=U16(b,a+12),p=a+14+chars*2;
            Require(chars>0 && chars<=127 && U16(b,a)==12+2*chars && p+4<=end,"Invalid attribute key");
            uint id=U32(b,a+4),start=U32(b,a+8),kind=U32(b,p);
            string key=UnicodeBE.GetString(b,a+14,2*chars);
            if(kind==0x30) {
                Require(current!=null && current.Id==id && current.Name==key && start>0 &&
                    current.Mapped==start*Block && p+72<=end,"Unmatched attribute extents");
                long before=current.Mapped;
                AddRuns(current,b,p+8);
                Require(current.Mapped>before && current.Mapped<=expected,"Bad attribute continuation");
                current.Unsupported=current.Mapped!=expected || current.Size>current.Mapped;
                return;
            }
            Require(start==0,"Unexpected attribute start");
            current=null;
            if(kind==0x10) {
                Require(p+16<=end && U32(b,p+12)<=end-p-16,"Invalid inline attribute");
                AddMeta(id,key,new Entry {Size=U32(b,p+12),InlineAt=off+p+16});
            } else {
                Require(kind==0x20 && p+88<=end,"Unknown extended attribute layout");
                current=new Entry();Fork(current,b,p+8);
                expected=U32(b,p+20)*Block;
                AddMeta(id,key,current);
            }
        });
    }
    void LoadFinder(Entry e,byte[] b,int p) {
        // macOS stores FinderInfo inside the catalog record, outside the attribute tree.
        if(!Enumerable.Range(p+48,32).Any(i=>b[i]!=0)) return;
        var finder=new byte[32];Array.Copy(b,p+48,finder,0,32);
        if(lazy) e.FinderBytes=finder;
        else AddMeta(e.Id,Finder,new Entry {Inline=finder,Size=32});
    }
    public static void Export(Volume v,Entry e,string file) {
        Require(e!=null && !e.Directory && !e.Unsupported,"Missing or unsupported stream");
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write)) {
            for(long pos=0;pos<e.Size;) {
                byte[] b=v.Read(e,pos,(int)Math.Min(1048576,e.Size-pos));
                output.Write(b,0,b.Length);pos+=b.Length;
            }
        }
    }
    public static int MetadataCommand(string[] args) {
        bool get=args[0]=="getattr",copy=args[0]=="mac-copy";int count=get?5:copy?4:3;
        if(args.Length<count || args.Length>count+1 || Path.GetFullPath(args[1]).StartsWith(@"\\"))
            throw new ArgumentException("metadata IMAGE \\path [OFFSET] | getattr IMAGE \\path NAME OUTPUT [OFFSET]");
        using(var s=new FileStream(args[1],FileMode.Open,FileAccess.Read,FileShare.Read)) {
            var v=new Volume(s,args.Length==count?0:long.Parse(args[count]));
            var e=v.Find(args[2]);Require(e!=null,"Path not found");
            if(copy) {v.MacCopy(e,args[3]);return 0;}
            var map=v.Streams(e);
            if(get) {
                Entry f;Require(map.TryGetValue(args[3],out f),"No such attribute or resource fork");
                Export(v,f,args[4]);
            } else {
                Console.WriteLine("CNID {0} | data {1} bytes | {2} extents",e.Id,e.Size,e.Runs.Count);
                foreach(var f in map.Values)
                    Console.WriteLine("{0} | {1} bytes | {2}",f.Name,f.Size,f.Unsupported?"unresolved":f.Runs.Count==0?"inline":f.Runs.Count+" extents");
            }
        }
        return 0;
    }
}
