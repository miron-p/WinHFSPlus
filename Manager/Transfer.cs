using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;

sealed partial class Recovery {
    public bool PreScan,Counted;
    public long TotalBytes,Required,Available=-1,Processed,Current,Transferred;
    public int TotalFiles,ProcessedFiles;
    readonly Stopwatch clock=new Stopwatch();
    readonly HashSet<uint> plannedLinks=new HashSet<uint>();
    bool estimateIncomplete;
    public bool CapacityStop;
    public int Percent {
        get {
            if(!Counted) return -1;
            double part=TotalBytes>0?(Processed+(double)Current)/TotalBytes:(double)ProcessedFiles/Math.Max(1,TotalFiles);
            return (int)Math.Max(0,Math.Min(clock.IsRunning?99:100,part*100));
        }
    }
    static string Amount(double n) {
        string[] units={"B","KiB","MiB","GiB","TiB","PiB"};
        int u=0;
        while(n>=1024 && u<units.Length-1) {u++;n/=1024;}
        return n.ToString("0.#")+" "+units[u];
    }
    public string Statistics {
        get {
            double elapsed=clock.Elapsed.TotalSeconds;
            long done=Processed+Current;
            string rate=elapsed>=0.1?Amount(Transferred/elapsed)+"/s":clock.IsRunning?"Calculating speed":"Ready";
            string eta="";
            if(clock.IsRunning && Counted && done>0 && done<TotalBytes && elapsed>=2) {
                double left=(TotalBytes-done)*elapsed/done;
                eta=left>=86400?"   ·   "+(left/86400).ToString("0.#")+" d left":
                    "   ·   "+TimeSpan.FromSeconds(left).ToString(@"hh\:mm\:ss")+" left";
            }
            return (Counted?Percent+"%   ·   ":"")+"Progress "+Amount(done)+(Counted?" / "+Amount(TotalBytes):"")+"   ·   "+rate+eta+
                "\r\nFiles "+ProcessedFiles+(Counted?" / "+TotalFiles:"")+"   ·   "+Good+(copy?" verified":" readable")+
                "   ·   "+(QuickSkipped+Carried)+" reused   ·   "+(Failed+Unsupported)+" issues";
        }
    }
    public string Space {
        get {return !copy || Available<0?"":Amount(Available)+" free at start"+
            (PreScan && Counted && Strategy!=ResumeMode.FailedOnly?"   ·   "+Amount(Required)+" estimated payload"+(estimateIncomplete?" (partial)":""):"");}
    }
    long Needed(string path,long size) {
        if(!resuming || !File.Exists(path)) return size;
        CheckFilePath(path);
        return Math.Max(0,size-new FileInfo(path).Length);
    }
    void Count(Entry e,string output,int depth) {
        cancel.ThrowIfCancellationRequested();
        if(depth>512 || e.Unsupported) {estimateIncomplete=true;return;}
        output=Shorten(e,output);
        if(copy && Archive) {
            try {
                int i=0;
                foreach(var stream in volume.Streams(e).OrderBy(x=>x.Key,StringComparer.Ordinal)) {
                    string name=e.Id.ToString("X8")+"-"+(i++).ToString("X4")+".bin";
                    Required=checked(Required+Needed(Path.Combine(MetadataRoot,name),stream.Value.Size));
                }
            } catch(Exception ex) {if(!Expected(ex)) throw;estimateIncomplete=true;}
        }
        if(!e.Directory) {
            TotalFiles++;TotalBytes=checked(TotalBytes+e.Size);
            if(copy && (!ntfs || e.Inode==null || plannedLinks.Add(e.Content.Id))) {
                long n=Needed(Path.Combine(Folder,output),e.Size);
                if(n==e.Size) n=Needed(Path.Combine(Pending,e.Id.ToString("X8")+".part"),e.Size);
                Required=checked(Required+n);
            }
            if(TotalFiles%64==0) Progress="Estimating   ·   "+TotalFiles+" files   ·   "+Amount(TotalBytes);
            return;
        }
        Entry[] rows;
        try {rows=volume.Listing(e);}
        catch(Exception ex) {if(!Expected(ex)) throw;estimateIncomplete=true;return;}
        foreach(var child in rows)
            if(includeHidden || !child.MacHidden) Count(child,Path.Combine(output,child.Name),depth+1);
    }
    void StartWork(Entry start,string output) {
        if(PreScan) {
            Progress="Counting files and estimating space...";
            Count(start,output,0);
            Counted=true;
            if(copy && Required>Available) {
                CapacityStop=true;
                throw new OperationCanceledException();
            }
        }
        clock.Start();
    }
}
