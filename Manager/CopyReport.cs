using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Text.RegularExpressions;

sealed partial class Recovery {
    sealed class Row {
        public string source {get;set;}
        public string output {get;set;}
        public string status {get;set;}
        public string sha256 {get;set;}
        public string metadata {get;set;}
        public string reason {get;set;}
        public string stamp {get;set;}
        public string originalName {get;set;}
        public uint id {get;set;}
        public uint contentId {get;set;}
        public uint parent {get;set;}
        public uint created {get;set;}
        public uint modified {get;set;}
        public uint changed {get;set;}
        public long bytes {get;set;}
        public bool directory {get;set;}
        public bool Success {get{return status=="verified" || status=="reverified" || status=="continued" || status=="linked" || status=="quick";}}
        public bool Failure {get{return status=="source" || status=="destination" || status=="verification" || status=="metadata";}}
    }
    sealed class Seal {
        public string digest,job;
        public int records;
        public bool paused;
    }
    static string Hex(byte[] b) {return BitConverter.ToString(b).Replace("-","");}
    static string Digest(byte[] b) {using(var sha=SHA256.Create()) return Hex(sha.ComputeHash(b));}
    static string HashFile(string path,byte[] buf,CancellationToken token) {
        CheckFilePath(path);
        using(var file=File.OpenRead(path))
        using(var sha=SHA256.Create()) {
            int n;
            while((n=file.Read(buf,0,buf.Length))>0) {
                token.ThrowIfCancellationRequested();
                sha.TransformBlock(buf,0,n,null,0);
            }
            sha.TransformFinalBlock(buf,0,0);return Hex(sha.Hash);
        }
    }
    static string Small(string path,int limit=65536) {
        CheckFilePath(path);
        using(var f=File.OpenRead(path))
        using(var r=new StreamReader(f,new UTF8Encoding(false,true))) {
            if(f.Length>limit) throw new InvalidDataException("Oversized record: "+Path.GetFileName(path));
            return r.ReadToEnd();
        }
    }
    static void Valid(bool ok,string why) {if(!ok) throw new InvalidDataException(why);}
    static bool HashOK(string s) {return s!=null && s.Length==64 && s.All(c=>Uri.IsHexDigit(c));}
    static string Latest(string root) {
        // Numbered resume reports take precedence over legacy random suffixes.
        var dirs=new DirectoryInfo(root).GetDirectories("Resume-*");
        var newest=dirs.OrderByDescending(x=>Sequence(x.Name)).ThenByDescending(x=>x.LastWriteTimeUtc).FirstOrDefault();
        if(newest==null) return root;
        CheckDirectory(newest.FullName);
        return newest.FullName;
    }
    static int Sequence(string name) {
        return Regex.IsMatch(name,@"^Resume-[0-9]{8}-[a-f0-9]{8}$")?Int32.Parse(name.Substring(7,8)):0;
    }
    int written;
    string jobDigest;
    void WriteRow(string line) {manifest.WriteLine(line);written++;}
    void SealReport() {
        var seal=new Seal {records=written,paused=Cancelled,job=jobDigest,
            digest=HashFile(Report("manifest.jsonl"),buffer,CancellationToken.None)};
        using(var output=NewLog(Report("checks.json"))) output.WriteLine(json.Serialize(seal));
    }

    // Stream the manifest. Legacy reports only have counters, not a manifest digest.
    sealed class History {
        readonly JavaScriptSerializer parser=new JavaScriptSerializer();
        readonly string file;
        readonly CancellationToken token;
        readonly int records=-1,expectedFiles=-1,expectedIssues=-1;
        public readonly bool Paused,Legacy;
        public History(string dir,string digest,int version,CancellationToken ct) {
            token=ct;file=Path.Combine(dir,"manifest.jsonl");
            var summary=Small(Path.Combine(dir,"summary.txt"));
            var sealPath=Path.Combine(dir,"checks.json");
            if(File.Exists(sealPath)) {
                var seal=parser.Deserialize<Seal>(Small(sealPath));
                Valid(seal!=null && seal.records>=0 && seal.job==digest && HashOK(seal.digest) &&
                    HashFile(file,new byte[1048576],ct)==seal.digest,"Job or manifest checksum mismatch.");
                records=seal.records;Paused=seal.paused;
            } else {
                Valid(version<3 && Sequence(Path.GetFileName(dir))==0,"Missing checks.json. The copy may have been interrupted.");
                Legacy=true;
                var m=Regex.Match(summary,@"^(Finished(?: with issues)?\.|Paused\..*?) (\d+) verified, (\d+) failed, (\d+) unsupported, (\d+) hidden skipped\.");
                Valid(m.Success,"Unrecognized or unfinished legacy report.");
                Paused=summary.StartsWith("Paused.");
                expectedFiles=int.Parse(m.Groups[2].Value);
                expectedIssues=int.Parse(m.Groups[3].Value)+int.Parse(m.Groups[4].Value)+int.Parse(m.Groups[5].Value);
            }
        }
        public void Read(Action<Row,string> visit) {
            CheckFilePath(file);
            int count=0,files=0,issues=0;
            using(var input=new StreamReader(file,new UTF8Encoding(false,true))) {
                string line;
                while((line=input.ReadLine())!=null) {
                    token.ThrowIfCancellationRequested();
                    Valid(line.Length>0 && line.Length<2097152,"Invalid manifest line.");
                    var row=parser.Deserialize<Row>(line);
                    Valid(row!=null && !String.IsNullOrEmpty(row.source) && row.source[0]=='\\' &&
                        row.bytes>=0 && (row.Success || row.Failure || row.status=="folder" || row.status=="hidden" || row.status=="unsupported"),
                        "Invalid manifest entry.");
                    if(row.Success) {
                        Valid(!row.directory && row.id>0 && HashOK(row.sha256),"Invalid file record.");
                        files++;
                    } else if(row.status!="folder") issues++;
                    count++;visit(row,line);
                }
            }
            Valid((Paused || count>0) && (Legacy?files==expectedFiles && issues==expectedIssues:count==records),
                "Incomplete manifest. Check the original results folder.");
        }
    }
}
