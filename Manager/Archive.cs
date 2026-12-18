using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

sealed partial class Recovery {
    public bool Archive,PreserveLinks;
    public int Linked,Archived;
    bool ntfs;
    readonly Dictionary<uint,string> linkedFiles=new Dictionary<uint,string>();
    string MetadataRoot {get{return Path.Combine(Folder,"Metadata");}}
    string metadataDigest;
    uint metadataId;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool CreateHardLink(string name,string existing,IntPtr reserved);

    static readonly DateTime Epoch=new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc);
    static void Stamp(Entry e,string target) {
        if(e.Created!=0) {
            var date=Epoch.AddSeconds(e.Created);
            if(e.Directory) Directory.SetCreationTimeUtc(target,date);
            else File.SetCreationTimeUtc(target,date);
        }
        if(e.Modified!=0) {
            var date=Epoch.AddSeconds(e.Modified);
            if(e.Directory) Directory.SetLastWriteTimeUtc(target,date);
            else File.SetLastWriteTimeUtc(target,date);
        }
    }

    // Stream each value into a new staging file. Attribute names never become
    // path components. On resume compare existing sidecars without replacing them.
    string SaveStream(string name,Entry stream) {
        if(stream.Unsupported) throw new InvalidDataException("Unresolved metadata extents: "+stream.Name);
        string final=Path.Combine(MetadataRoot,name);
        CheckFilePath(final);
        bool exists=resuming && File.Exists(final);
        CheckDirectory(Pending);
        string partial=Path.Combine(Pending,Guid.NewGuid().ToString("N")+".tmp");
        string digest;
        bool created=false;
        try {
            using(var sha=SHA256.Create())
            using(var output=exists?null:new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                created=output!=null;
                for(long pos=0;pos<stream.Size;) {
                    cancel.ThrowIfCancellationRequested();
                    int n=(int)Math.Min(buffer.Length,stream.Size-pos);
                    volume.ReadInto(stream,pos,buffer,n);
                    sha.TransformBlock(buffer,0,n,null,0);
                    if(output!=null) output.Write(buffer,0,n);
                    pos+=n;
                }
                sha.TransformFinalBlock(buffer,0,0);
                digest=BitConverter.ToString(sha.Hash).Replace("-","");
                if(output!=null) output.Flush(true);
            }
            using(var check=File.OpenRead(exists?final:partial))
            using(var sha=SHA256.Create()) {
                int n;
                while((n=check.Read(buffer,0,buffer.Length))>0) {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer,0,n,null,0);
                }
                sha.TransformFinalBlock(buffer,0,0);
                if(check.Length!=stream.Size || BitConverter.ToString(sha.Hash).Replace("-","")!=digest)
                    throw new InvalidDataException("Metadata verification failed: "+name);
            }
            if(!exists) {CheckDirectory(MetadataRoot);File.Move(partial,final);created=false;}
            return digest;
        } finally {
            if(created) {CheckDirectory(Pending);File.Delete(partial);}
        }
    }
    void SaveMetadata(Entry e,string output) {
        Entry f=e.Content;
        string stem=e.Id.ToString("X8");
        var streams=new List<object>();
        foreach(var pair in volume.Streams(f).OrderBy(x=>x.Key,StringComparer.Ordinal)) {
            string file=stem+"-"+streams.Count.ToString("X4")+".bin";
            string hash=SaveStream(file,pair.Value);
            streams.Add(new {name=pair.Key,file,bytes=pair.Value.Size,sha256=hash});
        }
        // Raw HFS+ timestamps are unsigned seconds since 1904 UTC. Preserve zero
        // (unknown) and permissions verbatim without applying them to Windows.
        var record=new {version=1,volume=Identity,id=e.Id,parent=e.Parent,name=e.CatalogName,output,
            directory=e.Directory,contentId=f.Id,linkReference=e.LinkRef,compression=f.Codec,
            created=f.Created,modified=f.Modified,changed=f.Changed,accessed=f.Accessed,backup=f.Backup,
            uid=f.Owner,gid=f.Group,mode=f.Mode,bsdFlags=f.Flags,special=f.Special,streams};
        var bytes=Encoding.UTF8.GetBytes(json.Serialize(record));
        metadataDigest=SaveStream(stem+".json",new Entry {Inline=bytes,Size=bytes.Length});
        metadataId=e.Id;Archived++;
    }
}
