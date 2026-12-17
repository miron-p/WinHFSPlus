using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
using Info=Fsp.Interop.FileInfo;

// Minimal parser fixture, deliberately not a mountable macOS filesystem.
static class Tests {
    static void Put(byte[] b,int at,long n,int width=4) {
        while(width>0) { b[at+ --width]=(byte)n; n>>=8; }
    }
    static void Journal(byte[] b,bool pending) {
        int j=12288;
        Put(b,j,0x4a4e4c78); Put(b,j+4,0x12345678);
        Put(b,j+8,512,8); Put(b,j+16,pending?1024:512,8);
        Put(b,j+24,4096,8); Put(b,j+32,512); Put(b,j+40,512);
        Put(b,j+36,0);
        uint sum=0;
        for(int i=j;i<j+44;i++) sum=unchecked((sum*256)^(sum+b[i]));
        Put(b,j+36,~sum);
    }
    static int Record(byte[] b,int offset,string name,int parent,int id,bool dir) {
        int p=8192+offset;
        Put(b,p,6+name.Length*2,2); Put(b,p+2,parent); Put(b,p+6,name.Length,2);
        Encoding.BigEndianUnicode.GetBytes(name).CopyTo(b,p+8);
        p+=8+name.Length*2;
        Put(b,p,dir?1:2,2); Put(b,p+8,id);
        return p;
    }
    internal static byte[] Fixture() {
        var b=new byte[32768];
        Put(b,1024,0x482b0004); Put(b,1028,0x2100); Put(b,1036,4);
        Put(b,1064,512); Put(b,1068,64);
        Put(b,2048,1); Put(b,2084,12288,8); Put(b,2092,4096,8); Journal(b,false);
        Put(b,1296,8192,8); Put(b,1312,8); Put(b,1316,16);
        b[4104]=1; Put(b,4120,1); Put(b,4124,1); Put(b,4128,4096,2);
        b[8200]=255; Put(b,8202,3,2);
        Put(b,12286,14,2); Put(b,12284,130,2); Put(b,12282,250,2); Put(b,12280,550,2);
        Record(b,14,"Demo",1,2,true); Record(b,130,"Docs",2,16,true);
        int f=Record(b,250,"Cafe\u0301.txt",16,17,false)+88;
        Put(b,f,517,8); Put(b,f+16,40); Put(b,f+20,1); Put(b,f+24,44); Put(b,f+28,1);
        b[40*512+511]=33; Encoding.ASCII.GetBytes("hello").CopyTo(b,44*512);
        return b;
    }
    static void Assert(bool ok) { if(!ok) throw new Exception("Test failed"); }
    static void Reject(byte[] b,string reason) {
        try { new Volume(new MemoryStream(b,false),0); }
        catch(InvalidDataException ex) { if(ex.Message.Contains(reason)) return; throw; }
        throw new Exception("Accepted "+reason);
    }
    static void CheckPaging() {
        var v=new Volume(new MemoryStream(Fixture(),false),0);
        var folder=new Entry {Directory=true};
        for(int i=9999;i>=0;i--) {
            string key="File"+i.ToString("D5");
            folder.Children.Add(key,new Entry{Name=key,Id=(uint)i,Invisible=i%7==0});
        }
        var fs=new WinHfs(v){HideMacFiles=true};
        string marker=null,name; Info info;
        int expected=0;
        for(;;) {
            object ctx=null;
            for(int j=0;j<37;j++) {
                while(expected<10000 && expected%7==0) expected++;
                if(!fs.ReadDirectoryEntry(folder,null,null,marker,ref ctx,out name,out info)) {
                    Assert(expected==10000);
                    fs.HideMacFiles=false;ctx=null;
                    Assert(fs.ReadDirectoryEntry(folder,null,null,"FILE00006!",ref ctx,out name,out info) && name=="File00007");
                    ctx=null;
                    Assert(!fs.ReadDirectoryEntry(folder,null,null,"File09999",ref ctx,out name,out info));
                    return;
                }
                Assert(expected<10000 && info.IndexNumber==(ulong)expected++);
                marker=name.ToUpperInvariant();
            }
        }
    }
    public static void Run() {
        CheckPaging();
        Console.WriteLine("PASS | 10,000-entry paging, hidden rows, missing and mixed-case markers");
        var b=Fixture(); DiskTests.Run(b);
        var v=new Volume(new MemoryStream(b,false),0);
        var fs=new WinHfs(v);
        string path="\\docs\\Caf\u00e9.txt";
        object node,d,c=null; Info i; string s;
        Assert(fs.ReadDirectoryEntry(v.Root,null,null,null,ref c,out s,out i) && s=="Docs");
        Assert(fs.Open(path,0,2,out node,out d,out i,out s)<0);
        Assert(fs.Open(path,0,1,out node,out d,out i,out s)==0 && i.FileSize==517);
        IntPtr buf=Marshal.AllocHGlobal(16);
        try {
            uint n;
            Assert(fs.Read(node,d,buf,511,16,out n)==0 && n==6 && Marshal.PtrToStringAnsi(buf,6)=="!hello");
            Assert(fs.Read(node,d,buf,517,1,out n)<0 && n==0);
        } finally { Marshal.FreeHGlobal(buf); }
        var hidden=Fixture();
        Put(hidden,Record(hidden,130,"Docs",2,16,true)+56,0x4000,2);
        var hv=new Volume(new MemoryStream(hidden,false),0);
        var filtered=new WinHfs(hv){HideMacFiles=true};
        c=null;
        Assert(!filtered.ReadDirectoryEntry(hv.Root,null,null,null,ref c,out s,out i));
        filtered.HideMacFiles=false;c=null;
        Assert(filtered.ReadDirectoryEntry(hv.Root,null,null,null,ref c,out s,out i) && s=="Docs");
        Console.WriteLine("PASS | Finder invisible folder and visibility toggle");
        b[1030]=32; Reject(b,"dirty");
        b=Fixture(); Journal(b,true); Reject(b,"replay");
        b=Fixture(); b[12324]^=1; Reject(b,"checksum");
        b=Fixture(); Put(b,8192,1); Reject(b,"cycle");
        b=Fixture(); Put(b,1312,62); Reject(b,"Extent");
        Console.WriteLine("PASS | enumeration, Unicode lookup, denied write, fragmented read, EOF, dirty flag, pending journal, checksum, cycle, extent bounds");
    }
}


