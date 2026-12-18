using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

sealed partial class Volume {
    public Entry ById(uint id) { Entry e;nodes.TryGetValue(id,out e);return e; }
    public IEnumerable<Entry> All {get{return nodes.Values;}}
    public Entry Special(int p) {
        var f=new Entry();var h=Bytes(1024,512);Fork(f,h,p,p==112?6u:p==272?4u:p==352?8u:p==432?7u:0u);
        Require(!f.Unsupported && f.Runs.Sum(x=>x.Item2)==Block*U32(h,p+12),"Incomplete metadata extents");
        return f;
    }
}

sealed class TreeEditor {
    public readonly Stream Disk;
    public Volume View;
    public Journal Log;
    public bool Failed,CheckedMap;
    public TreeEditor(Stream s) {
        Disk=s;View=new Volume(s,0);
        Journal.Check(View.Journaled && View.Capacity==s.Length && View.Block==4096,
            "Expected a raw HFS+ volume with 4 KiB allocation blocks");
        Log=new Journal(s,4096*Journal.Get(Journal.Read(s,1024,512),12));
        new Draft(this);
    }
    public void Change(Action<Draft> action) {
        if(Failed) throw new IOException("Session stopped after a failed commit");
        var d=new Draft(this);action(d);d.Commit();
    }
    public static bool Legal(string name) {
        if(String.IsNullOrEmpty(name) || name.EndsWith(".") || name.EndsWith(" ") ||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0) return false;
        string n=name.Normalize(NormalizationForm.FormD);
        return MacNames.Windows(name,0)==name && n.Length<=255 && n.All(c=>(c>=32 && c<127) || (c>=0x300 && c<=0x36f));
    }
}

