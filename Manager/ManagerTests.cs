#if CHECK_UI
using System;
using System.IO;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;
static class ManagerTests {
    static void Check(bool ok,string s) {if(!ok) throw new Exception(s);}
    static void Preview(Fleet f,string name) {
        using(var form=new Manager(f,true)) {
            form.Opacity=0; form.ShowInTaskbar=false; form.Show(); Application.DoEvents();
                if(name=="mounted") form.CheckTray();
            using(var bmp=new Bitmap(form.Width,form.Height)) {
                form.DrawToBitmap(bmp,new Rectangle(Point.Empty,form.Size));
                bmp.Save(name+".png",System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
    public static int Run() {
        try {
            var attached=new List<Source>();
            int opened=0;
            attached.Add(new Source { Key="existing",Usb=true,Open=delegate {opened++;throw new Exception("Unexpected access");}});
            using(var f=new Fleet(delegate {return attached;})) {
                Preview(f,"empty");
                f.Enable();f.Refresh(false);
                var other=new Source {Key="new-internal",Usb=false,Open=delegate {opened++;throw new Exception("USB filter missed");}};
                attached.Add(other);f.Refresh(false);
                Check(opened==0 && f.Items.Count==0,"baseline or filter");
                var arrival=new Source {Key="new-usb",Usb=true,Caption="Test USB",Open=delegate {return new Disk(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"demo-mixed.img"),4096);}};
                attached.Add(arrival);f.Refresh(false);
                Check(f.Items.Count==3,"discovery");
                Check(f.Items[1].Format=="exFAT" && f.Items[1].Native && !f.Items[1].Mounted,"exFAT ownership");
                Check(f.Items[2].Mounted && f.Items[2].Target!=f.Items[0].Target,"second HFS+");
                var item=f.Items[0];
                Check(item.Mounted,"auto mount "+item.Error);
                Preview(f,"mounted");
                var path=Path.Combine(item.Target,"Docs","Caf\u00e9.txt");
                var b=File.ReadAllBytes(path);
                Check(b.Length==517 && System.Text.Encoding.ASCII.GetString(b,511,6)=="!hello","read");
                bool denied=false;
                try {using(var w=File.Open(path,FileMode.Open,FileAccess.Write,FileShare.ReadWrite)){}}
                catch(UnauthorizedAccessException){denied=true;}
                catch(IOException){denied=true;}
                Check(denied,"write access");
                var root=item.Target;item.Dispose();f.Refresh(false);
                Check(!item.Mounted && !Directory.Exists(root) && f.Items[2].Mounted,"independent manual unmount");
                arrival.Letters=delegate {return new Dictionary<long,string> {{80*4096,@"E:\"}};};
                f.Refresh(false);
                Check(f.Items[1].Target==@"E:\" && !f.Items[1].Mounted,"native letter mapping");
                f.Folder=true;item.Mount(true);
                Check(File.Exists(Path.Combine(item.Target,"Docs","Caf\u00e9.txt")),"folder mount");
                root=item.Target;attached.Remove(arrival);f.Refresh(false);
                Check(f.Items.Count==0 && !Directory.Exists(root),"removal");
                f.Disable();attached.Add(arrival);f.Refresh(false);
                Check(f.Items.Count==0 && opened==0,"disable");
                Console.WriteLine("PASS: tray close / restore, mixed volumes, Windows letter, baseline, USB filter, arrival, read, write denial, manual unmount, folder, removal, disable");
            }
            return 0;
        } catch(Exception e) {Console.WriteLine(e);return 1;}
    }
}
#endif
