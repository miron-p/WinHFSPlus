using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Globalization;

sealed partial class Volume {
    Entry privateFiles;

    // TN1150. Keep the visible catalog ID distinct from the hidden content ID.
    void ResolveLinks(IEnumerable<Entry> entries) {
        Entry[] files=null;
        foreach(var e in entries) {
            if(e.LinkRef==0 || e.Parent==(privateFiles==null?0:privateFiles.Id)) continue;
            e.UnsupportedReason="Unresolved Mac hard link";
            if(privateFiles==null || (e.Created!=privateFiles.Created && e.Created!=Root.Created)) continue;
            try {
                if(files==null) files=Listing(privateFiles);
                string name="iNode"+e.LinkRef.ToString(CultureInfo.InvariantCulture);
                int lo=0,hi=files.Length;
                while(lo<hi) {
                    int mid=(lo+hi)/2;
                    if(StringComparer.OrdinalIgnoreCase.Compare(files[mid].Name,name)<0) lo=mid+1;
                    else hi=mid;
                }
                if(lo==files.Length) continue;
                Entry f=files[lo];
                if(f.CatalogName!=name || f.Directory || f.Unsupported || f.LinkRef!=0 || f.Parent!=privateFiles.Id) continue;
                e.Inode=f;e.Size=f.Size;e.Mapped=f.Mapped;
                e.Created=f.Created;e.Modified=f.Modified;e.Invisible|=f.Invisible;
                e.Unsupported=false;e.UnsupportedReason=null;
            } catch(IOException) {e.UnsupportedReason="Cannot read Mac hard link metadata";}
              catch(InvalidDataException) {e.UnsupportedReason="Invalid Mac hard link metadata";}
        }
    }

    const int Unit=65536;
    void PrepareCompression(Entry e) {
        try {
            var streams=Streams(e);
            Entry attr;
            Require(e.Size==0,"Unexpected compressed data fork");
            Require(streams.TryGetValue("com.apple.decmpfs",out attr),"Missing compression header");
            byte[] h=Read(attr,0,16);
            Require(BitConverter.ToUInt32(h,0)==0x636d7066,"Invalid compression magic");
            uint type=BitConverter.ToUInt32(h,4);
            long length=BitConverter.ToInt64(h,8);
            Require(length>0 && length<=((long)1<<48),"Invalid expanded size");
            e.Codec=type;
            Require(type==3 || type==4 || type==7 || type==8 || type==9 || type==10,"Unsupported decmpfs type "+type);
            Entry packed=attr;
            if((type&1)!=0) {
                Require(length<=Unit && attr.Size>16 && attr.Size<=Unit+17,"Invalid inline data");
            } else {
                Require(streams.TryGetValue(Resource,out packed) && !packed.Unsupported,"Missing compression resource");
                long blocks=(length+Unit-1)/Unit;
                if(type==4) {
                    e.Table=4L+U32(Read(packed,0,4),0);
                    e.PayloadEnd=e.Table+U32(Read(packed,e.Table-4,4),0);
                    Require(e.Table>=20 && e.Table+4+8*blocks<=e.PayloadEnd && e.PayloadEnd<=packed.Size &&
                        BitConverter.ToUInt32(Read(packed,e.Table,4),0)==blocks,"Invalid zlib table");
                } else {
                    Require(BitConverter.ToUInt32(Read(packed,0,4),0)==4*(blocks+1) &&
                        4*(blocks+1)<packed.Size,"Invalid compression offsets");
                }
            }
            e.Size=length;e.Packed=packed;
        } catch(Exception ex) {
            if(!(ex is IOException || ex is InvalidDataException || ex is NotSupportedException || ex is ArgumentException)) throw;
            e.Unsupported=true;e.UnsupportedReason="Mac compression: "+ex.Message;
        }
    }
    void Expand(Entry e,long offset,byte[] buffer,int count) {
        long blocks=(e.Size+Unit-1)/Unit;
        for(int at=0;at<count;) {
            long block=offset/Unit;
            int length=(int)Math.Min(Unit,e.Size-block*Unit);
            long start=16,size=e.Packed.Size-16;
            if(e.Codec==4) {
                var range=Read(e.Packed,e.Table+4+8*block,8);
                start=e.Table+BitConverter.ToUInt32(range,0);
                size=BitConverter.ToUInt32(range,4);
                Require(start>=e.Table+4+blocks*8 && start+size<=e.PayloadEnd,
                    "Block outside zlib payload");
            } else if((e.Codec&1)==0) {
                var range=Read(e.Packed,4*block,8);
                start=BitConverter.ToUInt32(range,0);
                size=BitConverter.ToUInt32(range,4)-start;
                Require(start>=4*(blocks+1),"Block overlaps offset table");
            }
            Require(size>0 && size<=Unit+1,"Bad compression block size");
            byte[] raw=Decode(e.Codec,Read(e.Packed,start,(int)size),length);
            int skip=(int)(offset%Unit),take=Math.Min(count-at,length-skip);
            Buffer.BlockCopy(raw,skip,buffer,at,take);
            at+=take;offset+=take;
        }
    }
    internal static byte[] Decode(uint type,byte[] data,int length) {
        Require(length>0 && length<=Unit && data.Length>0,"Invalid compressed input");
        var result=new byte[length];
        if((type<=4 && (data[0]&15)==15) || ((type==7 || type==8) && data[0]==6) ||
            ((type==9 || type==10) && data[0]==0xcc)) {
            Require(data.Length==length+1,"Wrong stored block size");
            Buffer.BlockCopy(data,1,result,0,length);
        } else if(type==3 || type==4) {
            Require(data.Length>=8 && data[0]==120 && U16(data,0)%31==0 && (data[1]&32)==0,"Invalid zlib header");
            using(var z=new DeflateStream(new MemoryStream(data,2,data.Length-6,false),CompressionMode.Decompress)) {
                for(int pos=0;pos<length;) {
                    int n=z.Read(result,pos,length-pos);
                    Require(n>0,"Short zlib block");pos+=n;
                }
                Require(z.ReadByte()==-1,"Oversized zlib output");
            }
            uint a=1,b=0;
            foreach(byte x in result) {a=(a+x)%65521;b=(b+a)%65521;}
            Require((b<<16|a)==U32(data,data.Length-4),"Bad zlib checksum");
        } else if(type==7 || type==8) Lzvn(data,result);
        else throw new InvalidDataException("Unknown stored block");
        return result;
    }

