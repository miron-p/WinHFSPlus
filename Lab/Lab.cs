using System;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using Fsp;
using Info=Fsp.Interop.FileInfo;

sealed class LabMount : WinHfs {
    readonly Writer writer;
    readonly byte[] writable;
    public LabMount(Writer w) : base(w.Volume) {
        writer=w;
        var sd=new RawSecurityDescriptor("O:SYG:SYD:P(A;;FRFWFX;;;"+WindowsIdentity.GetCurrent().User.Value+")");
        writable=new byte[sd.BinaryLength];sd.GetBinaryForm(writable,0);
    }
    protected override Info Stat(Entry e) {
        var i=base.Stat(e);
        if(e==writer.Target) i.FileAttributes=128;
        return i;
    }
    public override int GetSecurityByName(string path,out uint attrs,ref byte[] sd) {
        int status=base.GetSecurityByName(path,out attrs,ref sd);
        if(status==0 && sd!=null && writer.Volume.Find(path)==writer.Target) sd=writable;
        return status;
    }
    public override int GetSecurity(object node,object desc,ref byte[] sd) {
        if(node!=writer.Target) return base.GetSecurity(node,desc,ref sd);
        if(sd!=null) sd=writable;
        return 0;
    }
    public override int Open(string path,uint options,uint access,out object node,out object desc,out Info info,out string name) {
        if(writer.Volume.Find(path)==writer.Target) access&=~0x116u;
        return base.Open(path,options,access,out node,out desc,out info,out name);
    }
    public override int Write(object node,object desc,IntPtr buffer,ulong offset,uint length,bool append,bool paging,
        out uint done,out Info info) {
        done=0;info=Stat((Entry)node);
        if(node!=writer.Target) return STATUS_MEDIA_WRITE_PROTECTED;
        if(writer.Failed) return STATUS_IO_DEVICE_ERROR;
        ulong size=(ulong)writer.Target.Size;
        if(append) return STATUS_DISK_FULL;
        if(offset>=size) return paging?0:STATUS_DISK_FULL;
        if(!paging && length>size-offset) return STATUS_DISK_FULL;
        ulong n=Math.Min(length,size-offset);
        if(n==0) return 0;
        if(n>65536) return STATUS_INVALID_PARAMETER;
        try {
            var b=new byte[(int)n];Marshal.Copy(buffer,b,0,b.Length);
            writer.Write((long)offset,b);done=(uint)b.Length;info=Stat((Entry)node);return 0;
        } catch(Exception e) {Console.Error.WriteLine(e.Message);return STATUS_IO_DEVICE_ERROR;}
    }
    public override int Flush(object node,object desc,out Info info) {
        info=Stat((Entry)node);return writer.Failed?STATUS_IO_DEVICE_ERROR:0;
    }
}

static class Lab {
    internal static string Local(string name) {
        var path=Path.GetFullPath(name);
        if(path.StartsWith(@"\\") || path.IndexOf(':',2)>=0 || !path.EndsWith(".img",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Local .img files only");
        return path;
    }
    static int Main(string[] a) {
        Console.WriteLine("WinHFS+ Lab 0.12 preview | Experimental clone writes only\nWinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos\nhttps://github.com/winfsp/winfsp");
        try {
            if(a.Length==0) {
                var folder=AppDomain.CurrentDomain.BaseDirectory;
                string destPath=Path.Combine(folder,"Session-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N").Substring(0,6)+".img");
                var occupied=DriveInfo.GetDrives();
                char letter="MNOPQRSTUVWXYZLKJIHGFED".FirstOrDefault(c=>!occupied.Any(d=>d.Name[0]==c));
                Journal.Check(letter!=0,"No drive letter available");
                Console.WriteLine("Temporary test mount. Keep this window open. Changes are saved to "+destPath);
                return TreeLab.Run(new[]{"workspace",Path.Combine(folder,"workspace.img"),destPath,letter+":"});
            }
            if(a.Length>0 && (a[0]=="setattr" || a[0]=="rmattr")) return TreeLab.AttributeCommand(a);
            if(a.Length>0 && (a[0]=="workspace" || a[0]=="workspace-sample" || a[0]=="edit")) return TreeLab.Run(a);
            if(a.Length==1 && a[0]=="test") {LabTests.Run();TreeTests.Run();MacTests.Run();return 0;}
            if(a.Length==2 && a[0]=="sample") {
                using(var output=new FileStream(Local(a[1]),FileMode.CreateNew,FileAccess.Write)) {
                    var b=LabTests.Sample(false);output.Write(b,0,b.Length);
                }
                return 0;
            }
            if(!((a.Length==6 && a[0]=="patch") || (a.Length==5 && a[0]=="mount")))
                throw new ArgumentException("Usage: test | sample NEW.img | patch SOURCE.img NEW.img \\path OFFSET HEX | mount SOURCE.img NEW.img \\path M:");
            string dest=Local(a[2]);
            byte[] data=null;long offset=0;
            if(a[0]=="patch") {
                offset=long.Parse(a[4]);
                Journal.Check(a[5].Length%2==0 && a[5].Length<=131072,"Expected hexadecimal bytes");
                data=new byte[a[5].Length/2];
                for(int i=0;i<data.Length;i++) data[i]=Convert.ToByte(a[5].Substring(2*i,2),16);
            } else Journal.Check(System.Text.RegularExpressions.Regex.IsMatch(a[4],@"^[D-Zd-z]:\z") &&
                !DriveInfo.GetDrives().Any(x=>x.Name.StartsWith(a[4],StringComparison.OrdinalIgnoreCase)),"Choose a free drive letter D: to Z:");
            using(var src=new FileStream(Local(a[1]),FileMode.Open,FileAccess.Read,FileShare.Read)) {
                var check=new Writer(src,a[3]);
                if(data!=null) check.Plan(offset,data,0);
                using(var clone=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
                    src.Position=0;src.CopyTo(clone);clone.Flush(true);
                    var w=new Writer(clone,a[3]);
                    if(data!=null) {
                        w.Write(offset,data);
                        var after=new Writer(clone,a[3]);
                        Journal.Check(after.Volume.Read(after.Target,offset,data.Length).SequenceEqual(data),"Reopen validation failed");
                        Console.WriteLine("Verified "+data.Length+" bytes in "+dest);
                    } else {
                        using(var host=new FileSystemHost(new LabMount(w))) {
                            int status=host.Mount(a[4].ToUpperInvariant(),null,true);
                            if(status<0) throw new IOException("WinFsp mount failed 0x"+status.ToString("X8"));
                            Console.WriteLine("CLONE ONLY | "+a[4]+" | existing bytes of "+a[3]+" only. Close files and press Enter to unmount.");
                            Console.ReadLine();
                        }
                        Journal.Check(!w.Failed,"Clone may be incomplete. Discard it.");
                        new Writer(clone,a[3]);
                    }
                }
            }
            return 0;
        } catch(Exception e) {Console.Error.WriteLine(e.Message);return 1;}
    }
}
