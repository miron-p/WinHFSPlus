using System;
using System.IO;
using System.Linq;
using Fsp;

static class Commands {
    static void Inspect(Disk disk,string command) {
        var parts=Partition.Map(disk,disk.Sector);
        if(parts.Count==0) Console.WriteLine("  No supported HFS+ signatures.");
        foreach(var p in parts) {
            if(p.Format!="HFS+") {
                Console.WriteLine("  {0} partition {1} | {2} | {3:N2} GiB | {4}",p.Scheme,p.Number,p.Format,p.Length/1073741824.0,
                    p.Native?"Windows-managed":"Not mounted by WinHFS+");
                continue;
            }
            Console.Write("  {0} partition {1} | HFS+ | {2:N2} GiB",p.Scheme,p.Number,p.Length/1073741824.0);
            try {
                var volume=p.Load(disk);
                Console.WriteLine(" | {0} | {1}",volume.Root.Name,volume.Journaled?"journaled":"non-journaled");
                Console.WriteLine("    .\\WinHFSPlus-CLI.exe {0} {1} M:",command,p.Number);
            } catch(Exception e) {Console.WriteLine(" | blocked: "+e.Message);}
        }
    }
    static void Select(Disk disk,int index,string letter) {
        var part=Partition.Find(disk,disk.Sector).SingleOrDefault(p=>p.Number==index);
        if(part==null) throw new IOException("HFS+ partition not found. Scan again.");
        var v=part.Load(disk);
        Console.WriteLine("{0} partition {1} | {2} | read-only",part.Scheme,index,v.Root.Name);
        Mount(v,letter);
    }
    public static void Mount(Volume volume,string letter) {
        if(letter=="folder") {
            letter=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WinHFSPlus-Mount");
            if(Directory.Exists(letter) || File.Exists(letter)) throw new IOException("Mount path already exists: "+letter);
        } else {
        if(!System.Text.RegularExpressions.Regex.IsMatch(letter,@"^[A-Za-z]:\z"))
            throw new ArgumentException("Specify a free letter such as M:");
        letter=letter.ToUpperInvariant();
        if(DriveInfo.GetDrives().Any(x=>x.Name.StartsWith(letter,StringComparison.OrdinalIgnoreCase)))
            throw new IOException("Drive letter is in use.");
        }
        using(var host=new FileSystemHost(new WinHfs(volume))) {
            bool global=letter.Length==2 && new System.Security.Principal.WindowsPrincipal(
                System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(
                System.Security.Principal.WindowsBuiltInRole.Administrator);
            int status=host.Mount(global ? @"\\.\"+letter : letter);
            if(status<0) throw new IOException("WinFsp mount failed 0x"+status.ToString("X8"));
            Console.WriteLine("Mounted read-only on "+letter+" | Press Enter to unmount.");
            Console.ReadLine();
        }
    }
    public static int Run(string[] a) {
        if(a[0]=="scan" && (a.Length==1 || (a.Length==2 && a[1]=="--usb"))) {
            int seen=0,errors=0;
            foreach(var d in Device.All()) {
                if(a.Length==2 && !d.Usb) continue;
                seen++;
                Console.WriteLine("Disk {0} | {1} | {2:N2} GiB | sector {3}",d.Number,d.Name,d.Size/1073741824.0,d.Sector);
                if(d.SystemDisk || d.Offline || d.Size==0) {Console.WriteLine("  Skipped (system, offline or empty)."); continue;}
                try { using(var disk=d.Open()) Inspect(disk,"mount-disk "+d.Number); }
                catch(Exception e) { Console.WriteLine("  "+e.Message); errors++; }
            }
            if(seen==0) Console.WriteLine(a.Length==2?"No USB disks detected.":"No disks detected.");
            return errors==0?0:1;
        }
        if(a[0]=="mount-disk" && a.Length==4) {
            uint id=uint.Parse(a[1]);
            var d=Device.All().SingleOrDefault(item=>item.Number==id);
            if(d==null) throw new IOException("Disk not found. Scan again.");
            Console.WriteLine("Disk {0} | {1}",id,d.Name);
            using(var disk=d.Open()) Select(disk,int.Parse(a[2]),a[3]);
            return 0;
        }
        if(a[0]=="scan-image" && (a.Length==2 || a.Length==3)) {
            int sector=a.Length==3?int.Parse(a[2]):512;
            using(var disk=new Disk(a[1],sector))
                Inspect(disk,"mount-partition \""+a[1]+"\" "+sector);
            return 0;
        }
        if(a[0]=="mount-partition" && a.Length==5) {
            using(var disk=new Disk(a[1],int.Parse(a[2]))) Select(disk,int.Parse(a[3]),a[4]);
            return 0;
        }
        throw new ArgumentException("Usage: WinHFSPlus-CLI scan [--usb] | mount-disk DISK PARTITION M: | scan-image IMAGE [SECTOR] | mount-partition IMAGE SECTOR PARTITION M:");
    }
}


