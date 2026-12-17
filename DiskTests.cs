using System;
using System.IO;
using System.Text;

static class DiskTests {
    static void Set(byte[] b,int at,int n) { BitConverter.GetBytes(n).CopyTo(b,at); }
    static void Big(byte[] b,int at,int n) { Set(b,at,n); Array.Reverse(b,at,4); }
    public static byte[] Gpt(int sector,byte[] volume) {
        var b=new byte[256*sector];
        b[510]=85; b[511]=170; b[450]=238;
        Set(b,454,1); Set(b,458,255);
        int h=sector,p=sector*2;
        Encoding.ASCII.GetBytes("EFI PART").CopyTo(b,h);
        Set(b,h+8,65536); Set(b,h+12,92); Set(b,h+24,1); Set(b,h+32,255);
        Set(b,h+40,34); Set(b,h+48,222); Set(b,h+72,2);
        Set(b,h+80,128); Set(b,h+84,128);
        new Guid("48465300-0000-11aa-aa11-00306543ecac").ToByteArray().CopyTo(b,p+128);
        Set(b,p+128+16,42); Set(b,p+128+32,64); Set(b,p+128+40,127);
        var table=new byte[16384]; Array.Copy(b,p,table,0,table.Length);
        Set(b,h+88,(int)Partition.Crc(table,table.Length));
        var header=new byte[92]; Array.Copy(b,h,header,0,92);
        Set(b,h+16,(int)Partition.Crc(header,92));
        volume.CopyTo(b,64*sector);
        return b;
    }
    public static byte[] Mixed(byte[] volume) {
        const int sector=4096;
        byte[] b=Gpt(sector,volume);
        int p=sector*2;
        // Two independent test catalogs around an exFAT signature, not a formatted exFAT volume.
        Set(b,p+128+40,79);
        new Guid("ebd0a0a2-b9e5-4433-87c0-68b6b72699c7").ToByteArray().CopyTo(b,p+256);
        Set(b,p+256+16,43); Set(b,p+256+32,80); Set(b,p+256+40,143);
        Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(b,80*sector+3);
        b[80*sector+510]=85; b[80*sector+511]=170;
        // Even a stale HFS+ header must not take precedence over a native filesystem.
        Array.Copy(volume,1024,b,80*sector+1024,512);
        Array.Copy(b,p+128,b,p+384,128);
        Set(b,p+384+16,44); Set(b,p+384+32,144); Set(b,p+384+40,207);
        volume.CopyTo(b,144*sector);
        Encoding.BigEndianUnicode.GetBytes("Work").CopyTo(b,64*sector+8192+22);
        Encoding.BigEndianUnicode.GetBytes("Home").CopyTo(b,144*sector+8192+22);
        var table=new byte[16384]; Array.Copy(b,p,table,0,table.Length);
        Set(b,sector+88,(int)Partition.Crc(table,table.Length));
        Set(b,sector+16,0);
        var header=new byte[92]; Array.Copy(b,sector,header,0,92);
        Set(b,sector+16,(int)Partition.Crc(header,92));
        return b;
    }
    static void Expect(byte[] b,int sector,string scheme,int id) {
        using(var s=new MemoryStream(b,false)) {
            var list=Partition.Find(s,sector);
            if(list.Count!=1 || list[0].Number!=id || list[0].Scheme!=scheme ||
               list[0].Load(s).Root.Name!="Demo") throw new Exception("Bad "+scheme+" scan");
        }
    }
    static void Bad(byte[] b) {
        using(var s=new MemoryStream(b,false)) {
            try { Partition.Find(s,512)[0].Load(s); }
            catch(InvalidDataException) { return; }
            throw new Exception("Accepted invalid partition");
        }
    }
    public static void Run(byte[] volume) {
        using(var mix=new MemoryStream(Mixed(volume),false)) {
            var all=Partition.Map(mix,4096);var apple=Partition.Find(mix,4096);
            if(all.Count!=3 || !all[1].Native || all[1].Format!="exFAT" || apple.Count!=2 ||
                apple[0].Load(mix).Root.Name!="Work" || apple[1].Load(mix).Root.Name!="Home")
                throw new Exception("Mixed partition failure");
            Console.WriteLine("PASS | mixed GPT: HFS+ / exFAT / HFS+");
        }
        Expect(volume,512,"RAW",0);
        Expect(Gpt(512,volume),512,"GPT",2);
        Expect(Gpt(4096,volume),4096,"GPT",2);
        var bad=Gpt(512,volume); bad[1027]^=1; Bad(bad);
        bad=Gpt(512,volume); bad[560]^=1; Bad(bad);
        var m=new byte[128*512];
        m[510]=85; m[511]=170; m[450]=175;
        Set(m,454,8); Set(m,458,64); volume.CopyTo(m,4096);
        Expect(m,512,"MBR",1);
        Set(m,458,63); Bad(m);
        Set(m,458,129); Bad(m);
        var a=new byte[128*512];
        a[0]=69;a[1]=82;a[2]=2;a[512]=80;a[513]=77;
        Big(a,516,1);Big(a,520,8);Big(a,524,64);
        Encoding.ASCII.GetBytes("Apple_HFS").CopyTo(a,560);
        volume.CopyTo(a,4096); Expect(a,512,"APM",1);
        if(Partition.Find(new MemoryStream(new byte[4096]),512).Count!=0)
            throw new Exception("Blank media detected");
        Console.WriteLine("PASS | RAW, GPT 512/4096, MBR, APM, blank media, both GPT CRCs, partition bounds");
    }
}
