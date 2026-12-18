using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

sealed partial class Volume {
    Entry LabCatalog;
    public Entry CatalogFork {get{return LabCatalog;}}
    public static long Physical(Entry fork,long offset) {
        foreach(var r in fork.Runs) {
            if(offset<r.Item2) return r.Item1+offset;
            offset-=r.Item2;
        }
        throw new InvalidDataException("Missing extent");
    }
    public void ValidateWrite(Entry target,Journal log,long info) {
        Require(Overflow.Count==0 && Attributes.Size==0,"Use workspace mode for advanced metadata");
        Require(origin==0 && Capacity==source.Length && Journaled,"Expected a raw journaled volume");
        Require(target!=null && target.Id>=16 && !target.Unsupported && target.Packed==null && target.Inode==null && !target.Directory &&
            target.Size>0 && target.Runs.Count>0,"Select a nonempty ordinary file");
        Entry ancestor=target;
        for(int depth=0;ancestor!=Root;depth++) {
            Require(depth<256 && !ancestor.Name.StartsWith(".",StringComparison.Ordinal) &&
                ancestor.Name!="HFS+ Private Directory Data","Hidden or reserved path");
            ancestor=nodes[ancestor.Parent];
        }
        var vh=Bytes(1024,512);
        Require((U32(vh,4)&0x8080)==0,"Locked volume");
        var alternate=Bytes(Capacity-1024,512);
        Require(vh.SequenceEqual(alternate),"This prototype requires matching volume headers");
        Require(info>=1536 && info<=Capacity-1024-Block && log.Start%Block==0 && log.Size%Block==0,
            "Unsupported journal geometry");
        var record=Read(LabCatalog,target.Record,248);
        Require((U16(record,2)&1)==0 && record[40]==0 && record[41]==0 &&
            (U16(record,42)&0xf000)==0x8000 && (U16(record,42)&0x92)!=0 &&
            U32(record,44)<=1 && U64(record,168)==0,"Locked, linked, flagged or resource-bearing file");
        var bitmap=new Entry();Fork(bitmap,vh,112);
        Require(!bitmap.Unsupported && bitmap.Size>=(Capacity/Block+7)/8,"Missing allocation bitmap");
        var protectedRuns=new List<Tuple<long,long>>();
        protectedRuns.Add(Tuple.Create(0L,1536L));
        protectedRuns.Add(Tuple.Create(Capacity-1024,1024L));
        protectedRuns.Add(Tuple.Create(info,Block));
        for(int p=112;p<=432;p+=80) {
            if(p==272) continue;
            var special=new Entry();Fork(special,vh,p);
            Require(!special.Unsupported,"Metadata has overflow extents");
            protectedRuns.AddRange(special.Runs);
        }
        foreach(var e in nodes.Values) {
            if(e.Directory) continue;
            var file=Read(LabCatalog,e.Record,248);
            var resource=new Entry();Fork(resource,file,168);
            Require(!resource.Unsupported && resource.Runs.Sum(x=>x.Item2)==Block*U32(file,180) &&
                e.Runs.Sum(x=>x.Item2)==Block*U32(file,100),"Overflow or inconsistent file extents");
            protectedRuns.AddRange(resource.Runs);
            if(e!=target && !(e.Parent==2 && e.Name==".journal" && e.Runs.Count==1 &&
                e.Runs[0].Item1==log.Start && e.Runs[0].Item2==log.Size))
                protectedRuns.AddRange(e.Runs);
        }
        var changed=new List<Tuple<long,long>>(target.Runs);
        changed.AddRange(LabCatalog.Runs);
        changed.Add(Tuple.Create(log.Start,log.Size));
        foreach(var run in changed) {
            long start=run.Item1,end=start+run.Item2;
            Require(!protectedRuns.Any(r=>start<r.Item1+r.Item2 && r.Item1<end),"Overlapping protected extents");
            protectedRuns.Add(run);
            long first=start/Block,last=end/Block;
            Require(last-first<=16777216,"Extent exceeds lab limit");
            byte[] map=Read(bitmap,first/8,checked((int)((last+7)/8-first/8)));
            for(long n=first;n<last;n++)
                Require((map[n/8-first/8]&(128>>(int)(n%8)))!=0,"Extent marked free");
        }
    }
}

sealed class Writer {
    readonly Stream file;
    public readonly Journal Log;
    public readonly Volume Volume;
    public readonly Entry Target;
    public bool Failed;
    public Writer(Stream s,string path) {
        file=s;
        Volume=new Volume(s,0);
        Journal.Check(Volume.Journaled,"Not journaled");
        Target=Volume.Find(path);
        long info=Journal.Get(Journal.Read(s,1024,512),12)*Volume.Block;
        Log=new Journal(s,info);
        Volume.ValidateWrite(Target,Log,info);
    }
    byte[] Sector(SortedDictionary<long,byte[]> plan,long at) {
        long key=at&~511L;
        byte[] b;
        if(!plan.TryGetValue(key,out b)) plan.Add(key,b=Journal.Read(file,key,512));
        return b;
    }
    public SortedDictionary<long,byte[]> Plan(long offset,byte[] data,uint stamp) {
        Journal.Check(!Failed && offset>=0 && data.Length>0 && data.Length<=65536 &&
            offset<=Target.Size-data.Length,"Write outside existing file or above 64 KiB");
        var plan=new SortedDictionary<long,byte[]>();
        for(int i=0;i<data.Length;) {
            long at=Volume.Physical(Target,offset+i);
            int k=(int)(at%512),n=Math.Min(data.Length-i,512-k);
            Array.Copy(data,i,Sector(plan,at),k,n);i+=n;
        }
        var time=new byte[4]; Journal.Put(time,0,stamp);
        for(int k=0;k<8;k++) {
            long at=Volume.Physical(Volume.CatalogFork,Target.Record+16+k);
            Sector(plan,at)[at%512]=time[k%4];
        }
        foreach(long off in new long[]{1024,file.Length-1024}) {
            var h=Sector(plan,off);
            Journal.Put(h,20,stamp);
            Journal.Put(h,68,Journal.Get(h,68)+1);
        }
        Journal.Check(Log.Fits(plan.Count),"Write does not fit in one journal transaction");
        return plan;
    }
    public void Write(long offset,byte[] data) {
        lock(file) {
            uint stamp=checked((uint)(DateTime.UtcNow-new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds);
            var plan=Plan(offset,data,stamp);
            try {
                Log.Commit(plan);
                foreach(var pair in plan)
                    Journal.Check(Journal.Read(file,pair.Key,512).SequenceEqual(pair.Value),"Checkpoint readback failed");
                Target.Modified=stamp;
            } catch {Failed=true;throw;}
        }
    }
}
