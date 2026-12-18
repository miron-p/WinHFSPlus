using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;

// A virtual sparse stream for address tests. No giant file or physical disk.
sealed class SparseTestImage : Stream {
    readonly Dictionary<long,byte[]> pages=new Dictionary<long,byte[]>();
    readonly long size;
    public SparseTestImage(long n) {size=n;}
    public override long Position {get;set;}
    public override long Length {get{return size;}}
    public override bool CanRead {get{return true;}}
    public override bool CanWrite {get{return true;}}
    public override bool CanSeek {get{return true;}}
    public override void Flush() {}
    public override void SetLength(long n) {throw new NotSupportedException();}
    public override long Seek(long n,SeekOrigin o) {return Position=checked((o==SeekOrigin.Begin?0:o==SeekOrigin.Current?Position:size)+n);}
    public override int Read(byte[] b,int at,int count) {
        count=(int)Math.Min(count,size-Position);
        Array.Clear(b,at,count);
        for(int p=0;p<count;) {
            int offset=(int)(Position%4096),n=Math.Min(count-p,4096-offset);
            byte[] page;
            if(pages.TryGetValue(Position/4096,out page)) Array.Copy(page,offset,b,p+at,n);
            Position+=n;p+=n;
        }
        return count;
    }
    public override void Write(byte[] b,int at,int count) {
        Journal.Check(Position>=0 && Position<=size-count,"Test disk bounds");
        while(count>0) {
            int offset=(int)(Position%4096),n=Math.Min(count,4096-offset);
            long key=Position/4096;
            byte[] page;
            if(!pages.TryGetValue(key,out page)) pages.Add(key,page=new byte[4096]);
            Array.Copy(b,at,page,offset,n);
            Position+=n;at+=n;count-=n;
        }
    }
    public void At(long p,byte[] b) {Position=p;Write(b,0,b.Length);}
}

