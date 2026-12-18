using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Security.Principal;
using System.Runtime.InteropServices;
using System.Collections.Generic;

sealed partial class Manager : Form {
    static readonly Color Ink=Color.FromArgb(21,46,49), Muted=Color.FromArgb(77,100,107),
        Green=Color.FromArgb(7,111,94), Paper=Color.FromArgb(242,246,246), Line=Color.FromArgb(216,227,226);
    readonly Fleet fleet;
    readonly bool admin;
    readonly NotifyIcon tray=new NotifyIcon();
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly Timer timer=new Timer { Interval=6000 };
    readonly FlowLayoutPanel rows=new FlowLayoutPanel();
    readonly ToolTip tips=new ToolTip();
    readonly Dictionary<string,Font> fonts=new Dictionary<string,Font>();
    readonly float scale;
    Label footer,count;
    CheckBox auto,usb,folder;
    Button scan,imageButton;
    Label badge;
    readonly ContextMenuStrip imageMenu=new ContextMenuStrip();
    bool busy,exiting,updating;
    volatile bool stopping;
    volatile string stage;
    readonly Stopwatch elapsed=new Stopwatch();
    readonly Timer pulse=new Timer {Interval=250};
    bool test;
    int S(int x) {return (int)Math.Round(x*scale);}
    Font Face(int size,bool bold=false) {
        string key=size+"-"+bold;
        if(!fonts.ContainsKey(key)) fonts.Add(key,new Font(bold?"Segoe UI Semibold":"Segoe UI",size*scale,FontStyle.Regular,GraphicsUnit.Pixel));
        return fonts[key];
    }
    T Place<T>(Control parent,T c,int x,int y,int w,int h) where T:Control {
        c.SetBounds(S(x),S(y),S(w),S(h)); parent.Controls.Add(c);return c;
    }
    Label TextAt(Control parent,string text,int x,int y,int w,int h,int size,Color color,bool bold=false) {
        var l=Place(parent,new Label {Text=text,UseMnemonic=false,ForeColor=color,BackColor=Color.Transparent,
            TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,Font=Face(size,bold)},x,y,w,h);
        return l;
    }
    Button ActionAt(Control parent,string text,int x,int y,int w,bool primary,Action action) {
        var b=Place(parent,new Button {Text=text,Font=Face(14,true),FlatStyle=FlatStyle.Flat,
            BackColor=primary?Green:Color.White,ForeColor=primary?Color.White:Ink,Cursor=Cursors.Hand},x,y,w,36);
        b.FlatAppearance.BorderColor=primary?Green:Line;
        b.FlatAppearance.MouseOverBackColor=primary?Color.FromArgb(6,84,72):Paper;
        b.Click+=delegate {if(!busy)action();else if(b==scan && scan.Text=="Cancel") {stopping=true;scan.Enabled=false;}};return b;
    }
    CheckBox Option(Control p,string label,int x,int y,int w) {
        return Place(p,new CheckBox {Text=label,ForeColor=Ink,Font=Face(14,true),Cursor=Cursors.Hand},x,y,w,27);
    }
    public Manager(Fleet model,bool testing=false) {
        fleet=model;test=testing;
        admin=testing ? !model.Items.Any(i=>i.Image) : new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
        using(var g=Graphics.FromHwnd(IntPtr.Zero)) scale=testing?1f:g.DpiX/96f;
        AutoScaleMode=AutoScaleMode.None; Font=Face(14); Text="WinHFS+ 0.14 preview   •   Drive Manager";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        FormBorderStyle=FormBorderStyle.FixedSingle;MaximizeBox=false;
        BackColor=Paper;ClientSize=new Size(S(812),S(590));StartPosition=FormStartPosition.CenterScreen;
        var top=Place(this,new Panel {BackColor=Color.White},0,0,812,82);
        Place(top,new PictureBox {Image=Mark.Draw(S(46))},26,18,46,46);
        TextAt(top,"WinHFS+",85,9,180,38,26,Ink,true);
        TextAt(top,"Mac drives in Windows Explorer",86,43,265,24,13,Muted);
        ActionAt(top,"Verify existing copy",463,23,176,false,ShowOffline);
        badge=TextAt(top,"READ ONLY",654,25,130,32,12,Green,true);
        badge.BackColor=Color.FromArgb(222,244,235);badge.TextAlign=ContentAlignment.MiddleCenter;
        TextAt(this,"Volumes",26,99,135,39,23,Ink,true);
        count=TextAt(this,"",168,104,248,32,14,Muted);
        imageButton=ActionAt(this,"Mount image...",428,101,165,false,delegate {imageMenu.Show(imageButton,0,imageButton.Height);});
        imageMenu.Items.Add("Read-only",null,delegate {ChooseImage(false);});
        imageMenu.Items.Add("Read/write on a new copy (experimental)",null,delegate {ChooseImage(true);});
        imageButton.Visible=!admin;
        scan=ActionAt(this,admin?"Scan drives":"Run as admin",605,101,179,true,Scan);
        Place(this,rows,26,154,758,242);
        rows.FlowDirection=FlowDirection.TopDown; rows.WrapContents=false;rows.AutoScroll=true;
        rows.BackColor=Line;rows.Padding=new Padding(1);
        var panel=Place(this,new Panel {BackColor=Color.White},26,411,758,105);
        auto=Option(panel,"Auto-mount new drives",18,11,245);
        usb=Option(panel,"USB only",306,11,137);usb.Checked=true;
        folder=Option(panel,"Use folders instead of letters",470,11,280);
        TextAt(panel,"Auto-mount starts with the next connection. Existing drives stay as they are.",17,41,724,26,14,Muted);
        TextAt(panel,"Closing this window keeps WinHFS+ in the tray. Choose Exit there to unmount all volumes.",17,67,724,24,13,Muted);
        footer=TextAt(this,"",25,523,759,27,13,Muted);
        var credit=Place(this,new LinkLabel {Text="WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos",Font=Face(12),
            LinkColor=Muted,ActiveLinkColor=Green,LinkBehavior=LinkBehavior.HoverUnderline},26,557,558,24);
        credit.LinkClicked+=delegate {Process.Start("https://github.com/winfsp/winfsp");};
        var close=Place(this,new LinkLabel {Text="Hide to tray",Font=Face(13,true),LinkColor=Green,LinkBehavior=LinkBehavior.HoverUnderline},688,555,100,25);
        close.LinkClicked+=delegate {Hide();};
        auto.CheckedChanged+=delegate {if(!updating) SetAuto(auto.Checked);};
        usb.CheckedChanged+=delegate {fleet.UsbOnly=usb.Checked;};
        folder.CheckedChanged+=delegate {fleet.Folder=folder.Checked;};
        tray.Icon=Icon;tray.ContextMenuStrip=menu;
        tray.DoubleClick+=delegate {Reveal();};
        timer.Tick+=delegate {
            if(!busy && (fleet.Automatic || fleet.Items.Any(i=>i.Mounted)))
                Work(null,delegate {fleet.Refresh(false);});
        };
        pulse.Tick+=delegate {
            if(busy) Status((stopping?"Cancelling after the current read":stage)+"   ·   "+elapsed.Elapsed.TotalSeconds.ToString("0.0")+" s");
        };
        FormClosing+=ClosingWindow;
        Render();Status(admin?"Ready. Scan when your drives are idle.":"Mount an image here. To scan physical drives, run as administrator.");
        if(!testing) {tray.Visible=true; timer.Start();}
    }
    void Status(string s) {footer.Text=s;tips.SetToolTip(footer,s);}
    void Reveal() {Show();WindowState=FormWindowState.Normal;Activate();}
    void Notify(string msg) {
        Status(msg);
        if(!Visible && !test) tray.ShowBalloonTip(3500,"WinHFS+",msg,ToolTipIcon.Info);
    }
    void SetAuto(bool enabled) {
        if(enabled) Work("Watching for new drives.",fleet.Enable);
        else {fleet.Disable();Status("Auto-mount off. Mounted drives remain available.");Render();}
    }
    void ChooseImage(bool writable) {
        if(admin || busy) return;
        using(var open=new OpenFileDialog {Title="Select a trusted raw HFS+ image",Filter="HFS+ images|*.img"}) {
            if(open.ShowDialog(this)!=DialogResult.OK) return;
            string source=open.FileName,destination=null;
            if(writable) {
                if(MessageBox.Show(this,"Experimental writes can damage the copy. A new copy of the entire image will be created. Keep the original and do not use the copy as your only backup.","Create a writable copy?",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
                using(var save=new SaveFileDialog {Title="Choose a new file for the writable copy",Filter="HFS+ images|*.img",DefaultExt="img",FileName=Path.GetFileNameWithoutExtension(source)+"-copy.img"}) {
                    if(save.ShowDialog(this)!=DialogResult.OK) return;
                    destination=save.FileName;
                    if(File.Exists(destination)) {Status("Choose a new name. Existing images are never overwritten.");return;}
                }
            }
            Work(writable?"Writable copy mounted. The original remains unchanged.":"Image mounted read-only.",delegate {
                var item=new Item();item.OpenImage(source,destination);fleet.Items.Add(item);
            });
        }
    }
    void Scan() {
        if(!admin && fleet.Items.Any(i=>i.Mounted)) {Status("Unmount images before restarting as administrator.");return;}
        if(admin) { Work("Scan complete.",delegate {fleet.Refresh(true);},true);return; }
        try {
            var p=Process.Start(new ProcessStartInfo(Application.ExecutablePath,"--admin") {UseShellExecute=true,Verb="runas"});
            if(p!=null) {exiting=true;Close();}
        } catch(Exception e) {Status(e.Message);}
    }
    void Toggle(Item item) {
        if(item.Mounted) Work("Unmounted "+item.Name+".",delegate {
            try {item.Dispose();} finally {if(item.Image) fleet.Items.Remove(item);}
        });
        else Work("Mounted "+item.Name+" read-only.",delegate {item.Mount(fleet.Folder);});
    }
    void Browse(Item item) {
        try {Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),item.Target.Length==3?item.Target:"\""+item.Target+"\"");}
        catch(Exception e) {Status(e.Message);}
    }
    async void Work(string success,Action action,bool scanning=false) {
        if(busy || exiting) return;
        busy=true;fleet.Changed=false;
        stopping=false;
        ControlsEnabled(false);
        if(success!=null) {
            stage=scanning?"Checking drives":"Updating volume";
            Status(stage+"…");elapsed.Restart();pulse.Start();
        }
        if(scanning) {scan.Enabled=true;scan.Text="Cancel";}
        var before=fleet.Items.Where(x=>x.Mounted).ToList();
        string error=null;
        try {await Task.Run(delegate {
            if(scanning) {
                Disk.CheckStop=delegate {if(stopping) throw new OperationCanceledException();};
                fleet.Progress=message=>stage=message;
            }
            try {action();}
            finally {Disk.CheckStop=null;fleet.Progress=null;}
        });}
        catch(OperationCanceledException) {error="Scan cancelled. No new volumes mounted.";}
        catch(Exception e) {error=e.GetBaseException().Message;}
        pulse.Stop();elapsed.Stop();
        if(scanning) {
            scan.Text="Scan drives";
            int ready=fleet.Items.Count(i=>i.Supported && i.Error==null);
            int blocked=fleet.Items.Count(i=>i.Error!=null);
            string result=ready+" HFS+ ready, "+fleet.Items.Count(i=>i.Native)+" Windows, "+blocked+" blocked";
            if(error==null) success=result+"   ·   "+elapsed.Elapsed.TotalSeconds.ToString("0.0")+" s";
            var mounted=fleet.Items.FirstOrDefault(x=>x.Mounted);
            if(mounted!=null) success+="   ·   "+mounted.Target;
            Text="WinHFS+ 0.14 preview   •   "+(error==null?success:"Stopped: "+error);
        }
        busy=false;Cursor=Cursors.Default;
        if(error!=null || success!=null || fleet.Changed) Render(); else ControlsEnabled(true);
        if(error!=null) Notify(error);
        else if(success!=null) Notify(success);
        else if(fleet.Changed) {
            var added=fleet.Items.Where(x=>x.Mounted && !before.Contains(x)).Select(i=>i.Name+" at "+i.Target).ToArray();
            if(added.Length>0) Notify("Mounted "+string.Join(", ",added));
            else if(fleet.Items.Any(x=>x.Error!=null)) Notify("A volume needs attention. Open WinHFS+ for details.");
            else Notify("Connected drives updated.");
        }
    }
    void ControlsEnabled(bool on) {
        rows.Enabled=scan.Enabled=imageButton.Enabled=folder.Enabled=on;
        auto.Enabled=on && admin;usb.Enabled=on && admin;menu.Enabled=on;
    }
    void Render() {
        updating=true;auto.Checked=fleet.Automatic;updating=false;
        rows.SuspendLayout();
        while(rows.Controls.Count>0) rows.Controls[0].Dispose();
        int mounted=fleet.Items.Count(i=>i.Mounted);
        bool writable=fleet.Items.Any(i=>i.Writable && i.Mounted);
        badge.Text=writable?"WRITABLE COPY":"READ ONLY";
        badge.ForeColor=writable?Color.Maroon:Green;
        badge.BackColor=writable?Color.Bisque:Color.FromArgb(222,244,235);
        count.Text=mounted+" mounted   /   "+fleet.Items.Count+" listed";
        int width=fleet.Items.Count>3?730:754;
        if(fleet.Items.Count==0) {
            var blank=new Panel {Width=S(754),Height=S(238),Margin=Padding.Empty,BackColor=Color.White};
            rows.Controls.Add(blank);
            var art=Place(blank,new PictureBox(),350,35,54,54);
            art.Paint+=delegate(object sender,PaintEventArgs e) {
                var g=e.Graphics;g.ScaleTransform(scale,scale);
                using(var pen=new Pen(Green,2)) {
                    g.DrawRectangle(pen,4,11,46,32);g.DrawLine(pen,4,30,50,30);
                    g.DrawLine(pen,10,37,23,37);g.DrawEllipse(pen,40,35,3,3);
                }
            };
            TextAt(blank,"No volumes listed",20,94,714,36,21,Ink,true).TextAlign=ContentAlignment.MiddleCenter;
            TextAt(blank,admin?"Connect a drive and select Scan drives.":"Mount an image or run as administrator to scan physical drives.",20,134,714,30,15,Muted).TextAlign=ContentAlignment.MiddleCenter;
            TextAt(blank,"WinHFS+ reads HFS+ only. Windows manages exFAT and NTFS.",20,166,714,24,13,Muted).TextAlign=ContentAlignment.MiddleCenter;
        }
        foreach(var i in fleet.Items) {
            var p=new Panel {Width=S(width),Height=S(78),Margin=new Padding(0,0,0,1),BackColor=Color.White};
            rows.Controls.Add(p);
            var tag=TextAt(p,i.Image?(i.Writable?"R/W":"IMG"):i.Source.Usb?"USB":"DISK",14,16,50,46,12,Green,true);
            tag.TextAlign=ContentAlignment.MiddleCenter;tag.BackColor=Paper;
            var label=TextAt(p,i.Name,77,9,width-(i.Mounted && !i.Writable?475:415),29,17,Ink,true);
            tips.SetToolTip(label,i.Name);
            string details=(i.Image?(i.Writable?"Writable copy":"Read-only image"):"Partition "+i.Index)+"   ·   "+i.Source.Caption+"   ·   "+(i.Journaled?"Journaled HFS+":i.Format)+"   ·   "+
                (i.Size<1048576?(i.Size/1024)+" KiB":(i.Size/1073741824d).ToString("0.##")+" GiB");
            var sub=TextAt(p,i.Error??details,77,46,width-(i.Supported && i.Error==null?307:104),24,13,i.Error==null?Muted:Color.Firebrick);
            tips.SetToolTip(sub,sub.Text);
            if(i.Error!=null) {TextAt(p,"Blocked",width-109,9,94,30,14,Color.Firebrick,true);continue;}
            if(!i.Supported) {
                if(i.Native && i.Target!=null) {
                    TextAt(p,i.Target+"   Windows",width-252,9,120,30,14,Muted,true);
                    ActionAt(p,"Open",width-121,7,108,false,delegate {Browse(i);});
                } else TextAt(p,i.Native?"Managed by Windows":"Unsupported",width-185,9,174,30,14,Muted,true);
                continue;
            }
            var hide=Option(p,"Hide Mac hidden files",width-209,45,200);
            hide.Checked=i.HideMacFiles;
            tips.SetToolTip(hide,"Hide dotfiles and Mac invisible items in folder listings. Saved for this volume.");
            hide.CheckedChanged+=delegate {
                if(hide.Checked==i.HideMacFiles) return;
                try {
                    i.SetHidden(hide.Checked);
                    Status(i.Mounted?"Visibility saved. Press F5 in Explorer to refresh.":"Visibility saved for this volume.");
                } catch(Exception ex) { hide.Checked=i.HideMacFiles; Status("Could not save visibility. "+ex.Message); }
            };
            if(i.Mounted) {
                string target=i.Target.Length==3?i.Target:Path.GetFileName(i.Target);
                var dest=TextAt(p,target,width-390,9,i.Writable?172:49,30,14,Green,true);
                if(!i.Writable) ActionAt(p,"Copy / scan",width-336,7,119,false,delegate {ShowRecovery(i);});
                tips.SetToolTip(dest,i.Target);
                ActionAt(p,"Open",width-208,7,78,true,delegate {Browse(i);});
                ActionAt(p,"Unmount",width-121,7,108,false,delegate {Toggle(i);});
            } else ActionAt(p,"Mount",width-121,7,108,true,delegate {Toggle(i);});
        }
        rows.ResumeLayout(); ControlsEnabled(true);
        tray.Text="WinHFS+  ·  "+mounted+" mounted"+(fleet.Automatic?"  ·  Auto on":"");
        menu.Items.Clear();
        menu.Items.Add("Show WinHFS+",null,delegate {Reveal();});
        menu.Items.Add(admin?"Scan drives":"Run as administrator",null,delegate {if(!busy) Scan();});
        var toggle=new ToolStripMenuItem("Auto-mount new drives") {Checked=fleet.Automatic,Enabled=admin};
        toggle.Click+=delegate {if(!busy) SetAuto(!fleet.Automatic);};menu.Items.Add(toggle);
        foreach(var i in fleet.Items.Where(x=>x.Mounted)) {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Open "+i.Name,null,delegate {if(!busy) Browse(i);});
            menu.Items.Add("Unmount "+i.Name,null,delegate {if(!busy) Toggle(i);});
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit WinHFS+",null,delegate {if(!busy){exiting=true;Close();}});
    }
    void ClosingWindow(object sender,FormClosingEventArgs e) {
        if(!exiting && e.CloseReason==CloseReason.UserClosing) {e.Cancel=true;Hide();return;}
        if(busy && e.CloseReason==CloseReason.UserClosing) {e.Cancel=true;exiting=false;return;}
        if(exiting && fleet.Items.Any(x=>x.Mounted) && MessageBox.Show(this,"Unmount all WinHFS+ volumes and exit? Close files on these volumes first.",
            "WinHFS+",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK) {e.Cancel=true;exiting=false;return;}
        timer.Stop();tray.Visible=false;
        if(!busy) try {fleet.Dispose();} catch(Exception ex) {MessageBox.Show(ex.Message,"WinHFS+",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {pulse.Dispose();timer.Dispose();tray.Dispose();imageMenu.Dispose();menu.Dispose();tips.Dispose();}
        base.Dispose(disposing);
        if(disposing) foreach(Font f in fonts.Values) f.Dispose();
    }
#if CHECK_UI
    public void CheckTray() {
        if(!test) throw new InvalidOperationException();
        tray.Visible=true;
        try {
            Close();
            if(IsDisposed || Visible || !tray.Visible) throw new Exception("Close to tray failed");
            menu.Items[0].PerformClick();
            if(!Visible || !menu.Items.Cast<ToolStripItem>().Any(i=>i.Text=="Unmount Work"))
                throw new Exception("Tray menu failed");
        } finally {tray.Visible=false;}
    }
#endif
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [STAThread] static int Main(string[] args) {
        SetProcessDPIAware();Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
#if CHECK_UI
        return ManagerTests.Run();
#else
        bool first;
        // Keep the 0.10 preview mutex so an older manager cannot claim the same drive twice.
        using(var gate=new System.Threading.Mutex(true,@"Local\MapleFS.Manager.09."+WindowsIdentity.GetCurrent().User.Value+
            (new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)?".admin":".user"),out first)) {
            if(!first) { MessageBox.Show("WinHFS+ is already running. Double-click its silver drive icon with a green plus in the system tray.","WinHFS+");return 0; }
            using(var form=new Manager(new Fleet(Source.Physical))) {
                if(form.admin && args.Length==5 && args[0]=="--mount-usb") form.Shown+=delegate {
                    form.Work("USB check complete.",delegate {
                        uint number=uint.Parse(args[1]);long capacity=long.Parse(args[2]);
                        int index=int.Parse(args[3]);long length=long.Parse(args[4]);
                        var source=Source.Physical().SingleOrDefault(x=>x.Usb && x.Number==number && x.Capacity==capacity);
                        if(source==null) throw new IOException("USB disk changed. Scan again.");
                        form.fleet.Inspect(source,false);
                        var item=form.fleet.Items.SingleOrDefault(x=>x.Index==index && x.Size==length && x.Supported);
                        if(item==null) throw new IOException("HFS+ partition changed or missing.");
                        if(item.Error!=null) throw new IOException(item.Error);
                        if(Disk.CheckStop!=null) Disk.CheckStop();
                        form.fleet.Progress("Mounting HFS+ read-only");
                        item.Mount(false);
                    },true);
                };
                else if(form.admin && args.Contains("--scan-usb")) form.Shown+=delegate {
                    form.Work("Scan complete.",delegate {form.fleet.Refresh(true,true);},true);
                };
                Application.Run(form);
            }
        }
        return 0;
#endif
    }
}

