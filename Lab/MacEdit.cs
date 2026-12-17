using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

sealed partial class Draft {
    readonly Dictionary<Tuple<uint,byte,uint>,byte[]> overflow;
    readonly Dictionary<Tuple<uint,string>,Entry> attributes=new Dictionary<Tuple<uint,string>,Entry>();
    bool extentChange,attrChange;
    void Forget(uint id,byte type) {
        foreach(var k in overflow.Keys.Where(k=>k.Item1==id && k.Item2==type).ToArray()) {
            overflow.Remove(k);extentChange=true;
        }
    }
    void FreeFork(Entry fork) {
        foreach(var r in SpanRun.Of(fork)) space.Release(r.Start,r.Count);
    }
    void DropStreams(uint id) {
        foreach(var pair in v.Streams(id)) {
            FreeFork(pair.Value);
            if(attributes.Remove(Tuple.Create(id,pair.Key))) attrChange=true;
        }
        Forget(id,0);Forget(id,255);
    }
    static void EncodeRuns(byte[] bytes,int p,List<SpanRun> runs,int index) {
        Array.Clear(bytes,p,64);
        for(int i=index;i<Math.Min(index+8,runs.Count);i++,p+=8) {
            Journal.Put(bytes,p,runs[i].Start);Journal.Put(bytes,p+4,runs[i].Count);
        }
    }
    static void ForkHead(byte[] body,int p,List<SpanRun> runs,long length) {
        Journal.Put(body,p,length,8);Journal.Put(body,p+12,runs.Sum(r=>r.Count));
        EncodeRuns(body,p+16,runs,0);
    }
    void SaveFork(CatalogRow row,byte type,List<SpanRun> runs,long length) {
        Forget(row.Id,type);
        ForkHead(row.Body,type==0?88:168,runs,length);
        long logical=0;
        for(int j=0;j<runs.Count;j++) {
            if(j>0 && j%8==0) {
                var record=new byte[64];EncodeRuns(record,0,runs,j);
                overflow.Add(Tuple.Create(row.Id,type,(uint)logical),record);
                extentChange=true;
            }
            logical+=runs[j].Count;
        }
    }
    IEnumerable<byte[]> OverflowRecords() {
        foreach(var kv in overflow.OrderBy(x=>x.Key.Item1).ThenBy(x=>x.Key.Item2).ThenBy(x=>x.Key.Item3)) {
            byte[] b=new byte[76];Journal.Put(b,0,10,2);b[2]=kv.Key.Item2;
            Journal.Put(b,4,kv.Key.Item1);Journal.Put(b,8,kv.Key.Item3);
            kv.Value.CopyTo(b,12);yield return b;
        }
    }
    static byte[] Attr(uint id,string name,long start,int type,int length,out int p) {
        p=14+name.Length*2;
        var b=new byte[p+length+(length&1)];
        Journal.Put(b,0,p-2,2);Journal.Put(b,4,id);Journal.Put(b,8,start);
        Journal.Put(b,12,name.Length,2);Encoding.BigEndianUnicode.GetBytes(name).CopyTo(b,14);
        Journal.Put(b,p,type);return b;
    }
    IEnumerable<byte[]> AttributeRecords() {
        foreach(var pair in attributes.OrderBy(x=>x.Key.Item1).ThenBy(x=>x.Key.Item2,StringComparer.Ordinal)) {
            uint id=pair.Key.Item1;string name=pair.Key.Item2;
            Entry e=pair.Value;int p;
            if(e.Runs.Count==0) {
                var b=Attr(id,name,0,16,16+checked((int)e.Size),out p);
                Journal.Put(b,p+12,e.Size);v.Read(e,0,(int)e.Size).CopyTo(b,p+16);
                yield return b;
            } else {
                var runs=SpanRun.Of(e);
                var b=Attr(id,name,0,32,88,out p);ForkHead(b,p+8,runs,e.Size);yield return b;
                long logical=0;
                for(int j=0;j<runs.Count;j++) {
                    if(j>0 && j%8==0) {
                        b=Attr(id,name,logical,48,72,out p);
                        EncodeRuns(b,p+8,runs,j);yield return b;
                    }
                    logical+=runs[j].Count;
                }
            }
        }
    }
    void StageAux(Entry file,IEnumerable<byte[]> records,string label) {
        if(file.Size==0) throw new NoSpace("No "+label+" B-tree allocated");
        int n=(int)Journal.Get(v.Read(file,0,36),32,2);
        Check(n>=4096 && file.Size%n==0 && file.Size<=int.MaxValue,"Unsupported "+label+" tree size");
        var h=v.Read(file,0,n);
        Check(Journal.Get(h,0)==0 && Journal.Get(h,36)==file.Size/n && Journal.Get(h,n-6,2)==248 &&
            Journal.Get(h,n-8,2)==n-8 && file.Size/n<=(n-256)*8,"Unsupported "+label+" tree map");
        StageFork(file,CatalogTree.Auxiliary(records,h,(int)(file.Size/n)));
    }
    public void Metadata(uint id,string name,byte[] value) {
        var row=Mutable(id);
        Check(name.Length>0 && name.Length<=127 && !name.Contains("\0"),"Invalid metadata name");
        Entry old;v.Streams(id).TryGetValue(name,out old);
        Check(old!=null || value!=null,"Missing metadata");
        if(name==Volume.Finder) {
            Check(value==null || value.Length==32,"FinderInfo must be exactly 32 bytes");
            (value??new byte[32]).CopyTo(row.Body,48);
        } else if(name==Volume.Resource) {
            Check(!row.Dir,"Folders cannot have resource forks");
            if(old!=null) FreeFork(old);
            var runs=new List<SpanRun>();
            if(value!=null && value.Length!=0) {
                space.Extend(runs,(value.Length+B-1)/B);
                WriteBytes(runs,0,value);
            }
            SaveFork(row,255,runs,value==null?0:value.Length);
        } else {
            Check(!name.StartsWith("com.apple.system.",StringComparison.Ordinal) &&
                name!="com.apple.decmpfs" && name!="com.apple.fscompression" && name!="com.apple.quarantine" && name!="com.apple.provenance","Protected macOS metadata");
            var key=Tuple.Create(id,name);
            if(old!=null) {FreeFork(old);attributes.Remove(key);}
            if(value!=null) {
                var e=new Entry {Size=value.Length};
                if(value.Length<=1024) e.Inline=value;
                else {
                    var runs=new List<SpanRun>();space.Extend(runs,(value.Length+B-1)/B);
                    WriteBytes(runs,0,value);
                    foreach(var r in runs) e.Runs.Add(Tuple.Create(r.Start*B,r.Count*B));
                }
                attributes.Add(key,e);
            }
            int flags=(int)Journal.Get(row.Body,2,2);
            Journal.Put(row.Body,2,attributes.Keys.Any(k=>k.Item1==id)?flags|4:flags&~4,2);
            attrChange=true;
        }
        row.Stamp(now,name==Volume.Resource);
    }
    byte[] Block(long n) {
        byte[] b;
        if(!data.TryGetValue(n,out b))
            data.Add(n,b=space.Fresh.Any(r=>r.Start<=n && r.End>n)?new byte[B]:Journal.Read(editor.Disk,n*B,B));
        return b;
    }
    void WriteBytes(List<SpanRun> runs,long at,byte[] bytes) {
        for(int i=0;i<bytes.Length;) {
            long pos=at+i;int count=(int)Math.Min(bytes.Length-i,B-pos%B);
            Array.Copy(bytes,i,Block(SpanRun.At(runs,pos/B)),pos%B,count);i+=count;
        }
    }
    public void Resize(uint id,long length) {Set(id,length,0,null);}
    public void Write(uint id,long at,byte[] b) {
        Check(at>=0,"Negative file offset");
        Set(id,Math.Max(Journal.Get(Require(id).Body,88,8),checked(at+b.Length)),at,b);
    }
    void Set(uint id,long length,long at,byte[] b) {
        var r=Mutable(id);Check(!r.Dir && length>=0,"Expected file and nonnegative size");
        if(length>v.Capacity) throw new NoSpace("Volume is full");
        long old=Journal.Get(r.Body,88,8);
        var runs=SpanRun.Of(v.ById(id));
        long need=(length+B-1)/B,allocated=runs.Sum(x=>x.Count);
        if(need>allocated) space.Extend(runs,need-allocated);
        while(allocated>need) {
            var tail=runs.Last();long cut=Math.Min(tail.Count,allocated-need);
            tail.Count-=cut;space.Release(tail.End,cut);
            if(tail.Count==0) runs.RemoveAt(runs.Count-1);
            allocated-=cut;
        }
        if(length!=old) {
            long start=Math.Min(old,length),end=length>old?Math.Min(length,allocated*B):need*B;
            for(long p=start;p<end;) {
                int n=(int)Math.Min(end-p,B-p%B);
                Array.Clear(Block(SpanRun.At(runs,p/B)),(int)(p%B),n);p+=n;
            }
        }
        if(b!=null) WriteBytes(runs,at,b);
        SaveFork(r,0,runs,length);r.Stamp(now,true);
    }
}
