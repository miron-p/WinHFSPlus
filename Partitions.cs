using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

sealed class Partition {
    public int Number;
    public long Start,Length;
    public string Scheme,Format;
    public bool Native { get {return Format=="exFAT" || Format=="NTFS" || Format=="FAT32" || Format=="FAT16" || Format=="FAT12";} }
    static string WindowsFormat(byte[] boot) {
        if(boot[510]!=85 || boot[511]!=170) return null;
        switch(Encoding.ASCII.GetString(boot,3,8)) {
            case "EXFAT   ": return "exFAT";
            case "NTFS    ": return "NTFS";
            case "-FVE-FS-": return "BitLocker";
        }
        if(Encoding.ASCII.GetString(boot,82,8)=="FAT32   ") return "FAT32";
        string fat=Encoding.ASCII.GetString(boot,54,8);
        if(fat=="FAT16   " || fat=="FAT12   ") return fat.Trim();
        return null;
    }
    void Detect(Stream s) {
        var boot=Read(s,Start,512);
        Format=WindowsFormat(boot);
        if(Format!=null) return;
        if(Encoding.ASCII.GetString(boot,32,4)=="NXSB") { Format="APFS"; return; }
        uint magic=Length>=2048?BE(Read(s,Start+1024,4),0):0;
        Format=magic==0x482b0004?"HFS+":magic==0x48580005?"HFSX":"Unknown";
    }
    public Volume Load(Stream s) { return new Volume(s,Start,Length,true); }
    static byte[] Read(Stream s,long at,int n) {
        if(at<0 || at>s.Length-n) throw new InvalidDataException("Partition metadata outside disk");
        var b=new byte[n]; s.Position=at;
        for(int p=0;p<n;) {
            int k=s.Read(b,p,n-p);
            if(k==0) throw new EndOfStreamException();
            p+=k;
        }
        return b;
    }
    static uint BE(byte[] b,int at) {
        return ((uint)b[at]<<24)|((uint)b[at+1]<<16)|((uint)b[at+2]<<8)|b[at+3];
    }
    static uint LE(byte[] b,int at) { return BitConverter.ToUInt32(b,at); }
    static long Lba(byte[] b,int at) {return checked((long)BitConverter.ToUInt64(b,at));}
    public static uint Crc(byte[] b,int count) {
        uint crc=0xffffffff;
        for(int i=0;i<count;i++) {
            crc^=b[i];
            for(int j=0;j<8;j++) crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0);
        }
        return ~crc;
    }
    static void Check(bool ok) {
        if(!ok) throw new InvalidDataException("Invalid partition table, bounds or CRC");
    }
    public static List<Partition> Find(Stream s,int sector) {
        return Map(s,sector).FindAll(p=>p.Format=="HFS+");
    }
    public static List<Partition> Map(Stream s,int sector) {
        var ranges=new List<Partition>();
        Check((sector==512 || sector==4096) && s.Length>=sector*2 && s.Length%sector==0);
        byte[] first=Read(s,0,512), h=Read(s,sector,sector);
        bool mbr=first[510]==85 && first[511]==170 && WindowsFormat(first)==null;
        if(Encoding.ASCII.GetString(h,0,8)=="EFI PART") {
            int len=checked((int)LE(h,12)); uint crc=LE(h,16);
            Array.Clear(h,16,4);
            Check(len>=92 && len<=sector && Crc(h,len)==crc && Lba(h,24)==1);
            long start=Lba(h,72),min=Lba(h,40),max=Lba(h,48);
            int count=checked((int)LE(h,80)), width=checked((int)LE(h,84));
            Check(count>0 && count<=4096 && width>=128 && width<=4096 && width%8==0 &&
                start>=2 && min<=max && max<s.Length/sector-1 && start<=min-(count*width+sector-1)/sector);
            var table=Read(s,start*sector,count*width);
            Check(Crc(table,table.Length)==LE(h,88));
            for(int i=0;i<count;i++) {
                int p=i*width;
                int j=0; while(j<16 && table[p+j]==0) j++;
                if(j==16) continue;
                long a=Lba(table,p+32),b=Lba(table,p+40);
                Check(a>=min && b>=a && b<=max);
                ranges.Add(new Partition {Number=i+1,Scheme="GPT",Start=a*sector,Length=(b-a+1)*sector});
            }
        } else if(first[0]==69 && first[1]==82) {
            int unit=first[2]*256+first[3];
            Check(unit>=512 && unit<=4096 && (unit&(unit-1))==0);
            int total=1;
            for(int i=1;i<=total;i++) {
                var r=Read(s,i*unit,512);
                Check(r[0]==80 && r[1]==77 && BE(r,4)>0 && BE(r,4)<=4096);
                if(i==1) total=(int)BE(r,4);
                Check(BE(r,4)==total);
                if(BE(r,12)==0) continue;
                ranges.Add(new Partition {Number=i,Scheme="APM",Start=(long)BE(r,8)*unit,Length=(long)BE(r,12)*unit});
            }
        } else if(mbr) {
            for(int i=0;i<4;i++) {
                int p=446+16*i;
                if(first[p+4]==0) continue;
                Check(first[p+4]!=0xee);
                if(first[p+4]==5 || first[p+4]==15 || first[p+4]==133) continue;
                ranges.Add(new Partition {Number=i+1,Scheme="MBR",Start=(long)LE(first,p+8)*sector,
                    Length=(long)LE(first,p+12)*sector});
            }
        }
        if(!mbr && ranges.Count==0 && !(first[0]==69 && first[1]==82) && Encoding.ASCII.GetString(h,0,8)!="EFI PART")
            ranges.Add(new Partition {Number=0,Scheme="RAW",Length=s.Length});
        long end=0;
        ranges.Sort((a,b)=>a.Start.CompareTo(b.Start));
        foreach(var part in ranges) {
            Check(part.Start>=end && (part.Number==0 || part.Start>0) && part.Length>0 && part.Start<=s.Length-part.Length);
            end=part.Start+part.Length;
            try { part.Detect(s); } catch(IOException) { part.Format="Unreadable"; }
        }
        return ranges;
    }
}

