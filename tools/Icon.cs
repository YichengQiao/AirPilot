using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AirPilot;
static class IconMaker
{
    [STAThread]
    static void Main(string[] args)
    {
        int[] sizes={16,24,32,48,64,128,256};
        using (var b=new BinaryWriter(File.Create(args[0]))) {
            b.Write((short)0); b.Write((short)1); b.Write((short)sizes.Length);
            int offset=6+sizes.Length*16;
            for (int i=0;i<sizes.Length;i++) {
                int dim=sizes[i];
                var canvas=new DrawingVisual();
                using(var d=canvas.RenderOpen()) {
                    d.PushTransform(new ScaleTransform(dim/64.0,dim/64.0));
                    d.DrawRoundedRectangle(Ui.Gradient("#474478","#1A1F3D",60),null,new Rect(0,0,64,64),15,15);
                    d.DrawImage(Ui.Logo(48).Source,new Rect(6,8,48,48));
                    d.Pop();
                }
                var r=new RenderTargetBitmap(dim,dim,96,96,PixelFormats.Pbgra32); r.Render(canvas);
                var encoder=new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(r));
                using(var ms=new MemoryStream()) {
                    encoder.Save(ms); byte[] png=ms.ToArray();
                    b.BaseStream.Position=6+i*16;
                    b.Write((byte)dim); b.Write((byte)dim); b.Write((short)0);
                    b.Write((short)1); b.Write((short)32); b.Write(png.Length); b.Write(offset);
                    b.BaseStream.Position=offset; b.Write(png); offset+=png.Length;
                }
            }
        }
    }
}
