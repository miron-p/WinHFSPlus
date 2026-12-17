using System;
using System.IO;
using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using System.Collections.Generic;

// Synchronous read-only handle. All requests use sector-aligned offsets,
// lengths and memory, even when reading a few bytes of a catalog record.
sealed class Disk : Stream {
    [ThreadStatic] static Action checkStop;
    public static Action CheckStop {get{return checkStop;} set{checkStop=value;}}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFilePointerEx(SafeFileHandle h,long offset,out long pos,uint origin);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool ReadFile(SafeFileHandle h,IntPtr data,int length,out int read,IntPtr overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle h,uint code,IntPtr input,int inputSize,out long size,int outputSize,out int returned,IntPtr overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileSizeEx(SafeFileHandle h,out long length);

    readonly SafeFileHandle handle;
    readonly long size;
    readonly IntPtr memory,aligned;
    const int Chunk=1048576;
    public readonly int Sector;
    long pos;
    static IOException Error() {
        var e=new Win32Exception(Marshal.GetLastWin32Error());
        return new IOException(e.Message+(e.NativeErrorCode==5?" Run physical scans and mounts as administrator.":""));
    }
    public Disk(string image,int sector) : this(Path.GetFullPath(image),sector,0,false) {}
    public Disk(uint number,int sector,long expected) : this(@"\\.\PhysicalDrive"+number,sector,expected,true) {}
    Disk(string path,int sector,long expected,bool physical) {
        if(sector!=512 && sector!=4096) throw new IOException("Expected 512 or 4096 byte sectors");
        if(!physical && path.StartsWith(@"\\")) throw new IOException("Local images only");
        Sector=sector;
        // GENERIC_READ, OPEN_EXISTING. Sharing flags grant no write access to this handle.
        handle=CreateFile(path,0x80000000,physical?3u:1u,IntPtr.Zero,3,0,IntPtr.Zero);
        if(handle.IsInvalid) throw Error();
        try {
            if(physical) {
                int n;
                if(!DeviceIoControl(handle,0x7405c,IntPtr.Zero,0,out size,8,out n,IntPtr.Zero)) throw Error();
                if(n!=8 || size!=expected) throw new IOException("Disk size changed. Scan again.");
            } else if(!GetFileSizeEx(handle,out size)) throw Error();
            if(size<sector*2 || size%sector!=0) throw new IOException("Invalid sector count");
            memory=Marshal.AllocHGlobal(Chunk+65535);
            aligned=new IntPtr((memory.ToInt64()+65535)&~65535L);
        } catch { handle.Dispose(); throw; }
    }
    bool closed;
    protected override void Dispose(bool disposing) {
        if(!closed) { closed=true; handle.Dispose(); Marshal.FreeHGlobal(memory); }
        base.Dispose(disposing);
    }
    public override bool CanRead { get {return !closed;} }
    public override bool CanSeek { get {return !closed;} }
    public override bool CanWrite { get {return false;} }
    public override long Length { get {return size;} }
    public override long Position {
        get {return pos;}
        set {if(value<0 || value>size) throw new IOException("Outside disk"); pos=value;}
    }
    public override long Seek(long n,SeekOrigin origin) {
        Position=checked((origin==SeekOrigin.Begin?0:origin==SeekOrigin.Current?pos:size)+n);
        return pos;
    }
    public override void Flush() {}
    public override void SetLength(long n) {throw new NotSupportedException();}
    public override void Write(byte[] b,int at,int count) {throw new NotSupportedException();}
    public override int Read(byte[] b,int at,int count) {
        if(CheckStop!=null) CheckStop();
        if(closed) throw new ObjectDisposedException("disk");
        if(at<0 || count<0 || at>b.Length-count) throw new ArgumentOutOfRangeException();
        int skip=(int)(pos%Sector);
        int take=(int)Math.Min(size-pos,Math.Min(Chunk-skip,count));
        if(take==0) return 0;
        int bytes=((take+skip+Sector-1)/Sector)*Sector,n;
        long actual;
        if(!SetFilePointerEx(handle,pos-skip,out actual,0) ||
            !ReadFile(handle,aligned,bytes,out n,IntPtr.Zero)) throw Error();
        if(n!=bytes) throw new EndOfStreamException("Short disk read");
        Marshal.Copy(IntPtr.Add(aligned,skip),b,at,take);
        pos+=take; return take;
    }
}

sealed class Device {
    public uint Number;
    public long Size;
    public int Sector;
    public bool SystemDisk,Offline,Usb;
    public string Name,Identity;
    public static IEnumerable<Device> All() {
        using(var q=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
            "SELECT Number,UniqueId,Path,Size,LogicalSectorSize,BusType,IsBoot,IsSystem,IsOffline,FriendlyName FROM MSFT_Disk"))
        using(var results=q.Get()) foreach(ManagementObject row in results) using(row) {
            int bus=Convert.ToInt32(row["BusType"]);
            string label=bus==7?"USB":bus==17?"NVMe":bus==11?"SATA":bus==15?"VHD":"Bus "+bus;
            yield return new Device { Number=Convert.ToUInt32(row["Number"]),Size=Convert.ToInt64(row["Size"]),
                Sector=Convert.ToInt32(row["LogicalSectorSize"]),Usb=bus==7,
                Identity=String.Format("{0}/{1}/{2}/{3}",row["Number"],row["UniqueId"],row["Path"],row["Size"]),
                Name=label+" | "+row["FriendlyName"],Offline=Convert.ToBoolean(row["IsOffline"]),
                SystemDisk=row["IsSystem"]==null || row["IsBoot"]==null ||
                    Convert.ToBoolean(row["IsBoot"]) || Convert.ToBoolean(row["IsSystem"]) };
        }
    }
    public Dictionary<long,string> WindowsLetters() {
        var letters=new Dictionary<long,string>();
        try {
            using(var q=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
                "SELECT DriveLetter,Offset FROM MSFT_Partition WHERE DiskNumber="+Number))
            using(var rows=q.Get()) foreach(ManagementObject row in rows) using(row) {
                if(row["DriveLetter"]==null) continue;
                char letter=Convert.ToChar(row["DriveLetter"]);
                if(letter>='A' && letter<='Z') letters[Convert.ToInt64(row["Offset"])]=letter+@":\";
            }
        } catch(ManagementException) {} catch(UnauthorizedAccessException) {} catch(FormatException) {}
        return letters;
    }
    public Disk Open() {
        if(SystemDisk || Offline || Size==0) throw new IOException("System, offline or empty disk skipped");
        return new Disk(Number,Sector,Size);
    }
}


