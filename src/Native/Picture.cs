using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace AirPilot
{
    public static partial class Desktop
    {
        [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr hwnd,out uint affinity);

        static bool AllowsPreview(Shot scene)
        {
            uint affinity;
            return (long)scene.Width*scene.Height<=24000000 &&
                GetWindowDisplayAffinity(new IntPtr(scene.Target.Handle),out affinity) && affinity==0;
        }
        // A window marked Sensitive never receives a JPEG. The separate
        // opt-in flow is only for a named image inside one visible document
        // with a verified Edge compositor, no other protected branches and
        // no overlapping field. Never export the tree or the window title.
        internal static List<Node> ArtworkChoices(Shot scene,CancellationToken stop)
        {
            var choices=ArtworkCandidates(scene,stop);
            if(choices.Count==0)return choices;
            if(!BrowserCompositor(scene.Target,Frames.GetOrCreateValue(scene).Panes))
                choices.Clear();
            Guard(scene,stop);
            return choices;
        }

        // The capture path itself verifies the compositor immediately before
        // PrintWindow. Candidates alone never permit capture or disclosure.
        static List<Node> ArtworkCandidates(Shot scene,CancellationToken stop)
        {
            var empty=new List<Node>();
            Frame frame;
            if(!scene.Sensitive || scene.Jpeg!=null || !Frames.TryGetValue(scene,out frame) ||
                frame.NoArtwork || frame.Incomplete || frame.Panes.Count!=1 || frame.DocumentImages.Count==0 ||
                !scene.Target.Name.Equals("msedge",StringComparison.OrdinalIgnoreCase))return empty;
            var docs=scene.Nodes.Where(n=>n.Role=="document").ToList();
            if(docs.Count!=1 || docs[0].Editable || docs[0].ValueClipped || docs[0].ValueHash==null ||
                string.IsNullOrWhiteSpace(docs[0].Value))return empty;
            var doc=docs[0];
            var choices=scene.Nodes.Where(n=>frame.DocumentImages.Contains(n.Id) && n.Enabled &&
                n.W>=48 && n.H>=48 && n.W<=4096 && n.H<=4096 && (long)n.W*n.H<=4000000 &&
                n.X>=doc.X && n.Y>=doc.Y && n.X+n.W<=doc.X+doc.W && n.Y+n.H<=doc.Y+doc.H &&
                !scene.Nodes.Any(o=>o!=n && o!=doc &&
                    n.X<o.X+o.W && n.X+n.W>o.X && n.Y<o.Y+o.H && n.Y+n.H>o.Y)).ToList();
            if(choices.Count==0)return empty;
            stop.ThrowIfCancellationRequested();
            return AllowsPreview(scene)?choices:empty;
        }

        // PrintWindow ignores the DC origin and clip on some GPUs. After
        // explicit local-render permission, use the captured window's physical
        // coordinates. Only the selected region may be encoded or retained.
        static Bitmap CropPicture(Shot scene,Node image,CancellationToken stop,Action beforePrint=null)
        {
            var area=new Rectangle(image.X,image.Y,image.W,image.H);
            Guard(scene,stop);
            if(!AllowsPreview(scene) || !new Rectangle(0,0,scene.Width,scene.Height).Contains(area))
                throw new InvalidOperationException("此窗口不支持本机预览。 Local preview unavailable.");
            using(var bitmap=new Bitmap(scene.Width,scene.Height,PixelFormat.Format32bppRgb))
            using(var g=Graphics.FromImage(bitmap)) {
                g.Clear(Color.Black);
                try {
                    Guard(scene,stop);
                    if(!AllowsPreview(scene) || !BrowserCompositor(scene.Target,Frames.GetOrCreateValue(scene).Panes))
                        throw new InvalidOperationException("窗口已变化。 Window changed.");
                    if(beforePrint!=null)beforePrint();
                    stop.ThrowIfCancellationRequested();
                    IntPtr dc=g.GetHdc();
                    try {
                        if(!PrintWindow(new IntPtr(scene.Target.Handle),dc,2))
                            throw new InvalidOperationException("窗口未允许预览。 Preview unavailable.");
                    } finally {g.ReleaseHdc(dc);}
                    Guard(scene,stop);
                    return bitmap.Clone(area,PixelFormat.Format32bppRgb);
                } finally { g.Clear(Color.Black); }
            }
        }

        internal static bool HasDetail(Bitmap region)
        {
            var first=region.GetPixel(0,0);
            int distinct=0;
            for(int y=0;y<region.Height;y+=Math.Max(1,region.Height/90))
                for(int x=0;x<region.Width;x+=Math.Max(1,region.Width/90)) {
                    var p=region.GetPixel(x,y);
                    if(Math.Abs(p.R-first.R)+Math.Abs(p.G-first.G)+Math.Abs(p.B-first.B)>60 && ++distinct>=12)
                        return true;
                }
            return false;
        }
        static void VerifyArtwork(Shot approved,Node image,Shot now,CancellationToken stop)
        {
            var match=ArtworkChoices(now,stop).SingleOrDefault(n=>n.Id==image.Id);
            var doc=approved.Nodes.Single(n=>n.Role=="document");
            if(!SameSurface(approved,now) || !Rules.StillBound(approved,now,new Step {Id=image.Id}) ||
                !Rules.StillBound(approved,now,new Step{Id=doc.Id}) ||
                !SameReference(Reference(approved,doc.Id),Reference(now,doc.Id)) ||
                !Rules.SameControl(image,match) ||
                !SameReference(Reference(approved,image.Id),Reference(now,match.Id)))
                throw new InvalidOperationException("网页图片已变化。 The picture changed.");
            GuardElement(now,Reference(now,match.Id).Element,stop);
        }

        internal static byte[] ReadArtwork(Shot approved,Node image,CancellationToken stop)
        {
            if(image==null || !approved.Nodes.Contains(image) || image.Role!="image")
                throw new InvalidOperationException("Choose a picture first.");
            using(new PhysicalPixels()) {
                var current=ReadTree(approved.Target,stop,null,true,true);
                VerifyArtwork(approved,image,current,stop);
                using(var picture=CropPicture(current,image,stop)) {
                    if(!HasDetail(picture))
                        throw new InvalidOperationException("图片为空或内容不足。 The picture is blank or lacks detail.");
                    VerifyArtwork(approved,image,ReadTree(approved.Target,stop,null,true,true),stop);
                    using(var stream=new MemoryStream()) {
                        picture.Save(stream,ImageFormat.Jpeg);
                        return stream.ToArray();
                    }
                }
            }
        }
    }
}
