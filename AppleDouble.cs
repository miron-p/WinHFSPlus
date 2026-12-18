using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;

// AppleDouble v2 with Apple's ATTR extension. Keep the companion file
// separate so the destination filesystem need not implement named streams.
sealed partial class Volume {
    static void BE(byte[] b,int at,long v,int n=4) {
        for(int i=n-1;i>=0;i--) {b[at+i]=(byte)v;v>>=8;}
    }
    void CopyFork(Entry fork,Stream output) {
        for(long pos=0;pos<fork.Size;) {
            var bytes=Read(fork,pos,(int)Math.Min(1048576,fork.Size-pos));
            output.Write(bytes,0,bytes.Length);pos+=bytes.Length;
        }
    }
    public void MacCopy(Entry e,string dest) {
        Require(e!=null && !e.Directory && !e.Unsupported,"Select a readable regular file");
        dest=Path.GetFullPath(dest);
        Require(!dest.StartsWith(@"\\") && dest.IndexOf(':',2)<0,"Local destination filename required");
        string companion=Path.Combine(Path.GetDirectoryName(dest),"._"+Path.GetFileName(dest));
        Require(!File.Exists(dest) && !File.Exists(companion),"Destination or companion exists");
        var map=Streams(e);
        // AppleDouble accompanies an expanded data fork. Reattaching compressed
        // backing storage could make a restored copy internally inconsistent.
        if(e.Content.Packed!=null) {
            map=new Dictionary<string,Entry>(map,StringComparer.Ordinal);
            map.Remove("com.apple.decmpfs");
            if((e.Content.Codec&1)==0) map.Remove(Resource);
        }
        if(map.Count==0) {Export(this,e,dest);return;}
        Require(!map.Values.Any(x=>x.Unsupported),"Unresolved metadata");
        Entry finder,resource;
        map.TryGetValue(Finder,out finder);map.TryGetValue(Resource,out resource);
        var attrs=map.Values.Where(x=>x.Name!=Finder && x.Name!=Resource).OrderBy(x=>x.Name,StringComparer.Ordinal).ToList();
        var header=new byte[65536];
        BE(header,0,0x00051607);BE(header,4,0x00020000);
        Encoding.ASCII.GetBytes("Mac OS X        ").CopyTo(header,8);
        BE(header,24,2,2);BE(header,26,9);BE(header,30,50);BE(header,38,2);
        if(finder!=null) Read(finder,0,32).CopyTo(header,50);
        int start=attrs.Count==0?82:120;
        long length=0;
        var positions=new List<int>();
        foreach(var f in attrs) {
            var bytes=Encoding.UTF8.GetBytes(f.Name);
            int width=(11+bytes.Length+1+3)&~3;
            Require(bytes.Length<128 && !bytes.Contains((byte)0) && start+width<=header.Length,"AppleDouble name or entry limit");
            positions.Add(start);
            BE(header,start+4,f.Size);header[start+10]=(byte)(bytes.Length+1);
            bytes.CopyTo(header,start+11);length+=f.Size;start+=width;
        }
        long end=start+length;
        Require(end<=16777216 && (resource==null || resource.Size<=uint.MaxValue-end),"AppleDouble size limit exceeded");
        BE(header,34,end-50);BE(header,42,end);BE(header,46,resource==null?0:resource.Size);
        if(attrs.Count>0) {
            BE(header,84,0x41545452);BE(header,92,end);BE(header,96,start);
            BE(header,100,length);BE(header,118,attrs.Count,2);
            long pos=start;
            for(int i=0;i<attrs.Count;i++) {BE(header,positions[i],pos);pos+=attrs[i].Size;}
        }
        using(var file=new FileStream(dest,FileMode.CreateNew,FileAccess.Write))
        using(var meta=new FileStream(companion,FileMode.CreateNew,FileAccess.Write)) {
            CopyFork(e,file);meta.Write(header,0,start);
            foreach(var attr in attrs) CopyFork(attr,meta);
            if(resource!=null) CopyFork(resource,meta);
        }
        Console.WriteLine("Keep the file together with "+companion);
    }
}
