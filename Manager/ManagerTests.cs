#if CHECK_UI
using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;
static class ManagerTests {
    static void Check(bool ok,string s) {if(!ok) throw new Exception(s);}
    static void Preview(Fleet f,string name) {
        using(var form=new Manager(f,true)) {
            form.Opacity=0; form.ShowInTaskbar=false; form.Show(); Application.DoEvents();
            if(name=="mounted") {
                form.CheckTray();
                using(var window=form.RecoveryDialog(f.Items[0])) {
                    window.Opacity=0;window.ShowInTaskbar=false;window.Show();Application.DoEvents();
                    using(var image=new Bitmap(window.Width,window.Height)) {
                        window.DrawToBitmap(image,new Rectangle(Point.Empty,window.Size));
                        image.Save("copy.png",System.Drawing.Imaging.ImageFormat.Png);
                    }
                }
            }
            using(var bmp=new Bitmap(form.Width,form.Height)) {
                form.DrawToBitmap(bmp,new Rectangle(Point.Empty,form.Size));
                bmp.Save(name+".png",System.Drawing.Imaging.ImageFormat.Png);
            }
        }
    }
    // The test runner pumps DoEvents instead of Application.Run. Install the
    // normal UI context for every async click, including after a nested pump.
    static void Click(Button button) {
        Check(button.Visible && button.Enabled,"Button unavailable: "+button.Text);
        System.Threading.SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        button.PerformClick();
    }
    static void CheckImages(string source) {
        string copy=Path.GetFullPath("test-"+Guid.NewGuid().ToString("N")+".img");
        using(var fleet=new Fleet(delegate {throw new Exception("Unexpected disk scan");})) {
            var a=new Item();
            fleet.Items.Add(a);
            a.OpenImage(source,copy);
            Check(a.HideMacFiles && a.Writable,"default visibility");
            Directory.CreateDirectory(a.Target+".Spotlight-V100");
            File.WriteAllText(a.Target+".DS_Store","hidden");
            File.WriteAllText(a.Target+"Visible.txt","kept");
            Check(Directory.GetFileSystemEntries(a.Target,".*").Length==0,"hidden entries");
            Preview(fleet,"image");
            a.SetHidden(false);
            Check(Directory.GetDirectories(a.Target).Length>0 && Array.Exists(Directory.GetFiles(a.Target),p=>p.EndsWith(".DS_Store")),"visibility update");
            a.Dispose();
            var b=new Item();
            fleet.Items.Add(b);
            b.OpenImage(copy,null);
            Check(!b.HideMacFiles && !b.Writable && Array.Exists(Directory.GetDirectories(b.Target),p=>p.EndsWith(".Spotlight-V100")),"saved after remount");
            Check(File.ReadAllText(b.Target+"Visible.txt")=="kept","persisted data");
            b.SetHidden(true);
            using(var owner=new Manager(fleet,true))
            using(var job=owner.RecoveryDialog(b)) {
                job.Opacity=0;job.ShowInTaskbar=false;job.Show();Application.DoEvents();
                var dest=Directory.CreateDirectory(Path.GetFullPath("dialog-"+Guid.NewGuid().ToString("N")));
                var inputs=job.Controls.OfType<TextBox>().ToArray();
                inputs[1].Text=dest.FullName;
                job.Controls.OfType<CheckBox>().Single(x=>x.Text.StartsWith("Estimate totals")).Checked=true;
                job.Controls.OfType<ComboBox>().Single(x=>x.Items.Count==2).SelectedIndex=1;
                var start=job.Controls.OfType<Button>().Single(x=>x.Text=="Copy and verify");
                Click(start);
                var clock=System.Diagnostics.Stopwatch.StartNew();
                while(!start.Enabled && clock.ElapsedMilliseconds<20000) {Application.DoEvents();System.Threading.Thread.Sleep(20);}
                Check(start.Enabled && Directory.GetFiles(dest.FullName,"Visible.txt",SearchOption.AllDirectories).Length==1,
                    "GUI copy: "+String.Join(" ",job.Controls.OfType<Label>().Select(l=>l.Text)));
                var summary=File.ReadAllText(Directory.GetFiles(dest.FullName,"summary.txt",SearchOption.AllDirectories).Single());
                Check(summary.Contains("0 failed"),summary);
                var results=Directory.GetDirectories(dest.FullName).Single();
                Check(Directory.GetFiles(Path.Combine(results,"Metadata"),"*.json").Length>=3,"GUI archive");
                job.Controls.OfType<RadioButton>().Single(x=>x.Text=="Resume copy").Checked=true;
                inputs[1].Text=results;Click(start);clock.Restart();
                while(!start.Enabled && clock.ElapsedMilliseconds<20000) {Application.DoEvents();System.Threading.Thread.Sleep(20);}
                var resumed=Directory.GetDirectories(results,"Resume-*").Single();
                Check(start.Enabled && File.ReadAllText(Path.Combine(resumed,"summary.txt")).Contains("Existing verified files 2"),"GUI resume");
                job.Controls.OfType<ComboBox>().Single(x=>x.Items.Count==3).SelectedIndex=1;
                Click(start);clock.Restart();
                while(!start.Enabled && clock.ElapsedMilliseconds<20000) {Application.DoEvents();System.Threading.Thread.Sleep(20);}
                var fast=Directory.GetDirectories(results,"Resume-00000002-*").Single();
                Check(start.Enabled && File.ReadAllText(Path.Combine(fast,"summary.txt")).Contains("Quick matches 2"),"GUI quick");
                using(var offline=owner.OfflineDialog()) {
                    offline.Opacity=0;offline.ShowInTaskbar=false;offline.Show();Application.DoEvents();
                    offline.Controls.OfType<TextBox>().Single(x=>!x.ReadOnly).Text=results;
                    var check=offline.Controls.OfType<Button>().Single(x=>x.Text=="Verify copy");
                    Click(check);clock.Restart();
                    while(!check.Enabled && clock.ElapsedMilliseconds<20000) {Application.DoEvents();System.Threading.Thread.Sleep(20);}
                    Check(check.Enabled && offline.Controls.OfType<Label>().Any(x=>x.Text.Contains("2 matched")),"GUI offline check");
                    using(var image=new Bitmap(offline.Width,offline.Height)) {
                        offline.DrawToBitmap(image,new Rectangle(Point.Empty,offline.Size));
                        image.Save("offline.png",System.Drawing.Imaging.ImageFormat.Png);
                    }
                    offline.Close();
                }
                job.Close();Application.DoEvents();
                Console.WriteLine("PASS: archive, estimates, resume and offline verification via GUI on macOS-formatted image");
            }
            Check(!Array.Exists(Directory.GetFiles(b.Target),p=>p.EndsWith(".DS_Store")),"hide again");
            Console.WriteLine("PASS: new writable image, dotfile and folder filter, live updates and persisted setting on read-only remount");
        }
    }
    public static int Run() {
        try {
            TransferTests.Run();
            ArchiveTests.Run();
            RecoveryTests.Run();
            if(File.Exists("original.img")) try {CheckImages("original.img");} finally {Item.ClearTestSettings();}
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
                Check(item.HideMacFiles && f.Items[2].HideMacFiles,"default for both partitions");
                item.SetHidden(false);
                Check(f.Items[2].HideMacFiles,"sibling visibility unaffected");
                item.SetHidden(true);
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
                attached.Add(arrival); f.Refresh(false);
                Check(f.Items[0].HideMacFiles && f.Items[2].HideMacFiles,"restored after reconnect");
                f.Items[0].SetHidden(false);
                attached.Remove(arrival);f.Refresh(false);
                attached.Add(arrival);f.Refresh(false);
                Check(!f.Items[0].HideMacFiles && f.Items[2].HideMacFiles,"distinct persisted settings after reconnect");
                attached.Remove(arrival);f.Refresh(false);
                f.Disable();attached.Add(arrival);f.Refresh(false);
                Check(f.Items.Count==0 && opened==0,"disable");
                Console.WriteLine("PASS: tray close / restore, mixed volumes, Windows letter, baseline, USB filter, arrival, read, write denial, manual unmount, folder, removal, disable");
            }
            return 0;
        } catch(Exception e) {Console.WriteLine(e);return 1;}
        finally {Item.ClearTestSettings();}
    }
}
#endif
