using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

sealed partial class Recovery {
    // All paths from the manifest are untrusted. Only data in the selected tree
    // may be read. Metadata filenames are generated, never taken from stream keys.
    static string SafeOutput(string root,string relative) {
        Valid(!String.IsNullOrEmpty(relative),"Missing output path.");
        var parts=relative.Split('\\');
        Valid(parts[0]=="Data" || parts[0]=="LongNames","Unexpected output directory.");
        foreach(string part in parts) {
            Valid(part.Length>0 && !part.EndsWith(".") && !part.EndsWith(" ") &&
                part.IndexOfAny(Path.GetInvalidFileNameChars())<0 &&
                (part.StartsWith("~h~",StringComparison.Ordinal) || MacNames.Windows(part,0)==part),"Unsafe output path.");
        }
        var result=Path.GetFullPath(Path.Combine(root,relative));
        Valid(result.StartsWith(root.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase),"Path escapes copy folder.");
        CheckFilePath(result);
        return result;
    }
    sealed class Sidecar {
        public uint id {get;set;}
        public string volume {get;set;}
        public string output {get;set;}
        public Value[] streams {get;set;}
    }
    sealed class Value {
        public string file {get;set;}
        public string sha256 {get;set;}
        public long bytes {get;set;}
    }
    internal sealed class Offline {
        readonly CancellationToken token;
        readonly byte[] buf=new byte[1048576];
        readonly JavaScriptSerializer parser=new JavaScriptSerializer();
        readonly StringBuilder details=new StringBuilder();
        public volatile string Progress="Checking report...";
        public int Matched,Missing,Changed,Errors,Metadata,MetadataErrors,Excluded,Skipped;
        public long Bytes;
        public bool Partial,Legacy;
        public bool Clean {get{return !Partial && Missing+Changed+Errors+MetadataErrors+Excluded==0;}}
        public string Summary {get{return (Partial?"Incomplete job. ":Clean?"Recorded contents match. ":"Review required. ")+
            Matched+" matched, "+Missing+" missing, "+Changed+" changed, "+Errors+" errors.\r\n"+
            Metadata+" metadata records match, "+MetadataErrors+" metadata errors. "+Excluded+" source issues, "+Skipped+" hidden skipped.";}}
        public string Details {get{return details.ToString();}}
        public Offline(CancellationToken ct) {token=ct;}
        void Note(string line) {
            if(details.Length<120000) {
                details.AppendLine(line);
                if(details.Length>=120000) details.AppendLine("Further details omitted. Totals include all entries.");
            }
        }
        void CheckMetadata(string root,State job,Row r) {
            string dir=Path.Combine(root,"Metadata"),stem=r.id.ToString("X8");
            string file=Path.Combine(dir,stem+".json");
            Valid(HashOK(r.metadata) && HashFile(file,buf,token)==r.metadata,"Missing or changed metadata record.");
            var meta=parser.Deserialize<Sidecar>(Small(file,2097152));
            Valid(meta!=null && meta.id==r.id && meta.volume==job.Volume && meta.output==r.output && meta.streams!=null,"Invalid metadata mapping.");
            for(int i=0;i<meta.streams.Length;i++) {
                Value stream=meta.streams[i];
                string name=stem+"-"+i.ToString("X4")+".bin";
                Valid(stream!=null && stream.file==name && HashOK(stream.sha256),"Invalid stream record.");
                string bin=Path.Combine(dir,name);
                Valid(HashFile(bin,buf,token)==stream.sha256 && new FileInfo(bin).Length==stream.bytes,"Changed stream "+name);
            }
            Metadata++;
        }
        public void Run(string root) {
            token.ThrowIfCancellationRequested();
            Valid(!String.IsNullOrWhiteSpace(root) && root.Length>=4 && root[1]==':' && root[2]=='\\' && root.IndexOf(':',2)<0,
                "Choose a local results folder containing job.json.");
            root=Path.GetFullPath(root).TrimEnd('\\');
            CheckDirectory(root);
            string state=Path.Combine(root,"job.json");
            CheckFilePath(state);
            // An active copy holds job.json exclusively. Keep it locked against a resume.
            using(var f=File.OpenRead(state)) {
                string text=Small(state);
                var job=parser.Deserialize<State>(text);
                Valid(job!=null && job.Version>=1 && job.Version<=3 && !String.IsNullOrEmpty(job.Volume),"Select a supported copy job.");
                string dir=Latest(root);
                var history=new History(dir,Digest(Encoding.UTF8.GetBytes(text)),job.Version,token);
                Legacy=history.Legacy;Partial=history.Paused;
                Note("Report: "+dir);
                if(Legacy) Note("Legacy report without a manifest checksum. Only recorded items can be checked.");
                if(Partial) Note("Paused job. Remaining files have not been checked.");
                var seen=new HashSet<uint>();
                history.Read(delegate(Row r,string line) {
                    Progress=(Matched+Changed+Missing+Errors)+" checked   ·   "+r.source;
                    if(r.status=="hidden") {Skipped++;if(Skipped<=20) Note("Hidden skip   "+r.source);return;}
                    if(r.Success || r.status=="folder") {
                        Valid(seen.Add(r.id),"Duplicate manifest ID.");
                        try {
                            var file=SafeOutput(root,r.output);
                            if(r.status=="folder") CheckDirectory(file);
                            else if(!File.Exists(file)) {Missing++;Note("Missing   "+r.output);}
                            else if(new FileInfo(file).Length!=r.bytes || HashFile(file,buf,token)!=r.sha256) {
                                Changed++;Note("Changed   "+r.output);
                            } else {Matched++;Bytes+=r.bytes;}
                        } catch(Exception ex) {
                            if(!Expected(ex)) throw;
                            Errors++;Note("Cannot check "+r.source+"   "+ex.Message);
                        }
                    } else {Excluded++;Note("Source report   "+r.status+"   "+r.source+"   "+r.reason);}
                    if(r.metadata!=null || (job.Archive && (r.Success || r.status=="folder"))) {
                        try {CheckMetadata(root,job,r);}
                        catch(Exception ex) {
                            if(!Expected(ex) && !(ex is InvalidOperationException)) throw;
                            MetadataErrors++;Note("Metadata   "+r.source+"   "+ex.Message);
                        }
                    }
                });
                token.ThrowIfCancellationRequested();
                Note("Checks recorded data and metadata bytes only. No source comparison or search for extra files.");
            }
        }
    }
}