static class MacTests {
    static void Check(bool ok,string s) {if(!ok) throw new Exception("Metadata test failed: "+s);}
    static void Large() {
        const long total=3L<<30,high=0x90000000L,block=4096,bitmapStart=317,bitmapBlocks=total/8/block;
        const int fileBlocks=(1<<20)+1;
        var s=new SparseTestImage(total*block);
        var b=TreeLab.Sample();
        var small=new Volume(new MemoryStream(b),0);
        int p=4*4096+(int)small.ById(19).Record;
        Journal.Put(b,p+88,(long)fileBlocks*block,8);Journal.Put(b,p+100,fileBlocks);
        Journal.Put(b,p+104,high);Journal.Put(b,p+108,fileBlocks);
        Journal.Put(b,1024+44,total);
        Journal.Put(b,1024+48,total-(317-2+bitmapBlocks+fileBlocks));
        Journal.Put(b,1024+52,high+fileBlocks);
        Journal.Put(b,1024+112,total/8,8);Journal.Put(b,1024+124,bitmapBlocks);
        Journal.Put(b,1024+128,bitmapStart);Journal.Put(b,1024+132,bitmapBlocks);
        s.Write(b,0,317*4096);s.At(s.Length-1024,Journal.Read(s,1024,512));
        var head=new byte[16384];
        for(int i=0;i<bitmapStart+bitmapBlocks;i++) if(i!=2 && i!=3 && i!=292) Draft.Mark(head,i,true);
        s.At(bitmapStart*block,head);
        var used=Enumerable.Repeat((byte)255,fileBlocks/8+1).ToArray();
        used[used.Length-1]=128;
        s.At(bitmapStart*block+high/8,used);
        s.At(bitmapStart*block+total/8-1,new byte[]{1});
        var e=new TreeEditor(s);
        long off=(1L<<32)+27;
        byte[] text=Encoding.ASCII.GetBytes("high address");
        e.Change(d=>d.Write(19,off,text));
        e.Change(d=>d.Resize(19,(fileBlocks+1L)*block));
        Check(Journal.Read(s,high*block+off,text.Length).SequenceEqual(text),"physical offset > 8 TiB");
        var reopened=new TreeEditor(s);
        Check(reopened.View.Capacity==12L<<40 && reopened.View.Read(reopened.View.ById(19),off,text.Length).SequenceEqual(text),"12 TiB reopen");
        Console.WriteLine("PASS | sparse 12 TiB volume, high unsigned block ID, file offset over 4 GiB, bitmap audit and growth");
    }
    public static void Run() {
        var mem=new MemoryStream(TreeLab.Sample());
        var e=new TreeEditor(mem);long free=e.View.Free;
        byte[] finder=new byte[32];Encoding.ASCII.GetBytes("TEXTttxt").CopyTo(finder,0);
        byte[] tags=Encoding.UTF8.GetBytes("test metadata");
        var bytes=new byte[17*4096-25];new Random(777).NextBytes(bytes);
        var ids=new List<uint>();
        for(int i=0;i<108;i++) {
            uint id=0;e.Change(d=>id=d.Create("\\pad"+i,false));
            e.Change(d=>d.Resize(id,4096));ids.Add(id);
        }
        for(int i=0;i<ids.Count;i+=2) e.Change(d=>d.Delete(ids[i]));
        e.Change(d=>d.Metadata(19,Volume.Resource,bytes));
        e.Change(d=>d.Metadata(19,"org.winhfsplus.large",bytes));
        e.Change(d=>d.Metadata(19,Volume.Finder,finder));
        e.Change(d=>d.Metadata(19,"org.winhfsplus.tag",tags));
        e.Change(d=>d.Metadata(18,"org.winhfsplus.folder",tags));
        uint file=0;e.Change(d=>file=d.Create("\\data",false));
        e.Change(d=>d.Write(file,0,bytes));
        e.Change(d=>d.Move(19,"\\Moved",false));
        var after=new Volume(mem,0,mem.Length,true);
        after.EnsureChildren(after.Root);
        var openFile=after.Find("\\Moved");
        var map=after.Streams(openFile.Id);
        foreach(var name in new[]{Volume.Resource,"org.winhfsplus.large"}) {
            Check(map[name].Runs.Count>8 && after.Read(map[name],0,bytes.Length).SequenceEqual(bytes),"fragmented "+name);
        }
        Check(after.ById(file).Runs.Count>8 && after.Read(after.ById(file),0,bytes.Length).SequenceEqual(bytes),"fragmented data");
        after.RowBudget=1;
        after.Listing(after.Find(@"\Documents"));
        var held=after.Streams(openFile);
        Check(held[Volume.Resource].Size==bytes.Length && after.Read(held[Volume.Finder],0,32).SequenceEqual(finder),"metadata after eviction");
        Check(after.Read(map[Volume.Finder],0,32).SequenceEqual(finder) &&
            after.Read(map["org.winhfsplus.tag"],0,tags.Length).SequenceEqual(tags),"FinderInfo and inline");
        e.Change(d=>d.Metadata(19,"org.winhfsplus.large",tags));
        e.Change(d=>d.Metadata(19,Volume.Resource,null));
        Check(!e.View.Streams(19).ContainsKey(Volume.Resource),"resource removal");
        e.Change(d=>d.Metadata(18,"org.winhfsplus.folder",null));
        e.Change(d=>d.Resize(file,42));e.Change(d=>d.Delete(file));
        e.Change(d=>d.Delete(19));
        for(int i=1;i<ids.Count;i+=2) e.Change(d=>d.Delete(ids[i]));
        Check(e.View.Free==free+4096 && e.View.Overflow.Count==0 && e.View.Metadata.Count==0,"metadata cleanup");
        Console.WriteLine("PASS | inline, fork and continuation attributes, FinderInfo, resource and data overflow, moves, replacement, deallocation");
        Large();
    }
}
