using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

sealed class SpanRun {
    public long Start,Count;
    public long End {get{return Start+Count;}}
    public SpanRun(long start,long count) { Start=start;Count=count; }
    public static List<SpanRun> Of(Entry f) {
        return f==null?new List<SpanRun>():f.Runs.Select(r=>new SpanRun(r.Item1/4096,r.Item2/4096)).ToList();
    }
    public static long At(List<SpanRun> list,long logical) {
        foreach(var run in list) {if(logical<run.Count) return run.Start+logical;logical-=run.Count;}
        throw new InvalidDataException("Logical block outside fork");
    }
}

// Store occupied ranges, never a HashSet entry per allocation block. Only bitmap
// sectors touched by this transaction are retained after the initial audit.
sealed class Allocation {
    readonly Volume v;
    readonly Entry file;
    readonly long blocks;
    readonly List<SpanRun> occupied=new List<SpanRun>(),gaps=new List<SpanRun>();
    public readonly List<SpanRun> Fresh=new List<SpanRun>();
    readonly Dictionary<long,byte[]> dirty=new Dictionary<long,byte[]>();
    public long Free,Hint;
    public Allocation(Volume view,Entry bitmap) {
        v=view;file=bitmap;blocks=v.Capacity/4096;
        Journal.Check(file.Size>=(blocks+7)/8 && file.Size%512==0,"Invalid allocation file");
    }
    public void Claim(long pos,long bytes) {
        Journal.Check(pos>=0 && pos%4096==0 && bytes>0 && bytes%4096==0 && pos<=v.Capacity-bytes,"Bad allocation range");
        occupied.Add(new SpanRun(pos/4096,bytes/4096));
    }
    static void Fill(byte[] page,long start,long count,bool used) {
        while(count>0 && (start&7)!=0) { Draft.Mark(page,(int)start++,used);count--; }
        int bytes=(int)(count/8);
        if(used) for(int i=0;i<bytes;i++) page[start/8+i]=255;
        else Array.Clear(page,(int)(start/8),bytes);
        start+=bytes*8;count-=bytes*8;
        while(count-->0) Draft.Mark(page,(int)start++,used);
    }
    public void Validate(bool audit,long hint) {
        long end=0;
        occupied.Sort((x,y)=>x.Start.CompareTo(y.Start));
        foreach(var r in occupied) {
            Journal.Check(r.Start>=end,"Overlapping block ownership");
            if(r.Start>end) gaps.Add(new SpanRun(end,r.Start-end));
            end=r.End;
        }
        Journal.Check(end==blocks,"Missing volume trailer");
        Free=gaps.Sum(r=>r.Count);Hint=hint<blocks?hint:0;
        Journal.Check(Free==v.Free/4096,"Free block count mismatch");
        if(!audit) return;
        int idx=0;
        for(long pos=0;pos<blocks;) {
            long length=Math.Min(8*1024*1024,blocks-pos);
            var expected=new byte[(length+7)/8];
            while(idx<occupied.Count && occupied[idx].Start<pos+length) {
                var r=occupied[idx];long first=Math.Max(pos,r.Start);
                Fill(expected,first-pos,Math.Min(pos+length,r.End)-first,true);
                if(r.End>pos+length) break;
                idx++;
            }
            byte[] actual=v.Read(file,pos/8,expected.Length);
            if(length%8!=0) actual[actual.Length-1]&=(byte)(255<<(8-(int)(length%8)));
            for(int i=0;i<actual.Length;i++)
                if(actual[i]!=expected[i]) throw new InvalidDataException("Bitmap does not match fork ownership");
            pos+=length;
        }
    }
    void Change(long start,long count,bool used) {
        while(count>0) {
            long sector=start/4096,offset=start%4096,n=Math.Min(count,4096-offset);
            byte[] page;
            if(!dirty.TryGetValue(sector,out page)) {
                if(dirty.Count>=4094) throw new NoSpace("Too many bitmap sectors for one transaction");
                dirty.Add(sector,page=v.Read(file,sector*512,512));
            }
            Fill(page,offset,n,used);
            Free+=used?-n:n;start+=n;count-=n;
        }
    }
    public void Release(long start,long count) {Change(start,count,false);Hint=Math.Min(start,Hint);}
    public void Extend(List<SpanRun> runs,long count) {
        if(count>Free) throw new NoSpace("Insufficient free space");
        long goal=runs.Count==0?Hint:runs.Last().End;
        // Prefer continuation, then start at the allocator's hint and wrap.
        foreach(var gap in gaps.OrderBy(g=>g.Start<=goal && goal<g.End?0:g.Start>=goal?1:2).ToList()) {
            if(count==0) break;
            long a=gap.Start<=goal && goal<gap.End?goal:gap.Start;
            long n=Math.Min(count,gap.End-a);
            Take(runs,a,n);count-=n;
            if(a>gap.Start && count>0) {
                n=Math.Min(count,a-gap.Start);Take(runs,gap.Start,n);count-=n;
            }
        }
        if(count!=0) throw new NoSpace("No available range");
    }
    void Take(List<SpanRun> runs,long a,long n) {
        Change(a,n,true);Fresh.Add(new SpanRun(a,n));
        if(runs.Count!=0 && runs.Last().End==a) runs.Last().Count+=n;
        else runs.Add(new SpanRun(a,n));
        Hint=(a+n)%blocks;
    }
    public void Stage(SortedDictionary<long,byte[]> plan) {
        foreach(var p in dirty) plan.Add(Volume.Physical(file,p.Key*512),p.Value);
    }
    public void Initialize(Stream disk) {
        byte[] zeros=new byte[1048576];
        foreach(var r in Fresh) {
            disk.Position=r.Start*4096;
            for(long n=r.Count*4096;n>0;n-=zeros.Length) disk.Write(zeros,0,(int)Math.Min(n,zeros.Length));
        }
    }
}
