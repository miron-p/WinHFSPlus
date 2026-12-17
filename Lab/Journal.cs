using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

// One block-list transaction, 512-byte journal sectors. All offsets are relative
// to the raw volume. The disk adapter never supplies a writable stream.
sealed class Journal {
    readonly Stream file;
    public readonly long Start,Size;
    readonly int listBytes,max;
    readonly bool little;
    readonly byte[] header;
    long cursor;
    public Action<string> AfterBarrier;
    public static void Check(bool ok,string message) {
        if(!ok) throw new InvalidDataException(message);
    }
    public static long Get(byte[] b,int at,int n=4,bool le=false) {
        long x=0;
        for(int i=0;i<n;i++) x=checked(x*256+b[at+(le?n-1-i:i)]);
        return x;
    }
    public static void Put(byte[] b,int at,long x,int n=4,bool le=false) {
        for(int i=0;i<n;i++) {b[at+(le?i:n-1-i)]=(byte)x; x>>=8;}
    }
    long Number(byte[] b,int at,int n=4) {return Get(b,at,n,little);}
    void Set(byte[] b,int at,long x,int n=4) {Put(b,at,x,n,little);}
    public static uint Sum(byte[] b,int n) {
        uint v=0;
        for(int i=0;i<n;i++) v=unchecked((v<<8)^(v+b[i]));
        return ~v;
    }
    public static byte[] Read(Stream s,long at,int n) {
        Check(at>=0 && at<=s.Length-n,"Read outside image");
        s.Position=at;
        var b=new byte[n];
        for(int i=0;i<n;) {
            int k=s.Read(b,i,n-i);
            if(k==0) throw new EndOfStreamException();
            i+=k;
        }
        return b;
    }
    public Journal(Stream s,long info) {
        file=s;
        var jib=Read(s,info,52);
        Check(Get(jib,0)==1,"Internal initialized journal required");
        Start=Get(jib,36,8);Size=Get(jib,44,8);
        Check(Start>=1536 && Start%512==0 && Size>=4096 && Size%512==0 &&
            Size<=2147483648L && Start<=s.Length-1024-Size,"Invalid journal region");
        header=Read(s,Start,512);
        little=Get(header,4)==0x78563412;
        Check(Number(header,0)==0x4a4e4c78 && Number(header,4)==0x12345678 &&
            Number(header,24,8)==Size && Number(header,40)==512,"Expected 512-byte journal header");
        long checksum=Number(header,36);
        Set(header,36,0);
        Check(Sum(header,44)==checksum,"Damaged journal header");
        Set(header,36,checksum);
        cursor=Number(header,8,8);
        Check(cursor>=512 && cursor<=Size && cursor%512==0,"Invalid journal cursor");
        if(cursor==Size) cursor=512;
        listBytes=checked((int)Number(header,32));
        Check(listBytes>=512 && listBytes<=1024*1024 && listBytes<Size-512 && listBytes%512==0,"Unsupported block list");
        max=(int)Math.Min(listBytes/16-1,Size/512-1);
    }
    long Advance(long at,int n) {return 512+(at-512+n)%(Size-512);}
    void Store(long at,byte[] b,int from,int n) {
        Check(at>=0 && at<=file.Length-n,"Write outside clone");
        file.Position=at;file.Write(b,from,n);
    }
    void Barrier(string stage) {
        var fs=file as FileStream;
        if(fs!=null) fs.Flush(true); else file.Flush();
        if(AfterBarrier!=null) AfterBarrier(stage);
    }
    void Publish(long begin,long end,string stage) {
        Set(header,8,begin,8);Set(header,16,end,8);
        Set(header,36,0);Set(header,36,Sum(header,44));
        Store(Start,header,0,512);Barrier(stage);
    }
    public bool Fits(int count) {
        return count>0 && count<=4094 && count+1<=max && listBytes+512L*count<Size-512;
    }
    public void Commit(SortedDictionary<long,byte[]> sectors) {
        Check(Number(header,8,8)==Number(header,16,8),"Journal already pending");
        Check(Fits(sectors.Count),"Transaction too large for this journal");
        int length=listBytes+512*sectors.Count;
        var buf=new byte[length];
        uint sequence=unchecked((uint)(Number(header,44)+1));
        if(sequence==0) sequence=1;
        Set(buf,0,max,2);Set(buf,2,sectors.Count+1,2);Set(buf,4,length);
        Set(buf,12,3);Set(buf,28,sequence);
        int i=0;
        foreach(var pair in sectors) {
            long offset=pair.Key;
            Check(offset%512==0 && offset>=1024 && offset<=file.Length-512 &&
                (offset<Start || offset>=Start+Size) && pair.Value.Length==512,"Invalid transaction target");
            int p=32+16*i;
            Set(buf,p,offset/512,8);Set(buf,p+8,512);Set(buf,p+12,Sum(pair.Value,512));
            pair.Value.CopyTo(buf,listBytes+512*i++);
        }
        Set(buf,8,Sum(buf,32));
        int first=(int)Math.Min(length,Size-cursor);
        Store(Start+cursor,buf,0,first);
        if(first<length) Store(Start+512,buf,first,length-first);
        Barrier("payload");
        Set(header,44,sequence);
        Publish(cursor,Advance(cursor,length),"commit");
        Apply(sectors);
    }
    // Replay is deliberately restricted to the exact sector set and expected
    // contents computed by the caller. Never replay arbitrary imported journals.
    public void Apply(SortedDictionary<long,byte[]> expected) {
        int length=listBytes+512*expected.Count;
        long end=Number(header,16,8);
        Check(Fits(expected.Count) && end==Advance(cursor,length),"Wrong journal span");
        int first=(int)Math.Min(length,Size-cursor);
        var b=new byte[length];
        Read(file,Start+cursor,first).CopyTo(b,0);
        if(first<length) Read(file,Start+512,length-first).CopyTo(b,first);
        long checksum=Number(b,8);
        Set(b,8,0);
        Check(Sum(b,32)==checksum && Number(b,0,2)==max && Number(b,2,2)==expected.Count+1 &&
            Number(b,4)==length && Number(b,12)==3 && Number(b,28)==Number(header,44),"Corrupt block list");
        int i=0;
        foreach(var pair in expected) {
            int p=32+16*i;
            var sector=new byte[512];Array.Copy(b,listBytes+512*i++,sector,0,512);
            Check(Number(b,p,8)==pair.Key/512 && Number(b,p+8)==512 && Number(b,p+12)==Sum(sector,512) &&
                pair.Value.SequenceEqual(sector),"Journal data mismatch");
        }
        foreach(var pair in expected) Store(pair.Key,pair.Value,0,512);
        Barrier("home");
        cursor=end;
        Publish(end,end,"checkpoint");
    }
}
