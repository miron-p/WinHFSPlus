using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Collections.Generic;

// Data fork only. No path supplied by the source is used to open the source disk.
sealed class Recovery {
    readonly Volume volume;
    readonly bool copy,includeHidden;
    readonly CancellationToken cancel;
    readonly JavaScriptSerializer json=new JavaScriptSerializer();
    readonly byte[] buffer=new byte[1024*1024];
    StreamWriter manifest,issues,names;
    public string Folder,Summary;
    public volatile string Progress="Preparing...";
    public int Good,Failed,Unsupported,Hidden,Folders,Retries,Renamed,Unreadable,DestinationErrors;
    public long Bytes;
    public bool Cancelled;
#if CHECK_UI
    public Action<string> BeforeVerify;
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
        using(manifest=NewLog(Path.Combine(Folder,"manifest.jsonl")))
        using(names=NewLog(Path.Combine(Folder,"names.txt")))
        using(issues=NewLog(Path.Combine(Folder,"issues.txt"))) {
            try {
                cancel.ThrowIfCancellationRequested();
                if(copy) {
                    Directory.CreateDirectory(Path.Combine(Folder,"Data"));
                    Directory.CreateDirectory(Path.Combine(Folder,"LongNames"));
                }
                Entry start=null;
                try {start=volume.Find(relative);}
                catch(Exception e) {if(!Expected(e))throw;Problem(null,relative,"source",e.Message);}
                if(start==null) {
                    if(Failed==0) Problem(null,relative,"source","Selection not found. Use the displayed Windows name.");
                } else {
                    Walk(start,relative, start==volume.Root?"Data":Path.Combine("Data",start.Name),0);
                }
            } catch(OperationCanceledException) {Cancelled=true;}
            manifest.Flush();issues.Flush();names.Flush();
            Summary=(Cancelled?"Cancelled. Incomplete. ":Failed+Unsupported>0?"Finished with issues. ":"Finished. ")+
                Good+(copy?" verified":" readable")+", "+Failed+" failed, "+Unsupported+" unsupported, "+Hidden+" hidden skipped.";
            using(var log=NewLog(Path.Combine(Folder,"summary.txt"))) {
                log.WriteLine(Summary);
                log.WriteLine("Volume "+json.Serialize(volume.Root.CatalogName)+"   Selection "+json.Serialize(relative));
                log.WriteLine("Bytes checked "+Bytes+"   Folders listed "+Folders+"   Retries "+Retries);
                log.WriteLine("Source errors "+Unreadable+"   Destination or verification errors "+DestinationErrors+"   Mapped names "+Renamed);
                log.WriteLine("Data forks only. Resource forks, attributes and permissions are outside this check.");
                log.WriteLine("Each skipped or failed folder counts once. Its descendants are not counted. Journal and HFS+ private records are excluded.");
                log.WriteLine("names.txt maps translated names and shortened output paths to the original Mac names.");
                log.WriteLine("manifest.jsonl records original names, Windows paths, output paths and SHA-256 results. See issues.txt for problems.");
            }
        }
    }
    static bool Expected(Exception e) {
        return e is IOException || e is UnauthorizedAccessException || e is NotSupportedException ||
            e is ArgumentException || e is InvalidDataException || e is System.Security.SecurityException;
    }
    void Record(Entry e,string path,string output,string status,string hash,string reason) {
        if(e!=null && (e.Aliased || (output!=null && output.StartsWith("LongNames\\",StringComparison.Ordinal))))
            names.WriteLine("Windows "+json.Serialize(path)+"   Mac name "+json.Serialize(e.CatalogName)+"   Output "+json.Serialize(output));
        manifest.WriteLine(json.Serialize(new {
            status,source=path,originalName=e==null?null:e.CatalogName,
            id=e==null?0:e.Id,parent=e==null?0:e.Parent,directory=e!=null && e.Directory,
            bytes=e==null?0:e.Size,output,sha256=hash,reason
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
        if(e.Unsupported) {Problem(e,path,"unsupported",e.UnsupportedReason??"Unsupported file");return;}
        if(copy && Folder.Length+1+output.Length>240)
            output=Path.Combine("LongNames","item-"+e.Id.ToString("X8"));
        if(!e.Directory) {CheckFile(e,path,output);return;}
        Entry[] children;
        try {children=volume.Listing(e);}
        catch(Exception ex) {if(!Expected(ex))throw;Problem(e,path,"source",ex.Message);return;}
        if((long)children.Length+e.InternalCount!=e.ChildCount)
            Problem(e,path,"source","Catalog entry count differs from the folder record. Listing may be incomplete.");
        if(copy) {
            try {
                var target=Path.Combine(Folder,output);
                if(output!="Data" && Directory.Exists(target)) throw new IOException("Destination folder already exists");
                Directory.CreateDirectory(target);
                CheckDirectory(target);
            } catch(Exception ex) {if(!Expected(ex))throw;Problem(e,path,"destination",ex.Message);return;}
        }
        Folders++;
        Record(e,path,copy?output:null,"folder",null,null);
        foreach(var child in children) {
            cancel.ThrowIfCancellationRequested();
            string next=path.TrimEnd('\\')+"\\"+child.Name;
            if(!includeHidden && child.MacHidden) {
                Hidden++;Record(child,next,null,"hidden",null,"Excluded by visibility choice");continue;
            }
            Walk(child,next,Path.Combine(output,child.Name),depth+1);
        }
    }
    void CheckFile(Entry e,string path,string output) {
        string hash=null;
        for(int attempt=0;attempt<3;attempt++) {
            cancel.ThrowIfCancellationRequested();
            string stage="destination";
            string temp=copy?Path.Combine(Folder,"partial-"+Guid.NewGuid().ToString("N")):null;
            bool created=false;
            try {
                using(var writer=copy?new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None):null)
                using(var sha=SHA256.Create()) {
                    created=copy;
                    for(long pos=0;pos<e.Size;) {
                        cancel.ThrowIfCancellationRequested();
                        stage="source";
                        var chunk=volume.Read(e,pos,(int)Math.Min(buffer.Length,e.Size-pos));
                        sha.TransformBlock(chunk,0,chunk.Length,null,0);
                        stage="destination";
                        if(copy) writer.Write(chunk,0,chunk.Length);
                        pos+=chunk.Length;
                        if(e.Size>buffer.Length) Progress="Reading "+path+"   "+(pos/1048576)+" / "+(e.Size/1048576)+" MiB";
                    }
                    sha.TransformFinalBlock(buffer,0,0);
                    hash=BitConverter.ToString(sha.Hash).Replace("-","");
                    if(copy) writer.Flush(true);
                }
                if(copy) {
                    stage="verification";
                    Progress="Verifying   ·   "+Good+" OK   ·   "+path;
#if CHECK_UI
                    if(BeforeVerify!=null) BeforeVerify(temp);
#endif
                    using(var f=File.OpenRead(temp))
                    using(var sha=SHA256.Create()) {
                        if(f.Length!=e.Size) throw new IOException("Length mismatch");
                        int n;
                        while((n=f.Read(buffer,0,buffer.Length))>0) {
                            cancel.ThrowIfCancellationRequested();
                            sha.TransformBlock(buffer,0,n,null,0);
                        }
                        sha.TransformFinalBlock(buffer,0,0);
                        if(hash!=BitConverter.ToString(sha.Hash).Replace("-","")) throw new IOException("SHA-256 mismatch");
                    }
                    cancel.ThrowIfCancellationRequested();
                    stage="destination";
                    var target=Path.Combine(Folder,output);
                    CheckDirectory(Path.GetDirectoryName(target));
                    File.Move(temp,target);
                    created=false;
                }
            } catch(Exception ex) {
                if(!Expected(ex)) throw;
                if(stage=="destination" && (ex.HResult&65535)==112) throw new IOException("Destination full. The job stopped before all files were checked.",ex);
                if(attempt<2 && ex is IOException && !(ex is PathTooLongException) && !(ex is FileNotFoundException) &&
                    (ex.HResult&65535)!=112) {
                    Retries++;cancel.WaitHandle.WaitOne(200*(attempt+1));continue;
                }
                Problem(e,path,stage,ex.Message);return;
            } finally {
                if(created) File.Delete(temp);
            }
            Good++;Bytes+=e.Size;
            Record(e,path,copy?output:null,copy?"verified":"readable",hash,null);
            return;
        }
    }
}
