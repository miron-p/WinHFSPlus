using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Collections.Generic;

// Only Windows-safe names and generated identifiers are used for output.
sealed partial class Recovery {
    readonly Volume volume;
    readonly bool copy;
    bool includeHidden,resuming;
    readonly CancellationToken cancel;
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    readonly byte[] buffer=new byte[1024*1024];
    StreamWriter manifest,issues,names;
    public string Folder,Summary,ReportFolder;
    public int Reused,Continued;
    public long ReusedBytes;
    sealed class State {
        public int Version {get;set;}
        public bool Archive {get;set;}
        public bool Links {get;set;}
        public string Volume {get;set;}
        public string Source {get;set;}
        public bool IncludeHidden {get;set;}
    }
    string Identity {get{return volume.VolumeId+"-"+volume.Root.Created+"-"+volume.Capacity;}}
    string Pending {get{return Path.Combine(Folder,"Pending");}}
    string Report(string name) {return Path.Combine(ReportFolder,name);}
    public volatile string Progress="Preparing...";
    public int Good,Failed,Unsupported,Hidden,Folders,Retries,Renamed,Unreadable,DestinationErrors;
    public long Bytes;
    public bool Cancelled;
#if CHECK_UI
    public Action<string> BeforeVerify;
    public Action<long> AfterWrite;
#endif
    public Recovery(Volume v,bool copying,bool hidden,CancellationToken token) {
        volume=v;copy=copying;includeHidden=hidden;cancel=token;
    }
    static StreamWriter NewLog(string file) {
        return new StreamWriter(new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(false));
    }
    static void CheckDirectory(string path) {
        var parent=new DirectoryInfo(path);
        for(;parent!=null;parent=parent.Parent)
            if(!parent.Exists || (parent.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Choose a local folder without links or mounted folders.");
    }
    public static string Destination(string path,string sourceRoot,IEnumerable<string> otherPartitions) {
        if(String.IsNullOrWhiteSpace(path) || path.Length<3 || path[1]!=':' || path[2]!='\\' || path.IndexOf(':',2)>=0)
            throw new IOException("Choose a local drive folder.");
        string full=Path.GetFullPath(path);
        string root=Path.GetPathRoot(full);
        if(String.Equals(root,sourceRoot,StringComparison.OrdinalIgnoreCase) ||
            otherPartitions.Any(p=>String.Equals(p,root,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Choose a different destination disk.");
        var drive=new DriveInfo(root);
        if((drive.DriveType!=DriveType.Fixed && drive.DriveType!=DriveType.Removable) ||
            drive.DriveFormat.StartsWith("WinHFS",StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a writable local Windows disk.");
        CheckDirectory(full);
        return full;
    }
    public void Run(string relative,string destination) {
        Folder=Path.Combine(destination,"WinHFS-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
        if(Folder.Length>190) throw new IOException("Choose a shorter destination path.");
        if(Directory.Exists(Folder)) throw new IOException("Output folder already exists.");
        Directory.CreateDirectory(Folder);
        CheckDirectory(Folder);
        ReportFolder=Folder;
        if(!copy) {Process(relative);return;}
        string state=Path.Combine(Folder,"job.json");
        using(var file=new FileStream(state,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            var bytes=Encoding.UTF8.GetBytes(json.Serialize(new State {Version=3,Archive=Archive,Links=PreserveLinks,Source=relative,Volume=Identity,IncludeHidden=includeHidden}));
            jobDigest=Digest(bytes);
            file.Write(bytes,0,bytes.Length);file.Flush(true);
            Process(relative);
        }
    }
    public void Resume(string folder) {
        if(!copy) throw new InvalidOperationException("Only copy jobs can resume.");
        CheckDirectory(folder);
        string state=Path.Combine(folder,"job.json");
        if(!File.Exists(state) || (File.GetAttributes(state)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Select the original WinHFS results folder containing job.json.");
        using(var file=new FileStream(state,FileMode.Open,FileAccess.Read,FileShare.None))
        using(var reader=new StreamReader(file,Encoding.UTF8)) {
            if(file.Length>65536) throw new IOException("Invalid job record.");
            string text=reader.ReadToEnd();
            jobDigest=Digest(Encoding.UTF8.GetBytes(text));
            var job=json.Deserialize<State>(text);
            if(job==null || (job.Version<1 || job.Version>3) || job.Volume!=Identity || String.IsNullOrEmpty(job.Source) || job.Source[0]!='\\')
                throw new IOException("Wrong source volume or invalid copy job.");
            Archive=job.Version>=2 && job.Archive;
            PreserveLinks=job.Version>=2 && job.Links;
            includeHidden=job.IncludeHidden;resuming=true;
            Folder=folder;
            string previous=Latest(folder);
            using(identityHasher=Strategy==ResumeMode.Quick?SHA256.Create():null) {
                PrepareHistory(job,previous);
                int next=Sequence(Path.GetFileName(previous))+1;
                ReportFolder=Path.Combine(Folder,"Resume-"+next.ToString("D8")+"-"+Guid.NewGuid().ToString("N").Substring(0,8));
                Directory.CreateDirectory(ReportFolder);CheckDirectory(ReportFolder);
                Process(job.Source);
            }
        }
    }
    void Process(string relative) {
        using(manifest=NewLog(Report("manifest.jsonl")))
        using(names=NewLog(Report("names.txt")))
        using(issues=NewLog(Report("issues.txt"))) {
            try {
                cancel.ThrowIfCancellationRequested();
                if(copy) {
                    Available=new DriveInfo(Path.GetPathRoot(Folder)).AvailableFreeSpace;
                    if(Archive) {
                        Directory.CreateDirectory(MetadataRoot);CheckDirectory(MetadataRoot);
                    }
                    ntfs=PreserveLinks && new DriveInfo(Path.GetPathRoot(Folder)).DriveFormat=="NTFS";
                    foreach(string part in new[]{"Data","LongNames","Pending"}) {
                        string dir=Path.Combine(Folder,part);
                        Directory.CreateDirectory(dir);CheckDirectory(dir);
                    }
                }
                if(Strategy==ResumeMode.FailedOnly) {clock.Start();RetryFiles(relative);}
                else {
                    Entry start=null;
                    try {start=volume.Find(relative);}
                    catch(Exception e) {if(!Expected(e))throw;Problem(null,relative,"source",e.Message);}
                    if(start==null) {
                        if(Failed==0) Problem(null,relative,"source","Selection not found. Use the displayed Windows name.");
                    } else {
                        string output=start==volume.Root?"Data":Path.Combine("Data",start.Name);
                        StartWork(start,output);
                        Walk(start,relative,output,0);
                    }
                }
            } catch(OperationCanceledException) {Cancelled=true;}
            clock.Stop();
            Progress="Finalizing report...";
            manifest.Flush();issues.Flush();names.Flush();
            Summary=(CapacityStop?"Insufficient space. Free space and resume. ":Cancelled?(copy?"Paused. Resume from the results folder. ":"Scan cancelled. " ):Failed+Unsupported>0?"Finished with issues. ":"Finished. ")+
                Good+(copy?" verified":" readable")+((QuickSkipped+Carried)>0?", "+(QuickSkipped+Carried)+" not rehashed":"")+", "+Failed+" failed, "+Unsupported+" unsupported, "+Hidden+" hidden skipped.";
            using(var log=NewLog(Report("summary.txt"))) {
                log.WriteLine(Summary);
                log.WriteLine("Volume "+json.Serialize(volume.Root.CatalogName)+"   Selection "+json.Serialize(relative));
                log.WriteLine("Mode "+Strategy+"   Quick matches "+QuickSkipped+"   Carried forward "+Carried+"   "+Space);
                log.WriteLine("Bytes checked "+Bytes+"   Folders listed "+Folders+"   Retries "+Retries);
                log.WriteLine("Existing verified files "+Reused+"   Partial files continued "+Continued+"   Reused bytes "+ReusedBytes);
                if(copy) log.WriteLine("To resume, choose the original results folder containing job.json. Keep Pending intact.");
                log.WriteLine("Source errors "+Unreadable+"   Destination or verification errors "+DestinationErrors+"   Mapped names "+Renamed);
                log.WriteLine(!copy?"Logical file data scan.":Archive?"Archival copy. Keep Metadata with Data and manifest.jsonl.":"Standard copy. File contents and dates.");
                log.WriteLine("NTFS links created "+Linked+"   Metadata records verified "+Archived);
                log.WriteLine("Each skipped or failed folder counts once. Its descendants are not counted. Journal and HFS+ private records are excluded.");
                log.WriteLine("names.txt maps translated names and shortened output paths to the original Mac names.");
                log.WriteLine("manifest.jsonl records original names, Windows paths, output paths and SHA-256 results. See issues.txt for problems.");
            }
        }
        if(copy) SealReport();
    }
    static bool Expected(Exception e) {
        return e is IOException || e is UnauthorizedAccessException || e is NotSupportedException ||
            e is ArgumentException || e is InvalidDataException || e is System.Security.SecurityException;
    }
    void Record(Entry e,string path,string output,string status,string hash,string reason,string stamp=null) {
        if(e!=null && (e.Aliased || (output!=null && output.StartsWith("LongNames\\",StringComparison.Ordinal))))
            names.WriteLine("Windows "+json.Serialize(path)+"   Mac name "+json.Serialize(e.CatalogName)+"   Output "+json.Serialize(output));
        WriteRow(json.Serialize(new {
            stamp,created=e==null?0:e.Created,modified=e==null?0:e.Modified,changed=e==null?0:e.Content.Changed,
            status,source=path,originalName=e==null?null:e.CatalogName,
            id=e==null?0:e.Id,parent=e==null?0:e.Parent,directory=e!=null && e.Directory,
            bytes=e==null?0:e.Size,output,sha256=hash,reason,
            contentId=e==null?0:e.Content.Id,linkRef=e==null?0:e.LinkRef,
            metadata=Archive && e!=null && metadataId==e.Id?metadataDigest:null
        }));
    }
    void Problem(Entry e,string path,string status,string reason) {
        if(status=="unsupported") Unsupported++;
        else {Failed++;if(status=="source") Unreadable++;else DestinationErrors++;}
        issues.WriteLine(status+"  "+json.Serialize(path)+"  "+json.Serialize(reason));
        issues.Flush();
        Record(e,path,null,status,null,reason);
    }
    void Walk(Entry e,string path,string output,int depth) {
        cancel.ThrowIfCancellationRequested();
        Progress=(copy?"Copying":"Reading")+"   ·   "+Good+" OK   ·   "+(Failed+Unsupported)+" issues   ·   "+path;
        if(e.Aliased) Renamed++;
        if(depth>512) {Problem(e,path,"source","Folder nesting limit exceeded");return;}
        if(e.Unsupported) {
            string reason=e.UnsupportedReason??"Unsupported file";
            if(copy && Archive && e.Codec!=0) {
                try {
                    SaveMetadata(e,null);
                    reason+=". Raw compression metadata saved. No expanded file.";
                } catch(Exception ex) {
                    if(!Expected(ex)) throw;
                    reason+=". Metadata unavailable: "+ex.Message;
                }
            }
            Problem(e,path,"unsupported",reason);return;
        }
        output=Shorten(e,output);
        if(!e.Directory) {
            Current=0;
            CheckFile(e,path,output);
            Current=0;Processed+=e.Size;ProcessedFiles++;return;
        }
        Entry[] children;
        try {children=volume.Listing(e);}
        catch(Exception ex) {if(!Expected(ex))throw;Problem(e,path,"source",ex.Message);return;}
        if((long)children.Length+e.InternalCount!=e.ChildCount)
            Problem(e,path,"source","Catalog entry count differs from the folder record. Listing may be incomplete.");
        if(copy) {
            try {
                var target=Path.Combine(Folder,output);
                if(!resuming && output!="Data" && Directory.Exists(target)) throw new IOException("Destination folder already exists");
                Directory.CreateDirectory(target);
                CheckDirectory(target);
            } catch(Exception ex) {if(!Expected(ex))throw;Problem(e,path,"destination",ex.Message);return;}
        }
        Folders++;

        foreach(var child in children) {
            cancel.ThrowIfCancellationRequested();
            string next=path.TrimEnd('\\')+"\\"+child.Name;
            if(!includeHidden && child.MacHidden) {
                Hidden++;Record(child,next,null,"hidden",null,"Excluded by visibility choice");continue;
            }
            Walk(child,next,Path.Combine(output,child.Name),depth+1);
        }
        if(copy) {
            try {
                string target=Path.Combine(Folder,output);
                CheckDirectory(target);Stamp(e,target);
                if(Archive) SaveMetadata(e,output);
            } catch(Exception ex) {if(!Expected(ex))throw;Problem(e,path,"metadata",ex.Message);return;}
        }
        Record(e,path,copy?output:null,"folder",null,null);
    }
    // Never append to an existing link, or follow a reparse point in a resumed job.
    [System.Runtime.InteropServices.DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        [System.Runtime.InteropServices.Out] uint[] info);
    static void CheckFilePath(string file) {
        CheckDirectory(Path.GetDirectoryName(file));
        if(File.Exists(file) && (File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("A linked destination cannot be reused.");
    }
    readonly byte[] compare=new byte[1024*1024];
    void CheckFile(Entry e,string path,string output) {
        string target=copy?Path.Combine(Folder,output):null;
        string temp=copy?Path.Combine(Pending,e.Id.ToString("X8")+".part"):null;
        for(int attempt=0;attempt<3;attempt++) {
            cancel.ThrowIfCancellationRequested();
            string stage="destination",hash=null;
            bool exists=false;
            string previous=null;
            long prefix=0;
            try {
                if(copy) {
                    CheckFilePath(target);
                    exists=resuming && File.Exists(target);
                    if(exists && Strategy==ResumeMode.Quick && TryQuick(e,path,output,target)) return;
                    if(!exists) {
                        CheckFilePath(temp);
                        if(ntfs && e.Inode!=null && !File.Exists(temp) && linkedFiles.TryGetValue(e.Inode.Id,out previous))
                            CheckFilePath(previous);
                    }
                }
                using(var writer=copy && !exists && previous==null?new FileStream(temp,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None):null)
                using(var sha=SHA256.Create()) {
                    if(writer!=null) {
                        var info=new uint[13];
                        if(!GetFileInformationByHandle(writer.SafeFileHandle,info) || info[10]!=1)
                            throw new InvalidDataException("Unsafe or inaccessible partial file.");
                        prefix=writer.Length;
                        if(prefix>e.Size) throw new InvalidDataException("Partial copy exceeds source size. Start a new job.");
                    }
                    for(long pos=0;pos<e.Size;) {
                        cancel.ThrowIfCancellationRequested();
                        stage="source";
                        int n=(int)Math.Min(buffer.Length,e.Size-pos);
                        volume.ReadInto(e,pos,buffer,n);
                        sha.TransformBlock(buffer,0,n,null,0);
                        stage="destination";
                        if(writer!=null) {
                            int kept=(int)Math.Min(n,Math.Max(0,prefix-pos));
                            for(int at=0;at<kept;) {
                                int got=writer.Read(compare,at,kept-at);
                                if(got==0) throw new EndOfStreamException();
                                at+=got;
                            }
                            for(int i=0;i<kept;i++) if(buffer[i]!=compare[i])
                                throw new InvalidDataException("Partial file differs from source. Kept untouched. Start a new job.");
                            if(kept<n) writer.Write(buffer,kept,n-kept);
#if CHECK_UI
                            if(AfterWrite!=null) AfterWrite(pos+n);
#endif
                        }
                        pos+=n;Current=copy?pos/2:pos;Transferred+=n;
                        if(e.Size>buffer.Length) Progress=(pos<=prefix?"Checking saved data":"Reading")+"   "+(pos/1048576)+" / "+(e.Size/1048576)+" MiB   "+path;
                    }
                    sha.TransformFinalBlock(buffer,0,0);
                    hash=BitConverter.ToString(sha.Hash).Replace("-","");
                    if(writer!=null) writer.Flush(true);
                }
                if(copy) {
                    stage="verification";
                    Progress="Verifying   ·   "+Good+" OK   ·   "+path;
#if CHECK_UI
                    if(!exists && previous==null && BeforeVerify!=null) BeforeVerify(temp);
#endif
                    using(var f=File.OpenRead(previous??(exists?target:temp)))
                    using(var sha=SHA256.Create()) {
                        if(f.Length!=e.Size) throw new InvalidDataException("Length mismatch. Existing data kept.");
                        int n;
                        while((n=f.Read(buffer,0,buffer.Length))>0) {
                            cancel.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer,0,n,null,0);
                            Current=e.Size/2+f.Position/2;
                        }
                        sha.TransformFinalBlock(buffer,0,0);
                        if(hash!=BitConverter.ToString(sha.Hash).Replace("-","")) throw new InvalidDataException("SHA-256 mismatch. Existing data kept.");
                        if(previous!=null) {
                            cancel.ThrowIfCancellationRequested();
                            CheckDirectory(Path.GetDirectoryName(target));
                            if(!CreateHardLink(target,previous,IntPtr.Zero))
                                throw new IOException("NTFS hard link creation failed ("+System.Runtime.InteropServices.Marshal.GetLastWin32Error()+").");
                            Linked++;
                        }
                    }
                    stage="destination";
                    if(previous!=null) ReusedBytes+=e.Size;
                    else if(exists) {Reused++;ReusedBytes+=e.Size;}
                    else {
                        cancel.ThrowIfCancellationRequested();
                        CheckDirectory(Path.GetDirectoryName(target));
                        Stamp(e,temp);
                        File.Move(temp,target);
                        if(prefix>0) {Continued++;ReusedBytes+=prefix;}
                    }
                    if(ntfs && e.Inode!=null) linkedFiles[e.Inode.Id]=target;
                    if(Archive) {stage="metadata";SaveMetadata(e,output);}
                }
            } catch(Exception ex) {
                if(!Expected(ex)) throw;
                if(stage=="destination" && (ex.HResult&65535)==112) throw new IOException("Destination full. Resume after freeing space.",ex);
                if(stage!="metadata" && attempt<2 && ex is IOException && !(ex is PathTooLongException) && !(ex is FileNotFoundException)) {
                    Retries++;cancel.WaitHandle.WaitOne(200*(attempt+1));continue;
                }
                Problem(e,path,stage,ex.Message);return;
            }
            Good++;Bytes+=e.Size;
            Record(e,path,copy?output:null,!copy?"readable":previous!=null?"linked":exists?"reverified":prefix>0?"continued":"verified",hash,null,copy?StampOf(target):null);
            return;
        }
    }
}
