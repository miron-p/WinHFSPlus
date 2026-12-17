using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using Fsp;

static class TreeLab {
    static void Fork(byte[] b,int at,int start,int count,int size) {
        Journal.Put(b,at,size,8);Journal.Put(b,at+12,count);
        Journal.Put(b,at+16,start);Journal.Put(b,at+20,count);
    }
    public static byte[] Sample() {
        const int block=4096,blocks=1024;
        var b=new byte[block*blocks];var h=new byte[512];
        Journal.Put(h,0,0x482b0004);Journal.Put(h,4,0x2100);Journal.Put(h,8,0x4846534a);
        Journal.Put(h,12,1);Journal.Put(h,16,3800000000);Journal.Put(h,20,3800000000);
        Journal.Put(h,32,3);Journal.Put(h,36,1);Journal.Put(h,40,block);
        Journal.Put(h,44,blocks);Journal.Put(h,48,blocks-317);Journal.Put(h,52,317);
        Journal.Put(h,56,block);Journal.Put(h,60,block);Journal.Put(h,64,20);
        Fork(h,112,2,1,block);Fork(h,192,293,8,8*block);Fork(h,352,301,16,16*block);Fork(h,272,4,32,32*block);
        h.CopyTo(b,1024);h.CopyTo(b,b.Length-1024);
        Journal.Put(b,block,1);Journal.Put(b,block+36,36*block,8);Journal.Put(b,block+44,256*block,8);
        var map=new byte[block];
        for(int i=0;i<317;i++) if(i!=3) Draft.Mark(map,i,true);
        Draft.Mark(map,blocks-1,true);map.CopyTo(b,2*block);
        CatalogTree.Header(8,false).CopyTo(b,293*block);
        var attrs=CatalogTree.Header(16,true);attrs[51]=0;Journal.Put(attrs,34,266,2);
        attrs.CopyTo(b,301*block);
        var j=new byte[512];
        Journal.Put(j,0,0x4a4e4c78);Journal.Put(j,4,0x12345678);
        Journal.Put(j,8,512,8);Journal.Put(j,16,512,8);Journal.Put(j,24,256*block,8);
        Journal.Put(j,32,16384);Journal.Put(j,40,512);Journal.Put(j,36,Journal.Sum(j,44));
        j.CopyTo(b,36*block);
        var rows=new[]{
            CatalogRow.New(2,1,"WinHFS+ Lab",true,3800000000),
            CatalogRow.New(16,2,".journal",false,3800000000),
            CatalogRow.New(17,2,".journal_info_block",false,3800000000),
            CatalogRow.New(18,2,"Documents",true,3800000000),
            CatalogRow.New(19,18,"Welcome.txt",false,3800000000)
        };
        Journal.Put(rows[0].Body,4,3);Journal.Put(rows[3].Body,4,1);
        Fork(rows[1].Body,88,36,256,256*block);Fork(rows[2].Body,88,1,1,block);
        var greeting=Encoding.UTF8.GetBytes("Welcome to WinHFS+ Lab.\r\n");
        greeting.CopyTo(b,292*block);Fork(rows[4].Body,88,292,1,greeting.Length);
        CatalogTree.Build(rows,CatalogTree.Header(32,true),32).CopyTo(b,4*block);
        return b;
    }
    public static int AttributeCommand(string[] a) {
        bool set=a[0]=="setattr";
        Journal.Check(a.Length==(set?6:5),"setattr SOURCE.img NEW.img \\path NAME VALUEFILE | rmattr SOURCE.img NEW.img \\path NAME");
        byte[] value=null;
        if(set) {
            Journal.Check(!Path.GetFullPath(a[5]).StartsWith(@"\\") && new FileInfo(a[5]).Length<=16*1024*1024,"Expected a local value file up to 16 MiB");
            value=File.ReadAllBytes(a[5]);
        }
        using(var src=new FileStream(Lab.Local(a[1]),FileMode.Open,FileAccess.Read,FileShare.Read)) {
            var original=new TreeEditor(src);
            var e=original.View.Find(a[3]);
            Journal.Check(e!=null,"Missing file or folder");
            using(var output=new FileStream(Lab.Local(a[2]),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
                src.Position=0;src.CopyTo(output);output.Flush(true);
                var editor=new TreeEditor(output);
                editor.Change(d=>d.Metadata(e.Id,a[4],value));
                var check=new TreeEditor(output).View;
                Entry f;
                bool present=check.Streams(e.Id).TryGetValue(a[4],out f);
                bool absent=!set || (a[4]==Volume.Finder && value.All(x=>x==0)) || (a[4]==Volume.Resource && value.Length==0);
                Journal.Check(absent?!present:(present && f.Size==value.Length && value.SequenceEqual(check.Read(f,0,value.Length))),"Metadata verification failed");
                Console.WriteLine("Reopened and verified "+a[4]+" in "+a[2]);
            }
        }
        return 0;
    }
    public static int Run(string[] args) {
        if(args[0]=="workspace-sample" && args.Length==2) {
            var b=Sample();new TreeEditor(new MemoryStream(b));
            using(var f=new FileStream(Lab.Local(args[1]),FileMode.CreateNew,FileAccess.Write)) f.Write(b,0,b.Length);
            return 0;
        }
        bool mount=args[0]=="workspace";
        if(mount) Journal.Check(args.Length==4 && System.Text.RegularExpressions.Regex.IsMatch(args[3],@"^[D-Zd-z]:\z") &&
            !DriveInfo.GetDrives().Any(x=>x.Name.StartsWith(args[3],StringComparison.OrdinalIgnoreCase)),"workspace SOURCE.img NEW.img M: (free letter)");
        else Journal.Check(args.Length>=5 && args.Length<=6,"edit SOURCE.img NEW.img VERB \\path [argument]");
        using(var src=new FileStream(Lab.Local(args[1]),FileMode.Open,FileAccess.Read,FileShare.Read)) {
            new TreeEditor(src);
            using(var output=new FileStream(Lab.Local(args[2]),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
                src.Position=0;src.CopyTo(output);output.Flush(true);
                var editor=new TreeEditor(output);
                if(mount) {
                    using(var host=new FileSystemHost(new TreeHost(editor))) {
                        int status=host.Mount(args[3].ToUpperInvariant(),null,true);
                        if(status<0) throw new IOException("WinFsp mount failed 0x"+status.ToString("X8"));
                        Console.WriteLine("Writable lab clone mounted at "+args[3]+". Close all files and press Enter to unmount.");
                        Console.ReadLine();
                    }
                } else {
                    string op=args[3],path=args[4];
                    var e=editor.View.Find(path);
                    editor.Change(d=>{
                        if((op=="mkdir" || op=="create") && args.Length==5) {d.Create(path,op=="mkdir");return;}
                        Journal.Check(e!=null,"Missing path");
                        if(op=="delete" && args.Length==5) d.Delete(e.Id);
                        else if(op=="resize" && args.Length==6) d.Resize(e.Id,long.Parse(args[5]));
                        else if((op=="move" || op=="rename") && args.Length==6) d.Move(e.Id,args[5],false);
                        else throw new ArgumentException("Expected mkdir, create, delete, resize, move or rename");
                    });
                }
                Journal.Check(!editor.Failed,"Interrupted transaction. Discard this copy.");
                new TreeEditor(output);
                Console.WriteLine("Reopened and checked "+args[2]);
            }
        }
        return 0;
    }
}
