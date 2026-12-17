using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

partial class WinHfs {
    // Streams are exposed by the read-only adapter only. Lab operations use
    // explicit metadata commands so a stream can never alias a writable data fork.
    IEnumerable<Entry> Visible(Entry file) {
        return v.Streams(file.Id).Values.Where(f=>!f.Unsupported &&
            f.Name.IndexOfAny(Path.GetInvalidFileNameChars())<0)
            .GroupBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1).Select(g=>g.First());
    }
    Entry Lookup(string path) {
        int at=path.IndexOf(':');
        if(at<0 || GetType()!=typeof(WinHfs)) return v.Find(path);
        var e=v.Find(path.Substring(0,at));
        if(e==null) return null;
        string key=path.Substring(at+1);
        return Visible(e).FirstOrDefault(f=>String.Equals(f.Name,key,StringComparison.OrdinalIgnoreCase));
    }
    public override bool GetStreamEntry(object node,object desc,ref object context,out string name,out ulong size,out ulong allocated) {
        var it=(IEnumerator<Entry>)context;
        if(it==null) {
            var entry=(Entry)node;
            var files=new List<Entry>();
            if(!entry.Directory) files.Add(entry);
            if(GetType()==typeof(WinHfs)) files.AddRange(Visible(entry));
            context=it=files.GetEnumerator();
        }
        if(!it.MoveNext()) {name=null;size=allocated=0;return false;}
        var current=it.Current;
        name=current==node?"":current.Name;
        var info=Stat(current);size=info.FileSize;allocated=info.AllocationSize;return true;
    }
}
