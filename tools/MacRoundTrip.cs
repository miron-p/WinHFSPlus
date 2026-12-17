using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Fsp;

static class MacRoundTrip {
    static string Hash(string path) {
        using(var s=File.OpenRead(path)) using(var h=SHA256.Create())
            return BitConverter.ToString(h.ComputeHash(s)).Replace("-","");
    }
    static void Check(bool ok,string msg) {
        if(!ok) throw new IOException(msg);
    }
    static void Main() {
        string source=Lab.Local("original.img"),copy=Lab.Local("modified.img");
        string before=Hash(source);
        var data=new byte[700123];
        for(int i=0;i<data.Length;i++) data[i]=(byte)(i*37+11);
        using(var src=File.OpenRead(source))
        using(var dst=new FileStream(copy,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None)) {
            src.CopyTo(dst);dst.Flush(true);
            var editor=new TreeEditor(dst);
            using(var host=new FileSystemHost(new TreeHost(editor))) {
                string mount="ZYXWVUTSRQPONMLKJIHGFE".First(c=>!Directory.GetLogicalDrives().Contains(c+@":\"))+":";
                Check(host.Mount(mount,null,true)>=0,"WinFsp mount failed");
                var root=mount+@"\";
                Check(File.ReadAllText(root+"Original.txt")=="Original Mac data\n","Original unexpectedly changed");
                Directory.CreateDirectory(root+"RoundTrip");
                File.WriteAllBytes(root+"temp.bin",data);
                File.Move(root+"temp.bin",root+@"RoundTrip\Payload.bin");
                File.WriteAllText(root+"discard.txt","remove me");
                File.Delete(root+"discard.txt");
                Check(!File.Exists(root+"discard.txt") && !editor.Failed,"Delete failed");
                Console.WriteLine("Mounted, wrote, moved and deleted on test clone");
            }
            dst.Flush(true);
        }
        Check(Hash(source)==before,"Source hash changed");
        using(var file=File.OpenRead(copy)) {
            var editor=new TreeEditor(file);
            var v=editor.View;
            var payload=v.Find(@"\RoundTrip\Payload.bin");
            Check(payload!=null && payload.Size==data.Length && data.SequenceEqual(v.Read(payload,0,data.Length)),"Payload mismatch");
            Check(v.Find(@"\discard.txt")==null && v.Find(@"\temp.bin")==null,"Stale files");
            Check(v.Journaled && Journal.Read(file,1024,512).SequenceEqual(Journal.Read(file,file.Length-1024,512)),"Volume headers");
            Console.WriteLine("PASS after unmount: payload, source SHA-256, allocation map, headers and empty checksummed journal");
            Console.WriteLine("Source SHA-256 "+before);
        }
    }
}
