#if CHECK_UI
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Collections.Generic;

static class ArchiveTests {
    static void Check(bool ok,string s) {if(!ok) throw new Exception("Archive test: "+s);}
    static void Put(byte[] b,int at,int n) {BitConverter.GetBytes(n).CopyTo(b,at);}
    static void Compression(string dir) {
        var hello=Convert.FromBase64String("eJzLSM3JyQcABiwCFQ==");
        var first=Convert.FromBase64String("eJztwYEAAAAAgCDW/SUWqQoAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAABqLYcFsA==");
        var vn=new byte[]{0xe3,97,98,99,0,3,6,0,0,0,0,0,0,0};
        Check(Encoding.ASCII.GetString(Volume.Decode(7,vn,6))=="abcabc","LZVN match");
        Check(Volume.Decode(9,new byte[]{204,123},1)[0]==123,"stored");
        foreach(var bad in new[]{new byte[]{0,5},new byte[]{0xe3,0},new byte[]{0xf1,6}}) {
            try {Volume.Decode(7,bad,6);throw new Exception("invalid LZVN accepted");}catch(InvalidDataException){}
        }
        var disk=TreeLab.Sample();
        var edit=new TreeEditor(new MemoryStream(disk));
        var resource=new byte[280+first.Length+hello.Length];
        Journal.Put(resource,0,256);Journal.Put(resource,256,resource.Length-260);
        Put(resource,260,2);Put(resource,264,20);Put(resource,268,first.Length);
        Put(resource,272,20+first.Length);Put(resource,276,hello.Length);
        first.CopyTo(resource,280);hello.CopyTo(resource,280+first.Length);
        var ids=new List<uint>();
        foreach(int type in new[]{3,4,7,8,9,10,11}) {
            uint id=0;edit.Change(d=>id=d.Create("\\type"+type,false));ids.Add(id);
            byte[] header=new byte[16];Put(header,0,0x636d7066);Put(header,4,type);
            Put(header,8,type==4?65541:type==3?5:6);
            if(type==4) edit.Change(d=>d.Metadata(id,Volume.Resource,resource));
            var stored=new byte[]{204,97,98,99,97,98,99};
            if(type==8 || type==10) {
                var chunk=type==8?vn:stored;
                var blob=new byte[8+chunk.Length];Put(blob,0,8);Put(blob,4,blob.Length);chunk.CopyTo(blob,8);
                edit.Change(d=>d.Metadata(id,Volume.Resource,blob));
            }
            if(type==9) header=header.Concat(stored).ToArray();
            if(type==3 || type==7) header=header.Concat(type==3?hello:vn).ToArray();
            edit.Change(d=>d.Metadata(id,"com.apple.decmpfX",header));
        }
        foreach(uint id in ids) disk[(int)edit.View.ById(id).Record+4*4096+41]=32;
        var key=Encoding.BigEndianUnicode.GetBytes("com.apple.decmpfX");
        for(int i=0;i<=disk.Length-key.Length;i++)
            if(disk[i+key.Length-1]==88 && disk.Skip(i).Take(key.Length).SequenceEqual(key)) disk[i+key.Length-1]=115;
        var v=new Volume(new MemoryStream(disk,false),0,disk.Length,true);
        Check(v.Find(@"\type11").Unsupported,"unknown codec");
        var raw=new Recovery(v,true,false,CancellationToken.None){Archive=true};
        raw.Run(@"\type11",dir);
        Check(raw.Unsupported==1 && raw.Good==0 && raw.Archived==1 &&
            !File.Exists(Path.Combine(raw.Folder,"Data","type11")),"unsupported metadata only");
        var image=Path.Combine(dir,"compressed.img");File.WriteAllBytes(image,disk);
        using(var item=new Item()) {
            item.OpenImage(image,null);
            Check(File.ReadAllText(Path.Combine(item.Target,"type8"))=="abcabc","mounted LZVN read");
            Check(File.ReadAllBytes(Path.Combine(item.Target,"type4")).Length==65541,"mounted zlib size");
        }
        Check(Encoding.ASCII.GetString(v.Read(v.Find(@"\type4"),65534,7))=="aahello","cross-block read");
        var copy=new Recovery(v,true,false,CancellationToken.None){Archive=true};
        copy.Run(@"\type4",dir);
        Check(copy.Good==1 && File.ReadAllBytes(Path.Combine(copy.Folder,"Data","type4")).SequenceEqual(
            Enumerable.Repeat((byte)97,65536).Concat(Encoding.ASCII.GetBytes("hello"))),copy.Summary);
        foreach(int type in new[]{3,7,8,9,10}) {
            var f=v.Find("\\type"+type);
            Check(Encoding.ASCII.GetString(v.Read(f,0,(int)f.Size))==(type==3?"hello":"abcabc"),"type "+type);
        }
        hello[hello.Length-1]^=1;
        try {Volume.Decode(3,hello,5);throw new Exception("bad checksum accepted");} catch(InvalidDataException){}
        Console.WriteLine("PASS | decmpfs 3/4/7/8/9/10, block boundary, corrupt and unsupported input");
    }
    static void Links(string dir) {
        var disk=TreeLab.Sample();
        var rows=new List<CatalogRow>();
        var root=CatalogRow.New(2,1,"Links",true,3800000000);
        Journal.Put(root.Body,4,4);rows.Add(root);
        var hidden=CatalogRow.New(20,2,"\0\0\0\0HFS+ Private Data",true,3800000000);
        Journal.Put(hidden.Body,4,1);rows.Add(hidden);
        var inode=CatalogRow.New(21,20,"iNode123",false,3700000000);
        Journal.Put(inode.Body,32,501);Journal.Put(inode.Body,44,2);
        Journal.Put(inode.Body,88,3,8);Journal.Put(inode.Body,100,1);
        Journal.Put(inode.Body,104,320);Journal.Put(inode.Body,108,1);
        Encoding.ASCII.GetBytes("Mac").CopyTo(disk,320*4096);rows.Add(inode);
        foreach(string name in new[]{"one","two","broken"}) {
            var link=CatalogRow.New((uint)rows.Count+19,2,name,false,3800000000);
            Journal.Put(link.Body,44,name=="broken"?456:123);
            Encoding.ASCII.GetBytes("hlnkhfs+").CopyTo(link.Body,48);rows.Add(link);
        }
        CatalogTree.Build(rows,CatalogTree.Header(32,true),32).CopyTo(disk,4*4096);
        var image=Path.Combine(dir,"links.img");File.WriteAllBytes(image,disk);
        using(var item=new Item()) {
            item.OpenImage(image,null);
            Check(File.ReadAllText(Path.Combine(item.Target,"one"))=="Mac" &&
                File.ReadAllText(Path.Combine(item.Target,"two"))=="Mac","mounted hard links");
        }
        foreach(bool lazy in new[]{false,true}) {
            var v=new Volume(new MemoryStream(disk,false),0,disk.Length,lazy);
            Check(v.Find(@"\one").Inode==v.Find(@"\two").Inode && v.Find(@"\one").Content.Id==21,"file links");
            var copy=new Recovery(v,true,false,CancellationToken.None){Archive=lazy,PreserveLinks=lazy};
            copy.Run("\\",dir);
            Check(copy.Good==2 && copy.Unsupported==1 && copy.Failed==0 && copy.Linked==(lazy?1:0),copy.Summary+" links "+copy.Linked);
            if(lazy) {
                var meta=File.ReadAllText(Path.Combine(copy.Folder,"Metadata","00000016.json"));
                Check(meta.Contains("\"uid\":501") && meta.Contains("\"linkReference\":123") &&
                    meta.Contains("\"contentId\":21") && meta.Contains("\"mode\":"),"inode metadata");
                var resume=new Recovery(v,true,false,CancellationToken.None);
                resume.Resume(copy.Folder);
                Check(resume.PreserveLinks && resume.Archive && resume.Reused==2 && resume.Failed==0,"link resume");
            }
            var one=Path.Combine(copy.Folder,"Data","one");var two=Path.Combine(copy.Folder,"Data","two");
            var date=new DateTime(1904,1,1,0,0,0,DateTimeKind.Utc).AddSeconds(3700000000);
            Check(File.GetCreationTimeUtc(one)==date && File.GetLastWriteTimeUtc(one)==date,"timestamps");
            Check(File.ReadAllText(two)=="Mac","inode data");
            File.WriteAllText(one,"New");
            Check(File.ReadAllText(two)==(lazy?"New":"Mac"),"link semantics");
        }
        Console.WriteLine("PASS | private inode, broken link, independent vs NTFS-linked files, timestamps");
    }
    public static void Run() {
        string dir=Directory.CreateDirectory(Path.GetFullPath("arch-"+Guid.NewGuid().ToString("N").Substring(0,6))).FullName;
        Compression(dir);Links(dir);
        var disk=TreeLab.Sample();var edit=new TreeEditor(new MemoryStream(disk));
        var bytes=new byte[9000];new Random(36).NextBytes(bytes);
        var finder=new byte[32];finder[1]=7;
        edit.Change(d=>d.Metadata(19,Volume.Finder,finder));
        edit.Change(d=>d.Metadata(19,Volume.Resource,bytes));
        edit.Change(d=>d.Metadata(19,"com.apple.metadata:_kMDItemUserTags",new byte[]{17,52}));
        edit.Change(d=>d.Metadata(18,"com.apple.metadata:kMDItemFinderComment",new byte[]{91,17}));
        var v=new Volume(new MemoryStream(disk,false),0,disk.Length,true);
        var copy=new Recovery(v,true,false,CancellationToken.None){Archive=true};
        copy.Run("\\",dir);
        Check(copy.Failed==0 && copy.Archived>=3,copy.Summary);
        string folder=Path.Combine(copy.Folder,"Metadata");
        var all=Directory.GetFiles(folder,"*.bin");
        Check(all.Any(p=>File.ReadAllBytes(p).SequenceEqual(finder)) &&
            all.Any(p=>File.ReadAllBytes(p).SequenceEqual(new byte[]{91,17})) &&
            all.Any(p=>File.ReadAllBytes(p).SequenceEqual(new byte[]{17,52})),"metadata");
        var res=all.Single(p=>File.ReadAllBytes(p).SequenceEqual(bytes));
        var resume=new Recovery(v,true,false,CancellationToken.None);resume.Resume(copy.Folder);
        Check(resume.Archive && resume.Archived==copy.Archived && resume.Failed==0,resume.Summary);
        File.WriteAllText(res,"conflict");
        var conflict=new Recovery(v,true,false,CancellationToken.None);conflict.Resume(copy.Folder);
        Check(conflict.Failed==1 && File.ReadAllText(res)=="conflict","sidecar conflict");
        Console.WriteLine("PASS | resource fork, FinderInfo, folder comment, tags, archive resume and conflict");
    }
}
#endif