sealed partial class Draft {
    const int B=4096;
    readonly TreeEditor editor;
    readonly Volume v;
    readonly byte[] header,treeHeader;
    readonly Entry allocation,cat;
    readonly Dictionary<uint,CatalogRow> rows=new Dictionary<uint,CatalogRow>();
    readonly SortedDictionary<long,byte[]> plan=new SortedDictionary<long,byte[]>();
    readonly Dictionary<long,byte[]> data=new Dictionary<long,byte[]>();
    readonly uint now=checked((uint)(DateTime.UtcNow-new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds);
    readonly Allocation space;
    public static bool Bit(byte[] map,int i) {return (map[i/8]&(128>>(i%8)))!=0;}
    public static void Mark(byte[] map,int i,bool on) {
        int mask=128>>(i%8);
        map[i/8]=(byte)(on?map[i/8]|mask:map[i/8]&~mask);
    }
    static void Check(bool ok,string msg) {Journal.Check(ok,msg);}
    public Draft(TreeEditor engine) {
        editor=engine;v=engine.View;overflow=new Dictionary<Tuple<uint,byte,uint>,byte[]>(v.Overflow);
        header=Journal.Read(engine.Disk,1024,512);
        // macOS may leave the alternate header's counters and last writer stale.
        // Match every other byte, including geometry, journal and all system forks.
        var alternate=Journal.Read(engine.Disk,v.Capacity-1024,512);
        foreach(int pos in new[]{8,20,32,36,48,52,64,68}) Array.Copy(header,pos,alternate,pos,4);
        Check(header.SequenceEqual(alternate) &&
            (Journal.Get(header,4)&0x8080)==0,"Locked volume or mismatched alternate header");
        allocation=v.Special(112);cat=v.Special(272);
        Check(cat.Size>=2*B && cat.Size<=B*(B-256)*8 && cat.Size%B==0,
            "Unsupported allocation or catalog fork size");
        space=new Allocation(v,allocation);
        treeHeader=v.Read(cat,0,B);
        Check(Journal.Get(treeHeader,32,2)==B && Journal.Get(treeHeader,36)==cat.Size/B &&
            Journal.Get(treeHeader,0)==0 && Journal.Get(treeHeader,B-6,2)==248 &&
            Journal.Get(treeHeader,B-8,2)==B-8 && Journal.Get(treeHeader,52)==6,"Unsupported catalog header");
        Action<long,long> claim=space.Claim;
        claim(0,B);claim(v.Capacity-B,B);
        long jib=Journal.Get(header,12)*B;
        claim(jib,B);claim(engine.Log.Start,engine.Log.Size);
        foreach(int pos in new[]{112,192,272,352,432}) {
            var f=v.Special(pos);
            foreach(var r in f.Runs) claim(r.Item1,r.Item2);
        }
        foreach(var e in v.All) {
            Check(!e.Aliased && !e.Unsupported && e.Packed==null && e.Inode==null && (e.Id==2 || e.Id>=16) ,"Unsupported link or catalog entry");
            byte[] body=v.Read(cat,e.Record,e.Directory?88:248);
            var row=new CatalogRow {Id=e.Id,Parent=e.Parent,Name=e.Name,Body=body};
            Check(row.PrivateFolder ? Journal.Get(body,4)==0 : TreeEditor.Legal(e.Name),"Unsupported name or populated private folder");
            rows.Add(e.Id,row);
            if(!row.Reserved) Check((Journal.Get(body,2,2)&~0x9eL)==0 && body[40]==0 && body[41]==0,
                "Locked file or unsupported catalog flags");
            if(e.Directory) continue;
            Check(e.Mapped==B*Journal.Get(body,100) && e.Size<=v.Capacity,"Inconsistent data fork");
            if(row.Reserved) {
                Check(e.Runs.Count==1 && e.Runs[0].Item1==(e.Name==".journal"?engine.Log.Start:jib) &&
                    e.Runs[0].Item2==(e.Name==".journal"?engine.Log.Size:B),"Incorrect journal alias");
            } else foreach(var r in e.Runs) claim(r.Item1,r.Item2);
        }
        foreach(var group in v.Metadata) foreach(var kv in group.Value) {
            var f=kv.Value;
            Check(!f.Unsupported,"Unresolved metadata fork");
            foreach(var run in f.Runs) claim(run.Item1,run.Item2);
            if(kv.Key!=Volume.Resource && kv.Key!=Volume.Finder)
                attributes.Add(Tuple.Create(group.Key,kv.Key),f);
        }
        foreach(var row in rows.Values) Check(row.Parent==1 || !Require(row.Parent).PrivateFolder,"Unsupported private folder contents");
        Check(Journal.Get(treeHeader,20)==2*rows.Count,"Inconsistent record counts");
        space.Validate(!engine.CheckedMap,Journal.Get(header,52));
        engine.CheckedMap=true;
        foreach(var row in rows.Values) {
            var a=row;
            for(int depth=0;a.Id!=2;depth++) {
                Check(depth<256 && rows.ContainsKey(a.Parent),"Invalid parent chain");
                a=rows[a.Parent];
            }
        }
    }
    public CatalogRow Require(uint id) {
        CatalogRow row;
        Check(rows.TryGetValue(id,out row),"Missing object");
        return row;
    }
    CatalogRow Mutable(uint id) {
        var r=Require(id);Check(!r.Reserved,"Protected object");return r;
    }
    CatalogRow Parent(string path,out string name) {
        int sep=path.LastIndexOf('\\');
        Check(sep>=0 && path.StartsWith("\\"),"Use a rooted volume path");
        name=path.Substring(sep+1).Normalize();
        Check(TreeEditor.Legal(name) && !name.Equals(".journal",StringComparison.OrdinalIgnoreCase) &&
            !name.Equals(".journal_info_block",StringComparison.OrdinalIgnoreCase),"Invalid or reserved name");
        Entry p=v.Find(path.Substring(0,sep));
        Check(p!=null && p.Directory,"Parent folder does not exist");return Require(p.Id);
    }
    public uint Create(string path,bool dir) {
        string name;var parent=Parent(path,out name);
        Check(v.Find(path)==null,"Destination exists");
        long next=Journal.Get(header,64);
        Check(next>=16 && next<uint.MaxValue && next>rows.Keys.Max(),"Invalid next catalog ID");
        Journal.Put(header,64,next+1);
        var r=CatalogRow.New((uint)next,parent.Id,name,dir,now);
        rows.Add(r.Id,r);parent.Stamp(now,true);
        return r.Id;
    }
    public void Move(uint id,string destination,bool replace) {
        var r=Mutable(id);string name;
        var parent=Parent(destination,out name);
        for(var a=parent;a.Id!=2;a=Require(a.Parent)) Check(a.Id!=id,"Cannot move a folder inside itself");
        var victim=v.Find(destination);
        if(victim!=null && victim.Id!=id) {
            Check(replace && !r.Dir && !victim.Directory,"Destination exists");
            Delete(victim.Id);
        }
        Require(r.Parent).Stamp(now,true);parent.Stamp(now,true);
        r.Name=name;r.Parent=parent.Id;r.Stamp(now,false);
    }
    public void Delete(uint id) {
        var r=Mutable(id);
        Check(!rows.Values.Any(x=>x.Parent==id),"Folder is not empty");
        FreeFork(v.ById(id));DropStreams(id);
        rows.Remove(id);Require(r.Parent).Stamp(now,true);
    }
    public void Times(uint id,ulong created,ulong modified) {
        var row=Require(id);
        if(row.Reserved) return;
        Func<ulong,uint> convert=t=>checked((uint)(DateTime.FromFileTimeUtc(checked((long)t))-new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds);
        if(created!=0) Journal.Put(row.Body,12,convert(created));
        if(modified!=0) Journal.Put(row.Body,16,convert(modified));
        row.Stamp(now,false);
    }
    void Stage(long pos,byte[] bytes,int from,int length) {
        Check(pos%512==0,"Misaligned sector");
        for(int i=0;i<length;) {
            int chunk=Math.Min(1048576,length-i);
            var prior=Journal.Read(editor.Disk,pos+i,(chunk+511)&~511);
            for(int j=0;j<chunk;j+=512) {
                int k=Math.Min(chunk-j,512),diff=0;
                while(diff<k && prior[j+diff]==bytes[from+i+j+diff]) diff++;
                if(diff==k) continue;
                if(!editor.Log.Fits(plan.Count+1)) throw new NoSpace("Journal transaction limit exceeded");
                var page=new byte[512];
                if(k<512) Array.Copy(prior,j,page,0,512);
                Array.Copy(bytes,from+i+j,page,0,k);plan.Add(pos+i+j,page);
            }
            i+=chunk;
        }
    }
    void StageFork(Entry fork,byte[] bytes) {
        int i=0;
        foreach(var r in fork.Runs) {
            if(i==bytes.Length) break;
            int n=(int)Math.Min(bytes.Length-i,r.Item2);
            Stage(r.Item1,bytes,i,n);i+=n;
        }
        Check(i==bytes.Length,"Incomplete fork");
    }
    public void Commit() {
        var contents=rows.Values.ToLookup(x=>x.Parent);
        int folders=0;
        foreach(var r in rows.Values.Where(x=>x.Dir)) {
            folders++;
            Journal.Put(r.Body,4,contents[r.Id].Count());
            if((Journal.Get(r.Body,2,2)&16)!=0) Journal.Put(r.Body,84,contents[r.Id].Count(x=>x.Dir));
        }
        var tree=CatalogTree.Build(rows.Values,treeHeader,(int)(cat.Size/B));
        StageFork(cat,tree);space.Stage(plan);
        if(extentChange) StageAux(v.Extents,OverflowRecords(),"extents");
        if(attrChange) StageAux(v.Attributes,AttributeRecords(),"attributes");
        Journal.Put(header,20,now);Journal.Put(header,32,rows.Count-folders);
        Journal.Put(header,36,folders-1);Journal.Put(header,48,space.Free);Journal.Put(header,52,space.Hint);
        Journal.Put(header,68,Journal.Get(header,68)+1);
        Stage(1024,header,0,512);Stage(v.Capacity-1024,header,0,512);
        foreach(var pair in data) if(!space.Fresh.Any(r=>pair.Key>=r.Start && pair.Key<r.End))
            Stage(pair.Key*B,pair.Value,0,B);
        if(!editor.Log.Fits(plan.Count)) throw new NoSpace("Journal transaction limit exceeded");
        try {
            // New blocks have no live references. Initialize them before publishing
            // allocation changes. Only the journal can make them visible.
            space.Initialize(editor.Disk);
            foreach(var pair in data) if(space.Fresh.Any(r=>pair.Key>=r.Start && pair.Key<r.End)) {
                editor.Disk.Position=pair.Key*B;editor.Disk.Write(pair.Value,0,B);
            }
            editor.Log.Commit(plan);
            editor.View=new Volume(editor.Disk,0);
            new Draft(editor);
        } catch {editor.Failed=true;throw;}
    }
}
