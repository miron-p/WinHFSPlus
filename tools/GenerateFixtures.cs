using System;
using System.IO;
using System.Text;

internal static class GenerateFixtures
{
    static void Save(string name, byte[] data)
    {
        if (File.Exists(name)) return;
        using (var file = new FileStream(name, FileMode.CreateNew, FileAccess.Write))
            file.Write(data, 0, data.Length);
    }

    static void Main()
    {
        var demo = Tests.Fixture();
        Save("demo.img", demo);
        Save("demo-gpt.img", DiskTests.Gpt(4096, demo));
        Save("demo-mixed.img", DiskTests.Mixed(demo));
        Save("lab.img", LabTests.Sample(false));
        var workspace = TreeLab.Sample();
        Save("workspace.img", workspace);
        using (var stream = new MemoryStream(workspace))
        {
            var editor = new TreeEditor(stream);
            var resource = new byte[10240];
            for (int i = 0; i < resource.Length; i++) resource[i] = (byte)i;
            var finder = new byte[32];
            Encoding.ASCII.GetBytes("TEXTttxt").CopyTo(finder, 0);
            editor.Change(d => d.Metadata(19, Volume.Resource, resource));
            editor.Change(d => d.Metadata(19, "org.winhfsplus.label", Encoding.UTF8.GetBytes("WinHFS+ metadata sample")));
            editor.Change(d => d.Metadata(19, Volume.Finder, finder));
            Save("metadata.img", stream.ToArray());
        }
    }
}
