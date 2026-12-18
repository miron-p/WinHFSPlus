#if CHECK_UI
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Collections.Generic;
using System.Web.Script.Serialization;

static class RecoveryTests {
    static void Check(bool ok,string reason) {if(!ok) throw new Exception("Recovery test: "+reason);}
    internal sealed class Faults : MemoryStream {
        public int Fail;
        public Faults(byte[] bytes):base(bytes,false) {}
        public override int Read(byte[] data,int at,int count) {
            if(Position==320*4096 && Fail>0) {Fail--;throw new IOException("Simulated source fault");}
            return base.Read(data,at,count);
        }
    }
    internal static byte[] Sample() {
        var disk=TreeLab.Sample();
        var rows=new List<CatalogRow> {CatalogRow.New(2,1,"Recovery",true,3800000000)};
        string[] names={"A:B?.txt","CON.txt","end. ","~h~name","a/b","A\\B",".Spotlight-V100","unsupported",
            "Read.txt","read.txt",new string('?',140),"Café.txt","..","empty","after.txt","z-large.dat"};
        foreach(string name in names) {
            var r=CatalogRow.New((uint)rows.Count+19,2,name,name==".Spotlight-V100",3800000000);
            if(name=="unsupported") r.Body[41]=32;
            if(name=="after.txt" || name=="z-large.dat") {
                int size=name=="after.txt"?32:1100000;
                int first=name=="after.txt"?320:321;
                int count=(size+4095)/4096;
                Journal.Put(r.Body,88,size,8);Journal.Put(r.Body,100,count);
                Journal.Put(r.Body,104,first);Journal.Put(r.Body,108,count);
                for(int i=0;i<size;i++) disk[first*4096+i]=(byte)(i+11);
            }
            rows.Add(r);
        }
        Journal.Put(rows[0].Body,4,names.Length);
        CatalogTree.Build(rows,CatalogTree.Header(32,true),32).CopyTo(disk,4*4096);
        return disk;
    }
    static void TestMount(string dir,byte[] bytes) {
        string image=Path.Combine(dir,"unsafe-names.img");
        File.WriteAllBytes(image,bytes);
        using(var item=new Item()) {
            item.OpenImage(image,null);
            var names=Directory.GetFileSystemEntries(item.Target).Select(p=>Path.GetFileName(p)).ToArray();
            Check(names.Length==14 && names.Contains("~h~A~003AB~003F.txt"),"Windows enumeration "+String.Join(" | ",names));
            Check(File.ReadAllBytes(Path.Combine(item.Target,"~h~A~003AB~003F.txt")).Length==0,"alias can be opened");
            Check(!names.Contains(".Spotlight-V100"),"filtered");
        }
    }
    public static void Run() {
        string dir=Directory.CreateDirectory(Path.GetFullPath("recovery-"+Guid.NewGuid().ToString("N"))).FullName;
        var source=Sample();
        TestMount(dir,source);
        var disk=new Faults(source);
        var v=new Volume(disk,0,disk.Length,true);
        var list=v.Listing(v.Root);
        Check(list.Length==16 && list.Select(e=>e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==16,"no skipped or duplicate names");
        foreach(var e in list) {
            Check(e.Name.IndexOfAny(Path.GetInvalidFileNameChars())<0 && !e.Name.EndsWith(".") && !e.Name.EndsWith(" ") && e.Name.Length<=255,"invalid alias");
            Check(v.Find("\\"+e.Name)==e,"correct object");
        }
        Check(v.Find(@"\CON.txt")==null && list.Count(e=>e.CatalogName.Equals("Read.txt",StringComparison.OrdinalIgnoreCase))==2,"device and case collision");
        Check(MacNames.Windows("COM¹.bin",7)!="COM¹.bin" && MacNames.Windows("ordinary~.txt",1)=="ordinary~.txt","devices");
        bool rejected=false;
        try {Recovery.Destination(dir,"X:\\",new[]{Path.GetPathRoot(dir)});}catch(IOException){rejected=true;}
        Check(rejected,"same-disk guard");
        var copy=new Recovery(v,true,false,CancellationToken.None);
        disk.Fail=1;copy.Run("\\",dir);
        Check(copy.Good==13 && copy.Hidden==2 && copy.Unsupported==1 && copy.Failed==0 && copy.Retries==1,copy.Summary);
        var parser=new JavaScriptSerializer();
        var records=File.ReadAllLines(Path.Combine(copy.Folder,"manifest.jsonl")).Select(line=>parser.Deserialize<Dictionary<string,object>>(line)).ToList();
        Check(records.Count==17 && records.Any(r=>(string)r["originalName"]=="A:B?.txt"),"original mapping");
        foreach(var row in records.Where(r=>(string)r["status"]=="verified")) {
            string path=Path.Combine(copy.Folder,(string)row["output"]);
            Check(File.Exists(path),"missing result");
            using(var sha=System.Security.Cryptography.SHA256.Create())
                Check(BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-","")==(string)row["sha256"],"reported SHA-256");
        }
        var audit=new Recovery(v,false,true,CancellationToken.None);
        disk.Fail=3;audit.Run("\\",dir);
        Check(!Directory.Exists(Path.Combine(audit.Folder,"Data")) && audit.Unreadable==1 && audit.Good==13 &&
            audit.Folders==2 && audit.Retries==2 && File.ReadAllText(Path.Combine(audit.Folder,"issues.txt")).Contains("Simulated source fault"),audit.Summary);
        var mismatch=new Recovery(v,true,false,CancellationToken.None);
        mismatch.BeforeVerify=p=>File.WriteAllBytes(p,new byte[32]);
        mismatch.Run(@"\after.txt",dir);
        Check(mismatch.Good==0 && mismatch.DestinationErrors==1 && !Directory.GetFiles(mismatch.Folder,"*.txt",SearchOption.AllDirectories).Any(p=>p.EndsWith("after.txt")) &&
            !Directory.GetFiles(mismatch.Folder,"partial-*").Any(),"corrupt output published");
        using(var cts=new CancellationTokenSource()) {
            var cancelled=new Recovery(v,true,false,cts.Token){Archive=true};
            cancelled.AfterWrite=n=>cts.Cancel();
            cancelled.Run(@"\z-large.dat",dir);
            var partial=Directory.GetFiles(Path.Combine(cancelled.Folder,"Pending"),"*.part").Single();
            Check(cancelled.Cancelled && cancelled.Good==0 && new FileInfo(partial).Length==1048576,"pause saves prefix");
            var reopened=new Volume(new MemoryStream(source,false),0,source.Length,true);
            var next=new Recovery(reopened,true,true,CancellationToken.None);
            next.Resume(cancelled.Folder);
            var final=Path.Combine(next.Folder,"Data","z-large.dat");
            Check(next.Archive && next.Archived==1 && next.Good==1 && next.Continued==1 && next.ReusedBytes==1048576 && !File.Exists(partial),"byte resume");
            Check(File.ReadAllBytes(final).SequenceEqual(source.Skip(321*4096).Take(1100000)),"resumed bytes");
            var again=new Recovery(reopened,true,false,CancellationToken.None);
            again.Resume(next.Folder);
            Check(again.Reused==1 && again.Good==1 && again.ReusedBytes==1100000,"completed recheck");
            File.WriteAllText(final,"user data");
            var conflict=new Recovery(reopened,true,false,CancellationToken.None);
            conflict.Resume(next.Folder);
            Check(conflict.DestinationErrors==1 && File.ReadAllText(final)=="user data","never overwrite");
            var wrong=new Volume(new MemoryStream(TreeLab.Sample(),false),0);
            wrong.VolumeId="different";
            bool denied=false;
            try {new Recovery(wrong,true,false,CancellationToken.None).Resume(next.Folder);} catch(IOException) {denied=true;}
            Check(denied,"reject wrong volume");
            var corrupt=new Recovery(v,true,false,CancellationToken.None);
            corrupt.Resume(mismatch.Folder);
            Check(corrupt.Good==0 && corrupt.DestinationErrors==1,"reject changed partial");
            Console.WriteLine("PASS | paused at 1 MiB, new reader resumed, verified existing, protected conflicts, rejected altered partial and wrong volume");
        }
        Console.WriteLine("PASS | alias mounts, case collision, exact name manifest, hidden filtering, SHA-256, retries, source faults, mismatch rejection, cancellation");
    }
}
#endif