    // LZVN instruction stream. Distances can overlap the output being produced.
    static void Lzvn(byte[] src,byte[] dst) {
        int p=0,q=0,distance=0;
        while(p<src.Length) {
            int op=src[p++],literal=0,match=0;
            if(op==6) {
                Require(p+7==src.Length && q==dst.Length,"Bad LZVN terminator");return;
            }
            if(op==14 || op==22) continue;
            if(op>=224) {
                int n=op&15;
                if(n==0) {Require(p<src.Length,"Short LZVN length");n=16+src[p++];}
                if(op<240) literal=n;else match=n;
            } else if(op>=160 && op<192) {
                Require(p+2<=src.Length,"Short LZVN medium distance");
                int word=src[p]+256*src[p+1];p+=2;
                literal=op>>3&3;match=3+4*(op&7)+(word&3);distance=word>>2;
            } else {
                Require((op<112 || op>=128) && op<208,"Reserved LZVN opcode");
                literal=op>>6;match=3+(op>>3&7);
                int kind=op&7;
                if(kind==6) Require(op>=64,"Invalid LZVN repeat");
                else if(kind==7) {
                    Require(p+2<=src.Length,"Short LZVN distance");
                    distance=src[p]+256*src[p+1];p+=2;
                } else {
                    Require(p<src.Length,"Missing LZVN distance");
                    distance=kind*256+src[p++];
                }
            }
            Require(p+literal<=src.Length && q+literal+match<=dst.Length,"LZVN bounds");
            Buffer.BlockCopy(src,p,dst,q,literal);p+=literal;q+=literal;
            if(match>0) Require(distance>0 && distance<=q,"Bad LZVN reference");
            while(match-->0) {dst[q]=dst[q-distance];q++;}
        }
        throw new InvalidDataException("Missing LZVN terminator");
    }
}
