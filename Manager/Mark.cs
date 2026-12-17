using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;

static class Mark {
    public static Bitmap Draw(int n) {
        var b=new Bitmap(n,n);
        using(var g=Graphics.FromImage(b)) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.ScaleTransform(n/64f,n/64f);
            using(var path=new GraphicsPath()) {
                path.AddArc(0,0,26,26,180,90); path.AddArc(38,0,26,26,270,90);
                path.AddArc(38,38,26,26,0,90); path.AddArc(0,38,26,26,90,90);
                path.CloseFigure();
                using(var brush=new LinearGradientBrush(new Rectangle(0,0,64,64),Color.FromArgb(22,147,122),Color.FromArgb(5,75,67),60f))
                    g.FillPath(brush,path);
            }
            g.FillPolygon(Brushes.White,new Point[] {
                new Point(32,6),new Point(38,18),new Point(44,14),new Point(41,29),
                new Point(50,22),new Point(51,28),new Point(58,27),new Point(54,36),
                new Point(57,38),new Point(43,47),new Point(45,51),new Point(34,49),
                new Point(34,58),new Point(30,58),new Point(30,49),new Point(19,51),
                new Point(21,47),new Point(7,38),new Point(10,36),new Point(6,27),
                new Point(13,28),new Point(14,22),new Point(23,29),new Point(20,14),new Point(26,18)});
        }
        return b;
    }
#if MAKEICON
    public static void Main() {
        int[] sizes={16,20,24,32,40,48,64,128,256};
        using(var output=new BinaryWriter(File.Create("Manager/Maple.ico"))) {
            output.Write((short)0);output.Write((short)1);output.Write((short)sizes.Length);
            int offset=6+16*sizes.Length;
            using(var pixels=new MemoryStream()) {
                foreach(int n in sizes) using(var bmp=Draw(n)) using(var png=new MemoryStream()) {
                    bmp.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                    output.Write((byte)n);output.Write((byte)n);output.Write((short)0);
                    output.Write((short)1);output.Write((short)32);output.Write((int)png.Length);
                    output.Write(offset);offset+=(int)png.Length;png.WriteTo(pixels);
                }
                output.Write(pixels.ToArray());
            }
        }
    }
#endif
}
