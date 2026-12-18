using System;
using System.IO;
using System.Text;
using System.Collections.Generic;

// Reserve one namespace for escaping. The exact, unnormalized catalog component
// also travels in the report, including for aliases that cannot fit in 255 units.
static class MacNames {
    const string Prefix="~h~";
    static readonly HashSet<char> Invalid=new HashSet<char>(Path.GetInvalidFileNameChars());
    static readonly HashSet<string> Devices=new HashSet<string>(StringComparer.OrdinalIgnoreCase) {
        "CON","PRN","AUX","NUL","CONIN$","CONOUT$","CLOCK$"
    };
    static bool Device(string name) {
        int dot=name.IndexOf('.');
        string stem=(dot<0?name:name.Substring(0,dot)).TrimEnd(' ');
        return Devices.Contains(stem) || (stem.Length==4 && "0123456789¹²³".IndexOf(stem[3])>=0 &&
            (stem.StartsWith("COM",StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT",StringComparison.OrdinalIgnoreCase)));
    }
    public static string Windows(string name,uint id) {
        if(name.Length==0 || name.Length>255) return Short(id);
        bool device=Device(name),prefix=name.StartsWith(Prefix,StringComparison.OrdinalIgnoreCase);
        int last=name.Length-1;
        while(last>=0 && (name[last]==' ' || name[last]=='.')) last--;
        bool encode=device || prefix || last!=name.Length-1;
        for(int i=0;!encode && i<name.Length;i++) encode=Invalid.Contains(name[i]);
        if(!encode) return name;
        var text=new StringBuilder(Prefix);
        for(int i=0;i<name.Length;i++) {
            char c=name[i];
            if(c=='~' || i>last || Invalid.Contains(c) || (i==0 && device))
                text.Append('~').Append(((int)c).ToString("X4"));
            else text.Append(c);
        }
        return text.Length>255?Short(id):text.ToString();
    }
    public static string Short(uint id) {return Prefix+"#"+id.ToString("X8");}
}
