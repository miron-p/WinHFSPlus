using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

enum ResumeMode { Full, Quick, FailedOnly }

sealed partial class Recovery {
    public ResumeMode Strategy;
    public int QuickSkipped,Carried;
    History prior;
    // Retain two fixed-size digests per file instead of all source and output
    // path strings. Very large jobs can have millions of long names.
    struct Match {
        public byte[] identity,hash;
    }
    readonly Dictionary<uint,Match> quick=new Dictionary<uint,Match>();
    System.Security.Cryptography.SHA256 identityHasher;
    byte[] Signature(string source,string output,string name,string stamp,uint parent,uint content,long size,uint created,uint modified,uint changed) {
        using(var bytes=new MemoryStream())
        using(var writer=new BinaryWriter(bytes,Encoding.UTF8)) {
            writer.Write(source);writer.Write(output);writer.Write(name);writer.Write(stamp);
            writer.Write(parent);writer.Write(content);writer.Write(size);
            writer.Write(created);writer.Write(modified);writer.Write(changed);
            return identityHasher.ComputeHash(bytes.GetBuffer(),0,(int)bytes.Length);
        }
    }

    // Source identity and destination identity are independent. If the destination
    // cannot supply a stable file ID, fall back to a full byte comparison.
    static string StampOf(string path) {
        try {
            CheckFilePath(path);
            using(var file=File.OpenRead(path)) {
                var info=new uint[13];
                if(!GetFileInformationByHandle(file.SafeFileHandle,info) || (info[11]|info[12])==0) return null;
                // Volume serial, file index, size, creation time and last write time.
                return String.Concat(new[]{7,11,12,8,9,1,2,5,6}.Select(i=>info[i].ToString("X8")));
            }
        } catch(Exception ex) {if(!Expected(ex)) throw;return null;}
    }
    void PrepareHistory(State job,string previous) {
        if(Strategy==ResumeMode.Full) return;
        Progress="Reading previous report...";
        prior=new History(previous,jobDigest,job.Version,cancel);
        if(Strategy==ResumeMode.FailedOnly)
            Valid(!prior.Paused,"This job was paused. Use Quick or Full resume to include unfinished files.");
        prior.Read(delegate(Row row,string line) {
            if(Strategy==ResumeMode.Quick && row.Success && !String.IsNullOrEmpty(row.stamp)) {
                Valid(!quick.ContainsKey(row.id),"Duplicate file ID in report.");
                var hash=new byte[32];
                for(int i=0;i<32;i++) hash[i]=Convert.ToByte(row.sha256.Substring(2*i,2),16);
                quick.Add(row.id,new Match {hash=hash,identity=Signature(row.source,row.output,row.originalName,row.stamp,
                    row.parent,row.contentId,row.bytes,row.created,row.modified,row.changed)});
            }
            if(Strategy==ResumeMode.FailedOnly && row.Failure && !row.directory && row.id!=0) {
                TotalFiles++;TotalBytes=checked(TotalBytes+row.bytes);
            }
        });
        if(Strategy==ResumeMode.FailedOnly) {
            Valid(TotalFiles>0,"No failed files in the latest report. Use Full resume for skipped or failed folders.");
            Counted=true;
        }
    }
    bool TryQuick(Entry e,string path,string output,string target) {
        Match row;
        if(!quick.TryGetValue(e.Id,out row)) return false;
        quick.Remove(e.Id);
        string stamp=StampOf(target);
        if(stamp==null || !row.identity.SequenceEqual(Signature(path,output,e.CatalogName,stamp,e.Parent,
            e.Content.Id,e.Size,e.Created,e.Modified,e.Content.Changed))) return false;
        if(Archive) {
            try {SaveMetadata(e,output);}
            catch(Exception ex) {if(!Expected(ex)) throw;Problem(e,path,"metadata",ex.Message);return true;}
        }
        if(ntfs && e.Inode!=null) linkedFiles[e.Inode.Id]=target;
        QuickSkipped++;ReusedBytes+=e.Size;
        Record(e,path,output,"quick",Hex(row.hash),null,stamp);
        return true;
    }
    string Shorten(Entry e,string output) {
        return copy && Folder.Length+1+output.Length>240?Path.Combine("LongNames","item-"+e.Id.ToString("X8")):output;
    }
    // Resolve only the failed source and its ancestors. Never treat a path in a
    // previous report as a destination for writes, even for long-name aliases.
    void RetryOne(Row row,string selection) {
        Entry e;
        string output;
        try {
            string prefix=selection.TrimEnd('\\')+"\\";
            Valid(row.source==selection || row.source.StartsWith(prefix,StringComparison.Ordinal),"Failure outside the selection.");
            e=volume.Find(selection);
            Valid(e!=null,"Missing original selection.");
            output=Shorten(e,e==volume.Root?"Data":Path.Combine("Data",e.Name));
            if(row.source!=selection) {
                string current=selection;
                foreach(string part in row.source.Substring(prefix.Length).Split('\\')) {
                    cancel.ThrowIfCancellationRequested();
                    Valid(part.Length!=0 && part!="." && part!="..","Invalid source component.");
                    current=current.TrimEnd('\\')+"\\"+part;
                    e=volume.Find(current);
                    Valid(e!=null && e.Name==part && (includeHidden || !e.MacHidden),"Missing or changed source path.");
                    output=Shorten(e,Path.Combine(output,e.Name));
                }
            }
            Valid(!e.Directory && e.Id==row.id && e.Parent==row.parent && e.CatalogName==row.originalName &&
                (row.contentId==0 || e.Content.Id==row.contentId),"Source identity changed.");
        } catch(Exception ex) {
            if(!Expected(ex)) throw;
            Failed++;Unreadable++;
            issues.WriteLine("source  "+json.Serialize(row.source)+"  "+json.Serialize(ex.Message));
            row.reason=ex.Message;row.status="source";WriteRow(json.Serialize(row));return;
        }
        Walk(e,row.source,output,0);
    }
    void RetryFiles(string selection) {
        prior.Read(delegate(Row row,string line) {
            if(row.Failure && !row.directory && row.id!=0) {
                RetryOne(row,selection);
                return;
            }
            // Keep the entire inventory available to offline verification.
            WriteRow(line);
            if(row.Success) {
                Carried++;
                if(ntfs && row.contentId!=0 && row.contentId!=row.id) {
                    // A previously copied link can serve a failed sibling only
                    // after the full source and destination hash check in CheckFile.
                    try {
                        var target=SafeOutput(Folder,row.output);
                        if(File.Exists(target)) linkedFiles[row.contentId]=target;
                    } catch(Exception ex) {if(!Expected(ex)) throw;}
                }
            }
            else if(row.status=="hidden") Hidden++;
            else if(row.status=="folder") Folders++;
            else {
                if(row.status=="unsupported") Unsupported++;else Failed++;
                issues.WriteLine("carried  "+json.Serialize(row.source)+"  "+json.Serialize(row.reason));
            }
        });
    }
}
