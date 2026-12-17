using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;

static class Mark {
    static Color C(int rgb) { return Color.FromArgb(unchecked((int)0xff000000)|rgb); }
    static void Metal(Graphics g,GraphicsPath p,int a,int b,float angle,int edge) {
        using(var fill=new LinearGradientBrush(p.GetBounds(),C(a),C(b),angle))
        using(var pen=new Pen(C(edge),1.2f)) {
            g.FillPath(fill,p);g.DrawPath(pen,p);
        }
    }
    public static Bitmap Draw(int n) {
        var b=new Bitmap(n,n);
        using(var g=Graphics.FromImage(b)) {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.PixelOffsetMode=PixelOffsetMode.Half;
            g.ScaleTransform(n/128f,n/128f);
            bool small=n<=24;
            // Die-cast base and beveled lid in perspective.
            using(var body=new GraphicsPath()) {
                body.AddLine(5,79,119,79);
                body.AddLine(119,79,119,98);
                body.AddBezier(119,98,119,104,116,107,110,107);
                body.AddLine(110,107,14,107);
                body.AddBezier(14,107,8,107,5,104,5,98);
                body.CloseFigure();
                Metal(g,body,0x596573,0x15202c,90,0x0d1822);
            }
            using(var lid=new GraphicsPath()) {
                lid.AddBezier(5,77,5,84,8,86,14,86);
                lid.AddLine(14,86,110,86);
                lid.AddBezier(110,86,119,86,120,81,118,74);
                lid.AddLine(118,74,102,15);
                lid.AddBezier(102,15,101,10,98,8,93,8);
                lid.AddLine(93,8,31,8);
                lid.AddBezier(31,8,26,8,23,10,22,15);
                lid.CloseFigure();
                Metal(g,lid,0xffffff,0x8493a3,64,0x354457);
                if(!small) {
                    using(var rim=new Pen(Color.White,1.3f)) {
                        g.DrawLine(rim,29,11,95,11);
                        g.DrawLine(rim,12,83,92,83);
                    }
                    using(var stamp=new GraphicsPath()) {
                        stamp.AddBezier(34,24,46,16,79,16,90,24);
                        stamp.AddLine(90,24,98,56);
                        stamp.AddBezier(98,56,94,77,31,77,26,56);
                        stamp.CloseFigure();
                        Metal(g,stamp,0x9caab9,0xf2f5f8,55,0x7d8b98);
                    }
                    foreach(Point pt in new[]{new Point(30,16),new Point(94,16),new Point(15,76),new Point(109,76)}) {
                        g.FillEllipse(Brushes.White,pt.X-3,pt.Y-1,6,5);
                        g.FillEllipse(Brushes.DimGray,pt.X-3,pt.Y-2,6,5);
                        g.DrawLine(Pens.Silver,pt.X-2,pt.Y+1,pt.X+2,pt.Y-1);
                    }
                }
            }
            g.FillRectangle(Brushes.Black,14,92,40,8);
            using(var led=new SolidBrush(C(0x71ffd1))) g.FillRectangle(led,17,94,11,4);
            // Oversize the badge at notification-area sizes.
            int r=small?36:31, x=124-r,y=124-r;
            g.FillEllipse(Brushes.White,x-r-3,y-r-3,2*r+6,2*r+6);
            using(var badge=new GraphicsPath()) {
                badge.AddEllipse(x-r,y-r,2*r,2*r);
                Metal(g,badge,0x24c877,0x007250,80,0x005742);
            }
            int t=small?8:6;
            g.FillRectangle(Brushes.White,x-2*r/3,y-t,4*r/3,2*t);
            g.FillRectangle(Brushes.White,x-t,y-2*r/3,2*t,4*r/3);
        }
        return b;
    }
#if MAKEICON
    public static void Main() {
        using(var logo=Draw(256)) logo.Save("Manager/WinHFSPlus.png",System.Drawing.Imaging.ImageFormat.Png);
        int[] sizes={16,20,24,32,40,48,64,128,256};
        using(var output=new BinaryWriter(File.Create("Manager/WinHFSPlus.ico"))) {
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
