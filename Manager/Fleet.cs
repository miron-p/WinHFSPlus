using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Fsp;

// All state changes run on one worker at a time. The UI only renders between jobs.
sealed class Source {
    public string Key, Caption;
    public Func<Disk> Open;
    public Func<Dictionary<long,string>> Letters;
    public bool Usb;
    public uint Number;
    public long Capacity;
    public static IEnumerable<Source> Physical() {
        foreach(Device d in Device.All()) {
            if(d.SystemDisk || d.Offline || d.Size<=0) continue;
            yield return new Source {Key=d.Identity,Caption="Disk "+d.Number+"  ·  "+d.Name.Replace(" | ","  ·  "),
                Number=d.Number, Capacity=d.Size, Usb=d.Usb, Open=d.Open, Letters=d.WindowsLetters};
        }
    }
}

sealed class Item : IDisposable {
    public Source Source;
    public int Index;
    public long Start,Size;
    public uint Created;
    public string Name,Error,Target;
    public bool Journaled,Native;
    public string Format;
    public bool Supported {get{return Format=="HFS+";}}
    WinHfs reader;
    public Volume RecoverySource {
        get {
            if(!Mounted || Writable) throw new InvalidOperationException("Select a mounted read-only HFS+ volume.");
            return reader.ReadOnlyView;
        }
    }
    public string PreferenceId;
    public bool HideMacFiles=true;
#if CHECK_UI
    static readonly string Settings=@"HKEY_CURRENT_USER\Software\WinHFSPlus\Test-"+Guid.NewGuid().ToString("N");
    public static void ClearTestSettings() {
        Microsoft.Win32.Registry.CurrentUser.DeleteSubKey(Settings.Substring(@"HKEY_CURRENT_USER\".Length),false);
    }
#else
    const string Settings=@"HKEY_CURRENT_USER\Software\WinHFSPlus\Visibility";
#endif
    public void LoadPreference(Volume v) {
        PreferenceId=v.VolumeId+"-"+Start.ToString("X")+"-"+Created.ToString("X");
        try {HideMacFiles=!Object.Equals(Microsoft.Win32.Registry.GetValue(Settings,PreferenceId,1),0);}
        catch(System.Security.SecurityException) {HideMacFiles=true;}
        catch(UnauthorizedAccessException) {HideMacFiles=true;}
        catch(IOException) {HideMacFiles=true;}
    }
    public void SetHidden(bool hide) {
        Microsoft.Win32.Registry.SetValue(Settings,PreferenceId,hide?1:0,Microsoft.Win32.RegistryValueKind.DWord);
        HideMacFiles=hide;
        if(reader!=null) reader.HideMacFiles=hide;
    }
    public bool Image,Writable;
    FileStream imageFile;
    public void OpenImage(string source,string destination) {
        Image=true; Writable=destination!=null;
        if(new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent())
            .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
            throw new IOException("Open images in a non-elevated manager.");
        source=Lab.Local(source);
        if(Writable) destination=Lab.Local(destination);
        Format="HFS+";
        Source=new Source {Key="image:"+Guid.NewGuid(),Caption=Path.GetFileName(destination??source)};
        var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        try {
            Volume volume;
            if(Writable) {
                new TreeEditor(input);
                imageFile=new FileStream(destination,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
                input.Position=0;input.CopyTo(imageFile);imageFile.Flush(true);
                var editor=new TreeEditor(imageFile);
                volume=editor.View;reader=new TreeHost(editor);
            } else {
                imageFile=input;input=null;
                volume=new Volume(imageFile,0,imageFile.Length,true);
                reader=new WinHfs(volume);
            }
            Name=volume.Root.Name;Size=volume.Capacity;Created=volume.Root.Created;Journaled=volume.Journaled;
            LoadPreference(volume); reader.HideMacFiles=HideMacFiles;
            string letter=FreeLetter();
            host=new FileSystemHost(reader);
            if(host.Mount(letter,null,true)<0) throw new IOException("WinFsp image mount failed.");
            Target=letter+"\\";
        } catch {
            if(host!=null) host.Dispose();
            host=null;
            if(imageFile!=null) imageFile.Dispose();
            throw;
        } finally {if(input!=null) input.Dispose();}
    }
    Disk disk;
    FileSystemHost host;
    public bool Mounted {get{return host!=null;}}
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern uint GetLogicalDrives();
    static string FreeLetter() {
        uint used=GetLogicalDrives();
        if(used==0) throw new IOException("Cannot check available drive letters.");
        foreach(char c in "MNOPQRSTUVWXYZLKJIHGFED")
            if((used&(1u<<(c-'A')))==0) return c+":";
        throw new IOException("No free drive letter. Use folder mounts.");
    }
    public void Mount(bool folder) {
        if(!Supported) throw new NotSupportedException("WinHFS+ only mounts HFS+");
        if(Mounted || Error!=null) return;
        var d=Source.Open();
        FileSystemHost h=null;
        try {
            var p=Partition.Find(d,d.Sector).SingleOrDefault(x=>x.Number==Index && x.Start==Start && x.Length==Size);
            if(p==null) throw new IOException("Partition changed. Scan again.");
            var v=p.Load(d);
            if(!PreferenceId.StartsWith(v.VolumeId+"-",StringComparison.Ordinal) || v.Root.Name!=Name || v.Root.Created!=Created || v.Journaled!=Journaled)
                throw new IOException("Volume changed. Scan again.");
            string mount=folder ? Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WinHFSPlus-"+Guid.NewGuid().ToString("N").Substring(0,8)) : FreeLetter();
            h=new FileSystemHost(reader=new WinHfs(v){HideMacFiles=HideMacFiles});
            // Elevated DOS drive mappings are isolated from the normal Explorer
            // token. Ask WinFsp to register the letter with Windows Mount Manager.
            bool global=!folder && new System.Security.Principal.WindowsPrincipal(
                System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(
                System.Security.Principal.WindowsBuiltInRole.Administrator);
            int result=h.Mount(global ? @"\\.\"+mount : mount);
            if(result<0 && global) {
                h.Dispose();
                h=new FileSystemHost(reader=new WinHfs(v){HideMacFiles=HideMacFiles});
                mount=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"WinHFSPlus-"+Guid.NewGuid().ToString("N").Substring(0,8));
                folder=true;
                result=h.Mount(mount);
            }
            if(result<0) throw new IOException("WinFsp mount failed (0x"+result.ToString("X8")+"). Check WinFsp and the mount location.");
            disk=d; host=h; Target=folder?mount:mount+"\\";
        } catch {
            if(h!=null) h.Dispose();
            d.Dispose(); throw;
        }
    }
    public void Dispose() {
        if(host==null) return;
        host.Dispose(); host=null;
        reader=null;Target=null;
        if(Image) {
            using(var f=imageFile) {
                imageFile=null;
                if(Writable) {f.Flush(true);new TreeEditor(f);}
            }
        } else {disk.Dispose();disk=null;}
    }
}

sealed class Fleet : IDisposable {
    public readonly List<Item> Items=new List<Item>();
    readonly Func<IEnumerable<Source>> inventory;
    HashSet<string> previous;
    public bool Automatic,UsbOnly=true,Folder;
    public bool Changed;
    public Action<string> Progress;
    public Fleet(Func<IEnumerable<Source>> get) {inventory=get;}
    public void Enable() {
        // Only remember IDs. Do not open or mount disks already attached.
        previous=new HashSet<string>(inventory().Select(x=>x.Key));
        Automatic=true;
    }
    public void Disable() {Automatic=false;previous=null;}
    void ReadLetters(Source src) {
        if(src.Letters==null) return;
        var native=Items.Where(x=>x.Native && x.Source.Key==src.Key).ToList();
        if(native.Count==0) return;
        var letters=src.Letters();
        foreach(var item in native) {
            string target; letters.TryGetValue(item.Start,out target);
            if(target!=item.Target) {item.Target=target;Changed=true;}
        }
    }
    public void Inspect(Source src,bool auto) {
        if(Items.Any(x=>x.Source.Key==src.Key && x.Mounted)) {ReadLetters(src);return;}
        Items.RemoveAll(x=>x.Source.Key==src.Key);
        Changed=true;
        try {
            if(Progress!=null) Progress("Checking partition map  ·  "+src.Caption);
            using(var disk=src.Open()) {
                foreach(var p in Partition.Map(disk,disk.Sector)) {
                    if(Progress!=null) Progress("Checking partition "+p.Number+"  ·  "+p.Format);
                    var item=new Item { Source=src,Index=p.Number,Start=p.Start,Size=p.Length,Name="HFS+ partition "+p.Number };
                    item.Format=p.Format; item.Native=p.Native;
                    Items.Add(item);
                    if(!item.Supported) { item.Name=p.Format+" partition"; continue; }
                    try {
                        var v=p.Load(disk);
                        item.LoadPreference(v);
                        item.Name=v.Root.Name; item.Created=v.Root.Created; item.Journaled=v.Journaled;
                    } catch(OperationCanceledException) {throw;} catch(Exception e) { item.Error=e.GetBaseException().Message; }
                }
            }
        } catch(OperationCanceledException) {
            Items.RemoveAll(x=>x.Source.Key==src.Key && !x.Mounted);
            throw;
        } catch(Exception e) {
            Items.Add(new Item {Source=src,Name="Cannot scan disk",Error=e.GetBaseException().Message});
            return;
        }
        ReadLetters(src);
        if(auto) foreach(var item in Items.Where(x=>x.Source.Key==src.Key && x.Supported && x.Error==null)) {
            try { item.Mount(Folder); }
            catch(OperationCanceledException) {throw;}
            catch(Exception e) { item.Error=e.GetBaseException().Message; }
        }
    }
    public void Refresh(bool manual,bool justUsb=false) {
        if(Progress!=null) Progress("Checking connected devices");
        if(!manual && !Automatic && !Items.Any(x=>!x.Image)) return;
        var devices=inventory().ToList();
        if(Disk.CheckStop!=null) Disk.CheckStop();
        var now=new HashSet<string>(devices.Select(x=>x.Key));
        foreach(var old in Items.Where(x=>!x.Image && !now.Contains(x.Source.Key)).ToList()) {
            old.Dispose(); Items.Remove(old); Changed=true;
        }
        foreach(var src in devices) {
            if(justUsb && !src.Usb) continue;
            bool arrived=Automatic && !previous.Contains(src.Key) && (!UsbOnly || src.Usb);
            if(manual || arrived) Inspect(src,arrived && !manual);
            else if(Items.Any(x=>x.Source.Key==src.Key && x.Native && x.Target==null)) ReadLetters(src);
        }
        if(Automatic) previous=now;
        if(manual) Changed=true;
    }
    public void Dispose() {
        Disable();
        Exception error=null;
        foreach(var i in Items) try {i.Dispose();} catch(Exception e) {error=e;}
        if(error!=null) throw new IOException("Unmount verification failed. Keep the original image. "+error.Message,error);
    }
}
