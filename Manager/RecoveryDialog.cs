using System;
using System.IO;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Management;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Manager {
    void ShowRecovery(Item item) {
        if(busy || !item.Mounted || item.Writable) return;
        busy=true;
        menu.Enabled=false;
        try {using(var dialog=RecoveryDialog(item)) dialog.ShowDialog(this);}
        finally {busy=false;menu.Enabled=true;}
    }
    Button JobButton(Form dialog,string text,int x,int y,int width,bool primary=false) {
        var b=Place(dialog,new Button {Text=text,FlatStyle=FlatStyle.Flat,Cursor=Cursors.Hand,
            Font=Face(14,true),BackColor=primary?Green:Color.White,ForeColor=primary?Color.White:Ink},x,y,width,36);
        b.FlatAppearance.BorderColor=primary?Green:Line;
        return b;
    }
    static string SourcePath(string root,string selection) {
        string prefix=root.TrimEnd('\\')+"\\";
        string full=selection.TrimEnd('\\')+"\\";
        if(!full.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
            throw new IOException("Choose a file or folder on "+root);
        var remainder=full.Substring(prefix.Length).TrimEnd('\\');
        foreach(var part in remainder.Split('\\'))
            if(part=="." || part==".." || part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new IOException("Use the name shown in Explorer.");
        return "\\"+remainder;
    }
    static string DestinationFor(Item item,string root,string destination) {
        var letters=item.Source.Letters==null?new string[0]:(System.Collections.Generic.IEnumerable<string>)item.Source.Letters().Values;
        string path=Recovery.Destination(destination,root,letters);
        if(item.Image) return path;
        // A missing Windows letter mapping must never make a sibling partition
        // on the source disk eligible for output.
        using(var query=new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
            "SELECT DriveLetter,DiskNumber FROM MSFT_Partition"))
        using(var partitions=query.Get()) {
            bool found=false;
            foreach(ManagementObject row in partitions) using(row) {
                if(row["DriveLetter"]==null || Char.ToUpperInvariant(Convert.ToChar(row["DriveLetter"]))!=Char.ToUpperInvariant(path[0])) continue;
                if(row["DiskNumber"]==null || Convert.ToUInt32(row["DiskNumber"])==item.Source.Number)
                    throw new IOException("Choose a destination on a different physical disk.");
                found=true;
            }
            if(!found) throw new IOException("Could not identify the destination disk. Choose a local Windows partition.");
        }
        return path;
    }
    internal Form RecoveryDialog(Item item) {
        var form=new Form {Text="WinHFS+   •   Copy / scan",Icon=Icon,Font=Face(14),BackColor=Paper,
            AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,
            MinimizeBox=true,StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(S(672),S(516))};
        TextAt(form,item.Name+"   ·   Read-only",24,14,622,36,21,Ink,true);
        var copy=Place(form,new RadioButton {Text="Copy and verify",Checked=true,ForeColor=Green,Font=Face(15,true)},24,55,202,30);
        var audit=Place(form,new RadioButton {Text="Scan for unreadable files",ForeColor=Ink,Font=Face(15,true)},226,55,257,30);
        var resume=Place(form,new RadioButton {Text="Resume copy",ForeColor=Ink,Font=Face(15,true)},490,55,156,30);
        var sourceLabel=TextAt(form,"Source   ·   Leave the drive selected to process the entire volume.",24,91,624,25,14,Muted);
        string root=item.Target;
        var source=Place(form,new TextBox {Text=root,Font=Face(15)},24,125,430,30);
        var file=JobButton(form,"File...",464,119,84);
        var folderButton=JobButton(form,"Folder...",556,119,92);
        var outputLabel=TextAt(form,"Destination for verified files and report",24,167,624,25,14,Muted);
        var destination=Place(form,new TextBox {Font=Face(15)},24,200,510,30);
        var choose=JobButton(form,"Browse...",544,194,104);
        var mode=Place(form,new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,Font=Face(15)},24,247,205,31);
        mode.Items.AddRange(new object[]{"Standard copy","Archival copy"});mode.SelectedIndex=0;
        var links=Option(form,"Preserve file hard links on NTFS",246,245,402);
        tips.SetToolTip(links,"Editing one linked file changes all its names. Off makes independent copies.");
        var hidden=Option(form,"Include Mac hidden files and folders",24,291,608);
        hidden.Checked=!item.HideMacFiles;
        var help=TextAt(form,"A new folder is created on a different disk. Each copy is checked with SHA-256.",24,326,624,25,14,Ink);
        var detail=TextAt(form,"",24,352,624,30,13,Muted);
        var state=TextAt(form,"Ready",24,388,624,52,14,Ink,true);
        var show=JobButton(form,"Open results",24,455,145);
        show.Enabled=false;
        var close=JobButton(form,"Close",361,455,110);
        var start=JobButton(form,"Copy and verify",480,455,168,true);
        string result=null;
        CancellationTokenSource running=null;
        EventHandler changeMode=delegate {
            mode.Enabled=links.Enabled=copy.Checked;
            detail.Text=resume.Checked?"The saved job decides the copy mode and hard link settings.":
                audit.Checked?"Scans logical file contents without creating copies.":
                links.Checked?"Linked files share edits. Other filesystems receive independent copies.":
                "Each copy is verified with SHA-256. Hard links become independent files.";
            source.Enabled=file.Enabled=folderButton.Enabled=hidden.Enabled=!resume.Checked;
            sourceLabel.Text=resume.Checked?"Source and hidden-file settings will be read from job.json.":"Source   ·   Leave the drive selected to process the entire volume.";
            if(resume.Checked) {
                start.Text="Resume copy";
                outputLabel.Text="Existing results folder containing job.json";
                help.Text="Rechecks completed files and saved partial data. Conflicting files are kept.";
                return;
            }
            start.Text=copy.Checked?"Copy and verify":"Start scan";
            outputLabel.Text=copy.Checked?"Destination for verified files and report":"Destination for report";
            help.Text=copy.Checked?(mode.SelectedIndex==1?"Files and dates plus Mac attributes, resource forks and permissions in Metadata.":"Files with creation and modification dates. Mac metadata is excluded."):"Reads every selected file and saves a report. A full drive scan can take hours.";
        };
        copy.CheckedChanged+=changeMode;resume.CheckedChanged+=changeMode;audit.CheckedChanged+=changeMode;
        mode.SelectedIndexChanged+=changeMode;links.CheckedChanged+=changeMode;
        changeMode(null,EventArgs.Empty);
        file.Click+=delegate {
            using(var pick=new OpenFileDialog {InitialDirectory=root,Title="Choose a source file",RestoreDirectory=true,DereferenceLinks=false})
                if(pick.ShowDialog(form)==DialogResult.OK) source.Text=pick.FileName;
        };
        EventHandler pickFolder=delegate(object sender,EventArgs args) {
            bool output=sender==choose;
            using(var pick=new FolderBrowserDialog {Description=output?"Choose a local destination folder":"Choose a source folder",
                SelectedPath=output?destination.Text:root,ShowNewFolderButton=false}) {
                if(pick.ShowDialog(form)==DialogResult.OK) (output?destination:source).Text=pick.SelectedPath;
            }
        };
        choose.Click+=pickFolder;folderButton.Click+=pickFolder;
        show.Click+=delegate {
            try {Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"),"\""+result+"\"");}
            catch(Exception e) {state.Text=e.Message;}
        };
        close.Click+=delegate {form.Close();};
        form.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if(running==null) return;
            e.Cancel=true;running.Cancel();close.Enabled=false;state.Text=audit.Checked?"Cancelling after the current disk operation...":"Pausing after the current disk operation...";
        };
        start.Click+=async delegate {
            if(running!=null) return;
            running=new CancellationTokenSource();
            var controls=new Control[]{copy,resume,audit,source,file,folderButton,destination,choose,hidden,mode,links,start};
            foreach(var c in controls) c.Enabled=false;
            close.Text=audit.Checked?"Cancel":"Pause";show.Enabled=false;result=null;
            state.ForeColor=Ink;state.Text="Checking selection...";
            Recovery job=null;
            using(var timer=new System.Windows.Forms.Timer {Interval=250}) {
                try {
                    bool continuing=resume.Checked;
                    string relative=continuing?null:SourcePath(root,source.Text);
                    string to=destination.Text;
                    job=new Recovery(item.RecoverySource,!audit.Checked,hidden.Checked,running.Token) {Archive=copy.Checked && mode.SelectedIndex==1,PreserveLinks=copy.Checked && links.Checked};
                    timer.Tick+=delegate {if(!running.IsCancellationRequested) state.Text=job.Progress;};
                    timer.Start();
                    await Task.Run(delegate {
                        var folder=DestinationFor(item,root,to);
                        if(continuing) job.Resume(folder);
                        else job.Run(relative,folder);
                    });
                    state.Text=job.Summary;
                    state.ForeColor=job.Failed+job.Unsupported==0 && !job.Cancelled?Green:Color.Maroon;
                } catch(Exception ex) {
                    state.ForeColor=Color.Maroon;state.Text="Incomplete. "+ex.GetBaseException().Message;
                } finally {
                    timer.Stop();running.Dispose();running=null;
                    result=job==null?null:job.ReportFolder;
                    show.Enabled=result!=null && Directory.Exists(result);
                    foreach(var c in controls) c.Enabled=true;
                    if(job!=null && job.Cancelled && !audit.Checked && job.Folder!=null) {
                        destination.Text=job.Folder;resume.Checked=true;
                    }
                    changeMode(null,EventArgs.Empty);
                    close.Text="Close";close.Enabled=true;
                }
            }
        };
        return form;
    }
}
