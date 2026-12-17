using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Runtime.InteropServices;
using Fsp;
using Info=Fsp.Interop.FileInfo;

// The host is mounted with WinFsp's synchronized dispatcher. Handles keep a
// catalog ID across commits, including renames of any ancestor.
sealed class TreeHost : WinHfs {
    readonly TreeEditor editor;
    readonly byte[] acl;
    public TreeHost(TreeEditor e) : base(e.View) {
        editor=e;
        var sd=new RawSecurityDescriptor("O:SYG:SYD:P(A;;FA;;;"+WindowsIdentity.GetCurrent().User.Value+")");
        acl=new byte[sd.BinaryLength];sd.GetBinaryForm(acl,0);
    }
    Entry Current(object node) {return node==null?null:v.ById(((Entry)node).Id);}
    protected override Info Stat(Entry e) {
        var i=base.Stat(e);
        if(e!=null) i.FileAttributes=e.Directory?16u:32u;
        return i;
    }
    public override int Init(object host) {
        int result=base.Init(host);
        ((FileSystemHost)host).FileInfoTimeout=0;
        return result;
    }
    int Apply(Action<Draft> change) {
        try {editor.Change(change);v=editor.View;return 0;}
        catch(NoSpace) {return STATUS_DISK_FULL;}
        catch(InvalidDataException ex) {Console.Error.WriteLine(ex.Message);return STATUS_ACCESS_DENIED;}
        catch(Exception ex) {Console.Error.WriteLine(ex.Message);return STATUS_IO_DEVICE_ERROR;}
    }
    public override int GetSecurityByName(string path,out uint attrs,ref byte[] sd) {
        int result=base.GetSecurityByName(path,out attrs,ref sd);
        if(sd!=null && result==0) sd=acl;
        return result;
    }
    public override int GetSecurity(object node,object desc,ref byte[] sd) {
        if(sd!=null) sd=acl;
        return 0;
    }
    public override int Open(string path,uint options,uint access,out object node,out object desc,out Info info,out string name) {
        return base.Open(path,options,0,out node,out desc,out info,out name);
    }
    public override int Create(string path,uint options,uint access,uint attrs,byte[] security,ulong allocation,
        out object node,out object desc,out Info info,out string normalized) {
        node=desc=null;info=new Info();normalized=null;
        if(v.Find(path)!=null) return STATUS_OBJECT_NAME_COLLISION;
        if(allocation>(ulong)v.Free) return STATUS_DISK_FULL;
        if((attrs&0x400)!=0) return STATUS_NOT_SUPPORTED;
        if(!TreeEditor.Legal(Path.GetFileName(path))) return STATUS_OBJECT_NAME_INVALID;
        uint id=0;
        int result=Apply(d=>id=d.Create(path,(options&FILE_DIRECTORY_FILE)!=0));
        if(result==0) {node=v.ById(id);info=Stat((Entry)node);}
        return result;
    }
    public override int Overwrite(object node,object desc,uint attrs,bool replace,ulong allocation,out Info info) {
        if(allocation>(ulong)v.Free+Stat(Current(node)).AllocationSize) {info=new Info();return STATUS_DISK_FULL;}
        return SetFileSize(node,desc,0,false,out info);
    }
    public override int GetFileInfo(object node,object desc,out Info info) {
        Entry e=Current(node);info=Stat(e);return e==null?STATUS_FILE_DELETED:0;
    }
    public override int Read(object node,object desc,IntPtr buf,ulong offset,uint length,out uint done) {
        done=0;Entry e=Current(node);
        if(editor.Failed) return STATUS_IO_DEVICE_ERROR;
        return e==null?STATUS_FILE_DELETED:base.Read(e,desc,buf,offset,length,out done);
    }
    public override bool ReadDirectoryEntry(object node,object desc,string pattern,string marker,
        ref object context,out string name,out Info info) {
        Entry e=Current(node);
        if(e==null) {name=null;info=new Info();return false;}
        return base.ReadDirectoryEntry(e,desc,pattern,marker,ref context,out name,out info);
    }
    public override int Write(object node,object desc,IntPtr buffer,ulong offset,uint length,bool append,bool paging,
        out uint done,out Info info) {
        Entry e=Current(node);info=Stat(e);done=0;
        if(e==null) return STATUS_FILE_DELETED;
        if(e.Directory) return STATUS_FILE_IS_A_DIRECTORY;
        if(append) offset=(ulong)e.Size;
        if(paging) {
            if(offset>=(ulong)e.Size) return 0;
            length=(uint)Math.Min((ulong)e.Size-offset,length);
        }
        if(length==0) return 0;
        if(offset>(ulong)v.Capacity || length>(ulong)v.Capacity-offset) return STATUS_DISK_FULL;
        // A large WinFsp write may require several bounded journal transactions.
        while(done<length) {
            int n=(int)Math.Min(256u*1024,length-done);
            var buf=new byte[n];Marshal.Copy(IntPtr.Add(buffer,(int)done),buf,0,n);
            long start=(long)offset+done;
            int result=Apply(d=>d.Write(e.Id,start,buf));
            if(result!=0) return done==0?result:0;
            done+=(uint)n;info=Stat(Current(node));
        }
        return 0;
    }
    public override int SetFileSize(object node,object desc,ulong size,bool allocation,out Info info) {
        Entry e=Current(node);info=Stat(e);
        if(e==null) return STATUS_FILE_DELETED;
        if(e.Directory) return STATUS_FILE_IS_A_DIRECTORY;
        if(size>(ulong)v.Capacity) return STATUS_DISK_FULL;
        if(size==(ulong)e.Size || (allocation && size>(ulong)e.Size)) return 0;
        int result=Apply(d=>d.Resize(e.Id,(long)size));info=Stat(Current(node));return result;
    }
    public override int SetBasicInfo(object node,object desc,uint attrs,ulong created,ulong access,ulong modified,ulong changed,out Info info) {
        var e=Current(node);info=Stat(e);
        if(e==null) return STATUS_FILE_DELETED;
        if(created==0 && modified==0) return 0;
        int result=Apply(d=>d.Times(e.Id,created,modified));info=Stat(Current(node));return result;
    }
    public override int CanDelete(object node,object desc,string path) {
        Entry e=Current(node);
        if(e==null || e.Id==2) return STATUS_CANNOT_DELETE;
        return e.Children.Count==0?0:STATUS_DIRECTORY_NOT_EMPTY;
    }
    public override void Cleanup(object node,object desc,string path,uint flags) {
        if((flags&CleanupDelete)==0 || CanDelete(node,desc,path)!=0) return;
        uint id=((Entry)node).Id;
        if(Apply(d=>d.Delete(id))!=0) {
            editor.Failed=true;
            Console.Error.WriteLine("Delete failed. Close the mount and discard the copy.");
        }
    }
    public override int Rename(object node,object desc,string path,string dest,bool replace) {
        var e=Current(node);var other=v.Find(dest);
        if(e==null || e.Id==2) return STATUS_ACCESS_DENIED;
        if(other!=null && other.Id!=e.Id && !replace) return STATUS_OBJECT_NAME_COLLISION;
        return Apply(d=>d.Move(e.Id,dest,replace));
    }
    public override int Flush(object node,object desc,out Info info) {
        info=Stat(Current(node));return editor.Failed?STATUS_IO_DEVICE_ERROR:0;
    }
}
