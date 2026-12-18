using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

sealed partial class Manager {
    void ShowOffline() {
        busy=true;menu.Enabled=false;
        try {using(var dialog=OfflineDialog()) dialog.ShowDialog(this);}
        finally {busy=false;menu.Enabled=true;}
    }
    internal Form OfflineDialog() {
        var form=new Form {Text="WinHFS+   •   Verify existing copy",Icon=Icon,Font=Face(14),BackColor=Paper,
            AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,
            StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(S(672),S(465))};
        TextAt(form,"Verify existing copy",24,15,624,34,21,Ink,true);
        TextAt(form,"Choose the original results folder containing job.json. No Mac drive is needed.",24,53,624,26,14,Muted);
        var folder=Place(form,new TextBox {Font=Face(15)},24,91,510,30);
        var browse=JobButton(form,"Browse...",544,85,104);
        var state=TextAt(form,"Checks saved files and Mac metadata against the latest manifest using SHA-256.",24,128,624,60,14,Ink,true);
        var log=Place(form,new TextBox {Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
            BackColor=Color.White,Font=Face(14)},24,195,624,170);
        TextAt(form,"A match confirms the recorded bytes. Keep the original until you review skipped items.",24,370,624,26,13,Muted);
        var close=JobButton(form,"Close",369,407,112);
        var start=JobButton(form,"Verify copy",491,407,157,true);
        CancellationTokenSource running=null;
        browse.Click+=delegate {
            using(var pick=new FolderBrowserDialog {Description="Choose the results folder containing job.json",
                SelectedPath=folder.Text,ShowNewFolderButton=false})
                if(pick.ShowDialog(form)==DialogResult.OK) folder.Text=pick.SelectedPath;
        };
        close.Click+=delegate {form.Close();};
        form.FormClosing+=delegate(object sender,FormClosingEventArgs e) {
            if(running!=null) {e.Cancel=true;running.Cancel();state.Text="Cancelling...";}
        };
        start.Click+=async delegate {
            if(running!=null) return;
            running=new CancellationTokenSource();
            start.Enabled=browse.Enabled=folder.Enabled=false;
            close.Text="Cancel";log.Clear();state.ForeColor=Ink;
            string root=folder.Text;
            var verify=new Recovery.Offline(running.Token);
            using(var update=new System.Windows.Forms.Timer {Interval=250}) {
                update.Tick+=delegate {state.Text=verify.Progress;};
                update.Start();
                try {
                    await Task.Run(delegate {verify.Run(root);});
                    state.Text=verify.Summary;
                    state.ForeColor=verify.Clean?Green:Color.Maroon;
                } catch(OperationCanceledException) {state.Text="Cancelled. Verification incomplete.";}
                catch(Exception ex) {state.Text="Incomplete. "+ex.GetBaseException().Message;state.ForeColor=Color.Maroon;}
                finally {
                    update.Stop();log.Text=verify.Details;
                    running.Dispose();running=null;
                    start.Enabled=browse.Enabled=folder.Enabled=true;close.Text="Close";
                }
            }
        };
        return form;
    }
}
