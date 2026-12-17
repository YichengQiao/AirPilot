using System;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        static partial void ArtworkStage(string step,long timestamp);
        // Called only after the caller has obtained consent to follow this
        // particular picture. Preparing the reader does not take a screenshot.
        internal static Func<CancellationToken,byte[]> ArtworkWatch(Shot approved,Node image,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            try {
                using(new PhysicalPixels()) {
                    if(approved==null || image==null || !approved.Nodes.Contains(image) ||
                        !ArtworkChoices(approved,stop).Contains(image))throw ArtworkChanged();
                    var source=new ArtworkSource(approved,image);
                    source.CheckInitial(approved,image,stop);
                    return source.Read;
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception e) { OnGuideCheck(e.GetType().Name);stop.ThrowIfCancellationRequested(); throw ArtworkChanged(); }
        }

        static InvalidOperationException ArtworkChanged([System.Runtime.CompilerServices.CallerLineNumber] int line=0)
        {
            OnGuideCheck("Picture check "+line);
            return new InvalidOperationException("无法继续核实网页图片，请重新选择。 The picture cannot be verified. Select it again.");
        }

        // The delegate retains the selected window and a digest of its
        // bindings. Never retain a Shot, UIA provider, page field or JPEG.
        sealed class ArtworkSource
        {
            readonly Target target;
            readonly byte[] binding;
            readonly string imageKey;
            readonly NativeRect box;
            readonly PointPx center;
            readonly IntPtr pane;
            int state; // 0 ready, 1 reading, 2 revoked

            internal ArtworkSource(Shot scene,Node image)
            {
                var t=scene.Target;
                target=new Target { Pid=t.Pid,Born=t.Born,Handle=t.Handle,Name=t.Name,Title=t.Title };
                binding=Fingerprint(scene,image);
                imageKey=image.RuntimeKey;
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame))throw ArtworkChanged();
                pane=new IntPtr(frame.Panes.Single().Item2);
                int left=checked(scene.Left+image.X),top=checked(scene.Top+image.Y);
                box=new NativeRect { Left=left,Top=top,Right=checked(left+image.W),Bottom=checked(top+image.H) };
                center=new PointPx(left+image.W/2,top+image.H/2);
            }

            static void WriteNode(BinaryWriter writer,Shot scene,Node node,string tabTitle=null)
            {
                var anchor=Reference(scene,node.Id);
                if(anchor.RuntimeId==null || anchor.RuntimeId.Length==0 ||
                    node.RuntimeKey!=string.Join(",",anchor.RuntimeId) ||
                    scene.Nodes.Count(n=>n.RuntimeKey==node.RuntimeKey)!=1)throw ArtworkChanged();
                // IDs and tab strip positions may change as siblings appear.
                // Their runtime identities and content geometry stay bound.
                writer.Write(node.RuntimeKey); writer.Write(node.Role);
                writer.Write(StableTabName(node.Name,tabTitle)); writer.Write(node.Enabled); writer.Write(node.Editable);
                if(node.Role!="tabitem") {
                    writer.Write(node.X); writer.Write(node.Y); writer.Write(node.W); writer.Write(node.H);
                }
            }

            // A title and an address may both be identical on two tabs.
            // Bind the selected tab and document runtime IDs independently.
            static byte[] Fingerprint(Shot scene,Node image)
            {
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame) || frame.NoArtwork || frame.Incomplete ||
                    !scene.Sensitive || scene.Jpeg!=null || frame.Panes.Count!=1 ||
                    frame.SelectedBrowserTab<=0 || frame.Root==null || frame.Root.Length==0 ||
                    string.IsNullOrEmpty(scene.Surface) || frame.Caption!=scene.Target.Title ||
                    image==null || image.Role!="image" || !frame.DocumentImages.Contains(image.Id) ||
                    !image.Enabled || string.IsNullOrWhiteSpace(image.Name) ||
                    image.Name.EndsWith("…",StringComparison.Ordinal) || SecretLabel.IsMatch(image.Name))
                    throw ArtworkChanged();
                var tab=scene.Nodes.Single(n=>n.Id==frame.SelectedBrowserTab);
                var doc=scene.Nodes.Single(n=>n.Role=="document");
                var address=Reference(scene,doc.Id).ValueDigest;
                if(tab.Role!="tabitem" || !frame.Pages.Contains("tab:"+tab.RuntimeKey) ||
                    !frame.Pages.Contains("doc:"+doc.RuntimeKey) || doc.Editable || doc.ValueClipped ||
                    address==null || !Digest(doc.Value).SequenceEqual(address) || DriveOrigin(doc.Value)==null ||
                    doc.ValueHash!=Convert.ToBase64String(address) || !frame.Pages.Contains("address:"+doc.ValueHash))
                    throw ArtworkChanged();
                using(var stream=new MemoryStream())
                using(var writer=new BinaryWriter(stream,new UnicodeEncoding(false,false,true)))
                using(var hash=SHA256.Create()) {
                    writer.Write(scene.Target.Pid); writer.Write(scene.Target.Handle); writer.Write(scene.Target.Born);
                    writer.Write(scene.Target.Name); writer.Write(scene.Target.Title); writer.Write(scene.Surface);
                    writer.Write(frame.Class); writer.Write(string.Join(",",frame.Root));
                    writer.Write(frame.Panes[0].Item1); writer.Write(frame.Panes[0].Item2);
                    writer.Write(scene.Left); writer.Write(scene.Top); writer.Write(scene.Width); writer.Write(scene.Height);
                    WriteNode(writer,scene,tab,doc.Name); WriteNode(writer,scene,doc); WriteNode(writer,scene,image);
                    writer.Write(address); writer.Flush();
                    return hash.ComputeHash(stream.GetBuffer(),0,(int)stream.Length);
                }
            }

            // The full UIA walk detects new password branches, overlaps and
            // incomplete trees even when the picture itself has not changed.
            Shot Inspect(CancellationToken stop,out Node image,bool beforeCapture)
            {
                var current=ReadTree(target,stop,null,true,true);
                ArtworkStage("tree",Stopwatch.GetTimestamp());
                var candidates=beforeCapture?ArtworkCandidates(current,stop):ArtworkChoices(current,stop);
                image=candidates.SingleOrDefault(n=>n.RuntimeKey==imageKey);
                if(!binding.SequenceEqual(Fingerprint(current,image)))throw ArtworkChanged();
                ArtworkStage("choices",Stopwatch.GetTimestamp());
                return current;
            }

            // Walk each ancestry once with one property request per level.
            // Do not cache text or values. Check only the selected document's
            // read-only URL, after verifying its ancestry to the original root.
            static bool VisibleDocument(Shot scene,Frame frame,Node doc,Anchor anchor,CancellationToken stop)
            {
                var tab=Reference(scene,frame.SelectedBrowserTab);
                var document=Reference(scene,doc.Id);
                var fields=new CacheRequest { TreeScope=TreeScope.Element };
                fields.Add(AutomationElement.ProcessIdProperty);
                fields.Add(AutomationElement.IsPasswordProperty);
                fields.Add(AutomationElement.IsOffscreenProperty);
                fields.Add(AutomationElement.NativeWindowHandleProperty);
                fields.Add(AutomationElement.ControlTypeProperty);
                AutomationElement page=null;
                foreach(var branch in new[]{tab,anchor}) {
                    var item=branch.Element.GetUpdatedCache(fields);
                    bool root=false;
                    for(int depth=0;item!=null && depth<=60;depth++) {
                        stop.ThrowIfCancellationRequested();
                        var c=item.Cached;
                        if(c.ProcessId!=scene.Target.Pid || c.IsPassword || c.IsOffscreen)return false;
                        if(depth==0 && !item.GetRuntimeId().SequenceEqual(branch.RuntimeId))return false;
                        if(c.NativeWindowHandle!=0) {
                            var h=new IntPtr(c.NativeWindowHandle);
                            if(!Owned(h,scene.Target))return false;
                            if(h.ToInt64()==scene.Target.Handle) {
                                root=item.GetRuntimeId().SequenceEqual(frame.Root);break;
                            }
                        }
                        if(c.ControlType==ControlType.Document) {
                            if(branch!=anchor || page!=null || !item.GetRuntimeId().SequenceEqual(document.RuntimeId))
                                return false;
                            page=item;
                        }
                        item=TreeWalker.RawViewWalker.GetParent(item,fields);
                    }
                    if(!root)return false;
                }
                if(page==null || document.ValueDigest==null || page.Current.IsPassword)return false;
                var selected=Pattern<SelectionItemPattern>(tab.Element,SelectionItemPattern.Pattern);
                if(selected==null || !selected.Current.IsSelected)return false;
                var address=Pattern<ValuePattern>(page,ValuePattern.Pattern);
                return address!=null && address.Current.IsReadOnly && !page.Current.IsPassword &&
                    Digest(address.Current.Value).SequenceEqual(document.ValueDigest);
            }

            void CheckVisible(Shot scene,Node image,CancellationToken stop)
            {
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame))throw ArtworkChanged();
                // Do not capture the off-screen part of a picture or a gap
                // between displays. A single monitor must contain the crop.
                var monitor=MonitorFromPoint(new PointPx(box.Left,box.Top),0);
                if(monitor==IntPtr.Zero || MonitorFromPoint(new PointPx(box.Right-1,box.Bottom-1),0)!=monitor)
                    throw ArtworkChanged();
                var anchor=Reference(scene,image.Id);
                var element=anchor.Element;
                var doc=scene.Nodes.Single(n=>n.Role=="document");
                if(!VisibleDocument(scene,frame,doc,anchor,stop) || element.Current.IsPassword ||
                    element.Current.ControlType!=ControlType.Image || !element.Current.IsEnabled ||
                    element.Current.IsOffscreen || !element.GetRuntimeId().SequenceEqual(anchor.RuntimeId) ||
                    (element.Current.Name??"").Trim()!=image.Name || !GuideBox(element,box))throw ArtworkChanged();
                Guard(scene,stop);
                if(!AllowsPreview(scene) || !GuideClear(scene,box,center,pane,stop))throw ArtworkChanged();
                ArtworkStage("visible",Stopwatch.GetTimestamp());
            }

            internal void CheckInitial(Shot approved,Node image,CancellationToken stop)
            {
                var now=ReadTree(target,stop,null,true,true);
                VerifyArtwork(approved,image,now,stop);
                var current=now.Nodes.Single(n=>n.RuntimeKey==imageKey);
                if(!binding.SequenceEqual(Fingerprint(now,current)))throw ArtworkChanged();
                CheckVisible(now,current,stop);
            }

            byte[] Capture(CancellationToken stop)
            {
                Node beforeImage,afterImage;
                ArtworkStage("start",Stopwatch.GetTimestamp());
                var before=Inspect(stop,out beforeImage,true);
                using(var crop=CropPicture(before,beforeImage,stop,()=>CheckVisible(before,beforeImage,stop))) {
                    ArtworkStage("crop",Stopwatch.GetTimestamp());
                    if(!GuideClear(before,box,center,pane,stop) || !HasDetail(crop))throw ArtworkChanged();
                    var after=Inspect(stop,out afterImage,false);
                    CheckVisible(after,afterImage,stop);
                    using(var stream=new MemoryStream()) {
                        try {
                            crop.Save(stream,ImageFormat.Jpeg);
                            Guard(after,stop);
                            if(!AllowsPreview(after) || !GuideClear(after,box,center,pane,stop))throw ArtworkChanged();
                            ArtworkStage("finish",Stopwatch.GetTimestamp());
                            return stream.ToArray();
                        } finally { Array.Clear(stream.GetBuffer(),0,(int)stream.Length); }
                    }
                }
            }

            internal byte[] Read(CancellationToken stop)
            {
                if(Interlocked.CompareExchange(ref state,1,0)!=0)throw ArtworkChanged();
                try {
                    stop.ThrowIfCancellationRequested();
                    byte[] result;
                    using(new PhysicalPixels())result=Capture(stop);
                    if(stop.IsCancellationRequested)Array.Clear(result,0,result.Length);
                    stop.ThrowIfCancellationRequested();
                    Interlocked.Exchange(ref state,0);
                    return result;
                }
                catch(OperationCanceledException) { Interlocked.Exchange(ref state,2); throw; }
                catch(Exception) {
                    Interlocked.Exchange(ref state,2);
                    stop.ThrowIfCancellationRequested();
                    throw ArtworkChanged();
                }
            }
        }
    }
}
