#if CHECK_UI
using System;
using System.IO;
using System.Linq;
using System.Threading;

static class TransferTests {
    static void Check(bool ok,string s) {if(!ok) throw new Exception("Transfer: "+s);}
    static Recovery.Offline Verify(string folder) {
        var result=new Recovery.Offline(CancellationToken.None);
        result.Run(folder);return result;
    }
    static void Reject(string folder) {
        try {Verify(folder);throw new Exception("Damaged report accepted");}
        catch(InvalidDataException){}
    }
    public static void Run() {
        string dir=Directory.CreateDirectory(Path.GetFullPath("verify-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
        var disk=new RecoveryTests.Faults(RecoveryTests.Sample());
        var v=new Volume(disk,0,disk.Length,true);
        var ct=CancellationToken.None;
        var huge=v.Find(@"\after.txt");
        long realSize=huge.Size;
        huge.Size=1L<<60;
        var limited=new Recovery(v,true,false,ct){PreScan=true};
        limited.Run(@"\after.txt",dir);
        Check(limited.CapacityStop && limited.Cancelled && limited.Transferred==0 && Verify(limited.Folder).Partial,"space guard");
        huge.Size=realSize;
        using(var stop=new CancellationTokenSource()) {
            stop.Cancel();
            try {new Recovery.Offline(stop.Token).Run(limited.Folder);throw new Exception("Cancelled empty verification accepted");}
            catch(OperationCanceledException){}
        }
        var job=new Recovery(v,true,false,ct){PreScan=true,Archive=true};
        job.Run(@"\after.txt",dir);
        Check(job.TotalFiles==1 && job.Required==32 && job.TotalBytes==32 && job.Percent==100 && job.ProcessedFiles==1,job.Statistics);
        var result=Verify(job.Folder);
        Check(result.Clean && result.Matched==1 && result.Metadata==1,result.Summary);
        disk.Fail=3;
        var quick=new Recovery(v,true,false,ct){Strategy=ResumeMode.Quick,PreScan=true};
        quick.Resume(job.Folder);
        Check(quick.QuickSkipped==1 && quick.Good==0 && disk.Fail==3 && quick.Required==0 && Verify(job.Folder).Clean,quick.Summary);
        disk.Fail=0;
        var file=Path.Combine(job.Folder,"Data","after.txt");
        var metadata=Directory.GetFiles(Path.Combine(job.Folder,"Metadata"),"*.json").Single();
        var original=File.ReadAllBytes(metadata);
        File.WriteAllText(metadata,"{}");
        Check(Verify(job.Folder).MetadataErrors==1,"changed metadata");
        File.WriteAllBytes(metadata,original);
        File.WriteAllBytes(file,new byte[32]);
        Check(Verify(job.Folder).Changed==1,"changed data");
        var conflict=new Recovery(v,true,false,ct){Strategy=ResumeMode.Quick};
        conflict.Resume(job.Folder);
        Check(conflict.Failed==1 && conflict.QuickSkipped==0,"changed file quick skipped");
        var same=new Recovery(v,true,false,ct);
        same.Run(@"\after.txt",dir);
        var sameFile=Path.Combine(same.Folder,"Data","after.txt");
        var before=File.GetLastWriteTimeUtc(sameFile);
        File.WriteAllBytes(sameFile,new byte[32]);File.SetLastWriteTimeUtc(sameFile,before);
        var fast=new Recovery(v,true,false,ct){Strategy=ResumeMode.Quick};
        fast.Resume(same.Folder);
        Check(fast.QuickSkipped==1 && Verify(same.Folder).Changed==1,"offline must catch preserved-time changes");
        var single=new Recovery(v,true,false,ct);
        single.Run(@"\after.txt",dir);
        File.Move(Path.Combine(single.Folder,"Data","after.txt"),Path.Combine(single.Folder,"moved"));
        Check(Verify(single.Folder).Missing==1,"missing output");
        File.AppendAllText(Path.Combine(single.Folder,"manifest.jsonl"),"{}");
        Reject(single.Folder);
        Console.WriteLine("PASS | low space, cancellation, preserved-date edit detected offline");
        Console.WriteLine("PASS | offline data, metadata, missing file, altered manifest, quick identity, preflight totals");
        using(var stop=new CancellationTokenSource()) {
            var p=new Recovery(v,true,false,stop.Token);
            p.AfterWrite=n=>stop.Cancel();
            p.Run(@"\z-large.dat",dir);
            Check(Verify(p.Folder).Partial && !Verify(p.Folder).Clean,"paused treated as complete");
            var next=new Recovery(v,true,false,ct){Strategy=ResumeMode.Quick,PreScan=true};
            next.Resume(p.Folder);
            Check(next.Continued==1 && next.Required==1100000-1048576 && Verify(p.Folder).Clean,"checked partial resume");
        }
        var many=new Recovery(v,true,false,ct){PreScan=true};
        disk.Fail=3;
        many.Run("\\",dir);
        Check(many.Failed==1 && many.Good==12 && many.TotalFiles==13,many.Summary);
        var retry=new Recovery(v,true,false,ct){Strategy=ResumeMode.FailedOnly};
        retry.Resume(many.Folder);
        Check(retry.Carried==12 && retry.Good==1 && retry.Failed==0 && retry.Transferred==32,retry.Summary);
        var retryReport=Verify(many.Folder);
        Check(retryReport.Matched==13 && retryReport.Excluded==1 && retryReport.Skipped==2,retryReport.Summary);
        Console.WriteLine("PASS | partial checks, targeted retry transfers 32 bytes, 12 earlier results retained, hidden and unsupported counts");
    }
}
#endif
