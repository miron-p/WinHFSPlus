using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

static class LabTests {
    public const string PathName="\\Docs\\Caf\u00e9.txt";
    static readonly byte[] patch=Encoding.ASCII.GetBytes("WORLD!");
    public static byte[] Sample(bool little) {
        byte[] b=Tests.Fixture();
        const int file=8192+250+8+18;
        Journal.Put(b,file+42,0x81a4,2);
        Journal.Put(b,file+100,2);
        Journal.Put(b,1024+272+12,16);
        Journal.Put(b,1024+112,8,8);
        Journal.Put(b,1024+124,1);
        Journal.Put(b,1024+128,6);
        Journal.Put(b,1024+132,1);
        int free=0;
        for(int i=0;i<64;i++)
            if(i<=4 || i==6 || (i>=8 && i<32) || i==40 || i==44 || i>=62)
                b[3072+i/8]|=(byte)(128>>(i%8));
            else free++;
        Journal.Put(b,1072,free);
        Array.Copy(b,1024,b,b.Length-1024,512);
        var h=new byte[512];
        Journal.Put(h,0,0x4a4e4c78,4,little);Journal.Put(h,4,0x12345678,4,little);
        Journal.Put(h,8,3072,8,little);Journal.Put(h,16,3072,8,little);
        Journal.Put(h,24,4096,8,little);Journal.Put(h,32,512,4,little);
        Journal.Put(h,40,512,4,little);Journal.Put(h,44,72,4,little);
        Journal.Put(h,36,Journal.Sum(h,44),4,little);
        h.CopyTo(b,12288);
        return b;
    }
    static void Check(bool ok,string message) {if(!ok) throw new Exception("Test failed: "+message);}
    static void Reject(Action work) {
        try {work();} catch(InvalidDataException) {return;}
        throw new Exception("Unexpected acceptance in "+work.Method.Name);
    }
    static void Interrupt(bool little,string stage) {
        var b=Sample(little);
        var s=new MemoryStream(b);
        var w=new Writer(s,PathName);
        var plan=w.Plan(511,patch,1234567);
        w.Log.AfterBarrier=delegate(string at) {if(at==stage) throw new IOException("injected");};
        try {w.Log.Commit(plan);throw new Exception("Missing interruption");}
        catch(IOException e) {Check(e.Message=="injected","injection");}
        var reopened=new MemoryStream(b);
        if(stage=="commit" || stage=="home") {
            if(stage=="commit") {
                // Simulate a crash after a prefix of home sectors was written,
                // plus a torn subsequent sector. The committed log is intact.
                for(int n=0;n<plan.Count;n++) {
                    var partial=(byte[])b.Clone();
                    foreach(var page in plan.Take(n))
                        page.Value.CopyTo(partial,(int)page.Key);
                    var next=plan.ElementAt(n);
                    Array.Copy(next.Value,0,partial,(int)next.Key,173);
                    partial[(int)next.Key+201]^=0x40;
                    var resume=new MemoryStream(partial);
                    new Journal(resume,2048).Apply(plan);
                    foreach(var page in plan)
                        Check(page.Value.SequenceEqual(Journal.Read(resume,page.Key,512)),"partial recovery");
                    new Writer(resume,PathName);
                }
            }
            Reject(delegate {new Volume(reopened,0);});
            var pending=new Journal(reopened,2048);
            var damaged=(byte[])b.Clone();
            damaged[12288+512+50]^=1;
            var altered=new MemoryStream(damaged);
            var snapshot=(byte[])damaged.Clone();
            Reject(delegate {new Journal(altered,2048).Apply(plan);});
            Check(damaged.SequenceEqual(snapshot),"reject before home writes");
            pending.Apply(plan);
        }
        var verify=new Writer(reopened,PathName);
        string text=Encoding.ASCII.GetString(verify.Volume.Read(verify.Target,511,6));
        Check(text==(stage=="payload"?"!hello":"WORLD!"),"post-crash "+stage);
        if(stage!="payload") Check(verify.Target.Modified==1234567,"timestamp");
    }
    public static void Run() {
        foreach(bool little in new[]{false,true}) {
            foreach(var stage in new[]{"payload","commit","home","checkpoint"}) Interrupt(little,stage);
            var b=Sample(little);
            var s=new MemoryStream(b);
            var w=new Writer(s,PathName);
            var old=(byte[])b.Clone();
            Reject(delegate {w.Write(512,patch);});
            Reject(delegate {w.Write(-1,patch);});
            Reject(delegate {w.Write(0,new byte[0]);});
            Check(b.SequenceEqual(old),"rejected operations changed image");
            for(int i=0;i<10;i++) w.Write(511,patch);
            var again=new Writer(s,PathName);
            Check(again.Volume.Read(again.Target,511,6).SequenceEqual(patch),"fragmented writes");
            Check(Journal.Get(b,1092)==10 && Journal.Get(b,12288+44,4,little)==82,"sequence and write count");
            Check(b[44*512+5]==0 && b[40*512+510]==0,"extent neighbors");
            b[3072+5]=0; Reject(delegate {new Writer(s,PathName);});
            b=Sample(little);b[1030]|=0x80; b[b.Length-1024+6]|=0x80;
            Reject(delegate {new Writer(new MemoryStream(b),PathName);});
            b=Sample(little);Journal.Put(b,8192+250+8+18+104,16);
            Reject(delegate {new Writer(new MemoryStream(b),PathName);});
        }
        Console.WriteLine("PASS | both byte orders, ring wrap, commit barriers, partial home writes, replay, checksum rejection, extent guard, bitmap, volume lock, EOF, timestamps");
    }
}
