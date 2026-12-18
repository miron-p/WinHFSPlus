using System;
using System.IO;
using System.Collections.Generic;
using System.Security.AccessControl;
using System.Runtime.InteropServices;
using Fsp;
using Info=Fsp.Interop.FileInfo;
using VI=Fsp.Interop.VolumeInfo;
[assembly:System.Reflection.AssemblyFileVersion("2.1.0.0")]

partial class WinHfs : FileSystemBase {
    protected Volume v;
    internal Volume ReadOnlyView {
        get {
            if(GetType()!=typeof(WinHfs)) throw new InvalidOperationException("Use a read-only mount.");
            return v;
        }
    }
    public volatile bool HideMacFiles=false;
    readonly byte[] security;
    public WinHfs(Volume volume) {
        v=volume;
        var sd=new RawSecurityDescriptor("O:SYG:SYD:P(A;;FRFX;;;SY)(A;;FRFX;;;"+
            System.Security.Principal.WindowsIdentity.GetCurrent().User.Value+")");
        security=new byte[sd.BinaryLength]; sd.GetBinaryForm(security,0);
    }
    static readonly ulong Epoch=(ulong)new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc).ToFileTimeUtc();
    static ulong Time(uint t) {
        return Epoch+(ulong)t*TimeSpan.TicksPerSecond;
    }
    protected virtual Info Stat(Entry e) {
        if(e==null) return new Info();
        return new Info { FileAttributes=e.Directory?17u:1u,
            IndexNumber=e.Id, FileSize=(ulong)e.Size,
            AllocationSize=(ulong)(((e.Size+v.Block-1)/v.Block)*v.Block),
            CreationTime=Time(e.Created), LastWriteTime=Time(e.Modified),
            ChangeTime=Time(e.Modified), LastAccessTime=Time(e.Modified) };
    }
    public override int Init(object host) {
        var h=(FileSystemHost)host;
        h.SectorSize=512; h.SectorsPerAllocationUnit=(ushort)(v.Block/512);
        h.VolumeCreationTime=Time(v.Root.Created); h.VolumeSerialNumber=v.Root.Created;
        h.NamedStreams=GetType()==typeof(WinHfs);
        h.CasePreservedNames=true; h.UnicodeOnDisk=true; h.FileSystemName="WinHFS+";
        h.FileInfoTimeout=1000; return 0;
    }
    public override int GetVolumeInfo(out VI info) {
        info=new VI { TotalSize=(ulong)v.Capacity, FreeSize=(ulong)v.Free };
        info.SetVolumeLabel(v.Root.Name); return 0;
    }
    public override int GetSecurityByName(string path,out uint attrs,ref byte[] sd) {
        var e=Lookup(path); attrs=Stat(e).FileAttributes;
        if(e==null) return STATUS_OBJECT_NAME_NOT_FOUND;
        if(sd!=null) sd=security; return 0;
    }
    public override int GetSecurity(object node,object desc,ref byte[] sd) {
        if(sd!=null) sd=security; return 0;
    }
    public override int Open(string path,uint options,uint access,out object node,
        out object desc,out Info info,out string normalized) {
        Entry e=Lookup(path);
        node=e; desc=null; normalized=null; info=Stat(e);
        if(e==null) return STATUS_OBJECT_NAME_NOT_FOUND;
        if((access&0x000D0116)!=0) return STATUS_MEDIA_WRITE_PROTECTED;
        if(e.Unsupported) return STATUS_NOT_SUPPORTED;
        return 0;
    }
    public override int GetFileInfo(object node,object desc,out Info info) {
        info=Stat((Entry)node); return 0;
    }
    public override int Read(object node,object desc,IntPtr buf,ulong offset,uint length,out uint done) {
        var e=(Entry)node; done=0;
        if(e.Directory) return STATUS_FILE_IS_A_DIRECTORY;
        if(offset>=(ulong)e.Size) return STATUS_END_OF_FILE;
        int n=(int)Math.Min(1048576UL,Math.Min(length,(ulong)e.Size-offset));
        try { Marshal.Copy(v.Read(e,(long)offset,n),0,buf,n); done=(uint)n; return 0; }
        catch(InvalidDataException) { return STATUS_IO_DEVICE_ERROR; } catch(IOException) { return STATUS_IO_DEVICE_ERROR; }
    }
    // WinFsp resets context at each buffer boundary. Seek strictly beyond its
    // marker in the same order used by Entry.Children, even for an absent name.
    sealed class DirectoryCursor {
        public readonly Entry[] Entries;
        public int Next;
        public DirectoryCursor(Entry[] entries,string marker) {
            Entries=entries;
            if(marker==null) return;
            int end=entries.Length;
            while(Next<end) {
                int mid=Next+(end-Next)/2;
                if(StringComparer.OrdinalIgnoreCase.Compare(entries[mid].Name,marker)<=0) Next=mid+1;
                else end=mid;
            }
        }
    }
    public override bool ReadDirectoryEntry(object node,object desc,string pattern,string marker,
        ref object context,out string name,out Info info) {
        var e=(Entry)node;
        var it=(DirectoryCursor)context;
        if(it==null) context=it=new DirectoryCursor(v.Listing(e),marker);
        while(it.Next<it.Entries.Length) {
            var item=it.Entries[it.Next++];
            if(HideMacFiles && item.MacHidden) continue;
            name=item.Name; info=Stat(item); return true;
        }
        name=null; info=new Info(); return false;
    }
    static int Main(string[] a) {
        Console.Error.WriteLine("WinHFS+ 0.14 preview | WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos\nhttps://github.com/winfsp/winfsp");
        try {
            if(a.Length>0 && (a[0]=="metadata" || a[0]=="getattr" || a[0]=="mac-copy")) return Volume.MetadataCommand(a);
            if(a.Length==1 && a[0]=="test") { Tests.Run(); return 0; }
            if(a.Length==0 || a[0]=="scan" || a[0]=="scan-image" || a[0]=="mount-disk" || a[0]=="mount-partition") return Commands.Run(a.Length==0?new[]{"scan"}:a);
            if(a.Length<2) throw new ArgumentException("Usage: WinHFSPlus-CLI test | list IMAGE [OFFSET] | mount IMAGE M: [OFFSET] | extract IMAGE \\folder\\file DEST [OFFSET]");
            int count=a[0]=="list"?2:a[0]=="mount"?3:a[0]=="extract"?4:0;
            if(count==0 || a.Length<count || a.Length>count+1) throw new ArgumentException("Invalid arguments");
            if(a[1].StartsWith(@"\\") || a[1].StartsWith("//")) throw new ArgumentException("Local image files only");
            using(var src=new FileStream(a[1],FileMode.Open,FileAccess.Read,FileShare.Read)) {
                long origin=a.Length>count?long.Parse(a[count]):0;
                var volume=new Volume(src,origin,src.Length-origin,a[0]=="mount");
                Console.WriteLine("{0} | {1} | read-only | {2} hidden entries",volume.Root.Name,
                    volume.Journaled?"journaled HFS+":"HFS+",volume.Skipped);
                if(a[0]=="list") List(volume.Root,"",0);
                if(a[0]=="extract") {
                    Entry e=volume.Find(a[2]);
                    if(e==null || e.Directory || e.Unsupported) throw new IOException("Missing or unsupported file");
                    using(var dst=new FileStream(a[3],FileMode.CreateNew,FileAccess.Write)) {
                        for(long p=0;p<e.Size;) {
                            var b=volume.Read(e,p,(int)Math.Min(1048576,e.Size-p));
                            dst.Write(b,0,b.Length); p+=b.Length;
                        }
                    }
                }
                if(a[0]=="mount") Commands.Mount(volume,a[2]);
            }
            return 0;
        } catch(Exception ex) {
            Console.Error.WriteLine(ex.GetBaseException().Message); return 1;
        }
    }
    static void List(Entry e,string prefix,int depth) {
        if(depth>256) throw new InvalidDataException("Path too deep");
        foreach(var child in e.Children.Values) {
            string path=prefix+"\\"+child.Name;
            Console.WriteLine("{0,12} {1}",child.Directory?"<DIR>":child.Unsupported?"<UNSUPPORTED>":child.Size.ToString(),path);
            if(child.Directory) List(child,path,depth+1);
        }
    }
}



