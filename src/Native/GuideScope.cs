using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        static partial void OnGuideCheck(string stage);
        static partial void OnToggleGuideTiming(bool toggle,string stage);
        static bool RejectGuide(string reason)
        {
            OnGuideCheck(reason);
            return false;
        }

        // A marker can cover the target while it is being followed. Never
        // exempt the cockpit, another process's layered window or an old HWND.
        static IntPtr guideOverlay;
        internal static void GuideOverlay(IntPtr handle,bool shown)
        {
            if(handle==IntPtr.Zero)return;
            if(!shown)Interlocked.CompareExchange(ref guideOverlay,IntPtr.Zero,handle);
            else if(Owner(handle)==Self)Interlocked.Exchange(ref guideOverlay,handle);
        }

        static bool GuideLayer(IntPtr hwnd)
        {
            const int flags=0x80000|0x20|0x80|0x08000000; // layered, transparent, tool window, no activate
            return hwnd!=IntPtr.Zero && hwnd==Interlocked.CompareExchange(ref guideOverlay,IntPtr.Zero,IntPtr.Zero) &&
                Owner(hwnd)==Self && (GetWindowLong(hwnd,-20)&flags)==flags;
        }

        // WindowFromPoint alone can skip disabled or click-through windows.
        // Inspect only native geometry above this HWND, never their UIA trees,
        // captions or pixels. Ignore occlusion elsewhere in the application.
        static bool GuideClear(Shot scene,NativeRect box,PointPx center,IntPtr pane,CancellationToken stop)
        {
            var root=new IntPtr(scene.Target.Handle);
            bool found=false;
            EnumWindows(delegate(IntPtr hwnd,IntPtr state) {
                if(stop.IsCancellationRequested)return false;
                if(hwnd==root) { found=true; return false; }
                if(!IsWindowVisible(hwnd) || IsIconic(hwnd) || GuideLayer(hwnd))return true;
                NativeRect r;
                if(!GetWindowRect(hwnd,out r))return false;
                if(r.Left>=box.Right || r.Right<=box.Left || r.Top>=box.Bottom || r.Bottom<=box.Top ||
                    r.Left>=r.Right || r.Top>=r.Bottom)return true;
                int hidden;
                if(DwmGetWindowAttribute(hwnd,14,out hidden,sizeof(int))==0 && hidden!=0)return true;
                OnGuideCheck(Owner(hwnd)==Self?"Panel occlusion":"Other occlusion");
                return false;
            },IntPtr.Zero);
            stop.ThrowIfCancellationRequested();
            if(!found || MonitorFromPoint(center,0)==IntPtr.Zero)return RejectGuide("Occluded or outside monitor");
            IntPtr hit=WindowFromPoint(center);
            return Owned(hit,scene.Target) || GuideLayer(hit) ||
                (pane!=IntPtr.Zero && hit==pane && GetAncestor(hit,2)==root) || RejectGuide("No hit in page");
        }

        // Edge can expose a second D3D pane for a translation bubble. It
        // must belong to the same verified GPU process, be a direct child
        // of the browser's own separate popup and leave the marker clear.
        static bool GuideCompositor(Target t,Frame frame,NativeRect box,out IntPtr pane)
        {
            pane=IntPtr.Zero;
            if(frame.Panes.Count<1 || frame.Panes.Count>2)return false;
            var root=new IntPtr(t.Handle);
            var main=frame.Panes.SingleOrDefault(p=>GetAncestor(new IntPtr(p.Item2),1)==root);
            if(main==null || !VerifiedSurface(t,new[]{main},box))return false;
            pane=new IntPtr(main.Item2);
            foreach(var p in frame.Panes) {
                if(p==main)continue;
                var h=new IntPtr(p.Item2);
                var popup=GetAncestor(h,2);
                NativeRect r;
                if(p.Item1!=main.Item1 || Owner(h)!=main.Item1 || popup==IntPtr.Zero || popup==root ||
                    Owner(popup)!=t.Pid || GetAncestor(popup,3)!=root || GetAncestor(h,1)!=popup ||
                    WindowClass(h)!="Intermediate D3D Window" || !IsWindowVisible(h) ||
                    !GetWindowRect(popup,out r) || (r.Left<box.Right && r.Right>box.Left &&
                        r.Top<box.Bottom && r.Bottom>box.Top))return false;
            }
            return true;
        }

        // Verify the current page via the selected tab and document anchors.
        // The snapshot's DocumentControls index intentionally contains only
        // Drive fields/buttons. Follow can also guide checkboxes and links, so
        // prove document ancestry directly, without expanding that index.
        static bool GuidePage(Shot scene,Frame frame,Node node,Anchor anchor,NativeRect box,CancellationToken stop,
            out IntPtr pane,bool fieldEdit=false)
        {
            pane=IntPtr.Zero;
            bool edge=string.Equals(scene.Target.Name,"msedge",StringComparison.OrdinalIgnoreCase);
            if(!edge && !string.Equals(scene.Target.Name,"chrome",StringComparison.OrdinalIgnoreCase))
                return !scene.Sensitive && frame.Panes.Count==0;
            var docs=scene.Nodes.Where(n=>n.Role=="document").ToArray();
            if(frame.SelectedBrowserTab<=0 || docs.Length!=1)return RejectGuide("Tab or document count");
            var doc=docs[0];
            if(doc.Editable || doc.ValueClipped || doc.ValueHash==null || DriveOrigin(doc.Value)==null ||
                node.X<doc.X || node.Y<doc.Y || node.X+node.W>doc.X+doc.W || node.Y+node.H>doc.Y+doc.H)
                return RejectGuide("Document address or bounds");
            if(scene.Sensitive) {
                if(!edge || scene.Jpeg!=null)return RejectGuide("Protected browser");
                if(frame.ToggleOnly) {
                    // One fresh proof must cover the entire renderer and this
                    // box. A live checkbox cannot coexist with any popup.
                    AutomationElement page=null;
                    if(!VerifiedSurface(scene.Target,frame.Panes,box,
                        ()=>GuideDocument(scene,frame,doc,anchor,stop,p=>page=p)))return RejectGuide("Checkbox surface");
                    OnToggleGuideTiming(true,"surface-checked");
                    // The signature check can take longer than the ancestry
                    // walk. Read the selected tab and URL only after joining.
                    stop.ThrowIfCancellationRequested();
                    pane=new IntPtr(frame.Panes.Single().Item2);
                    return page!=null && GuideSelected(Reference(scene,frame.SelectedBrowserTab).Element) &&
                        GuideAddress(page,Reference(scene,doc.Id));
                } else if(fieldEdit) {
                    // Recheck ownership after binding. A popup elsewhere in
                    // the same browser can also invalidate an approved edit.
                    if(!BrowserCompositor(scene.Target,frame.Panes))return RejectGuide("Edit surface");
                    pane=new IntPtr(frame.Panes.Single().Item2);
                } else if(!GuideCompositor(scene.Target,frame,box,out pane))
                    return RejectGuide("Drawing surface or browser popup");
            } else if(frame.Panes.Count!=0)return false;
            return GuideDocument(scene,frame,doc,anchor,stop);
        }

        static bool GuideSelected(AutomationElement tab)
        {
            var selected=Pattern<SelectionItemPattern>(tab,SelectionItemPattern.Pattern);
            return (selected!=null && selected.Current.IsSelected) || RejectGuide("Tab selection");
        }

        static bool GuideAddress(AutomationElement current,Anchor document)
        {
            var address=Pattern<ValuePattern>(current,ValuePattern.Pattern);
            return (address!=null && address.Current.IsReadOnly && !current.Current.IsPassword &&
                Digest(address.Current.Value).SequenceEqual(document.ValueDigest)) || RejectGuide("Document URL");
        }

        // The optional hand-off stays on this MTA thread inside GuidePage.
        // Capture callers must apply their own stricter compositor policy.
        static bool GuideDocument(Shot scene,Frame frame,Node doc,Anchor anchor,CancellationToken stop,
            Action<AutomationElement> checkedPage=null)
        {
            stop.ThrowIfCancellationRequested();
            var tab=Reference(scene,frame.SelectedBrowserTab).Element;
            if(!SafeElement(tab,scene.Target))return RejectGuide("Tab ownership");
            OnToggleGuideTiming(frame.ToggleOnly,"tab-owned");
            if(checkedPage==null && !GuideSelected(tab))return false;
            var document=Reference(scene,doc.Id);
            var current=anchor.Element;
            var request=AncestorRequest(true);
            if(frame.ToggleOnly) {
                // Include every HWND from the checkbox to the document in
                // this same live raw-view walk. SafeElement continues from
                // the document to the root with the remaining depth budget.
                request.Add(AutomationElement.NativeWindowHandleProperty);
                current=current.GetUpdatedCache(request);
                var leaf=current.Cached;
                if(leaf.ProcessId!=scene.Target.Pid || leaf.IsPassword || leaf.IsOffscreen ||
                    leaf.ControlType!=ControlType.CheckBox || !current.GetRuntimeId().SequenceEqual(anchor.RuntimeId) ||
                    (leaf.NativeWindowHandle!=0 && !Owned(new IntPtr(leaf.NativeWindowHandle),scene.Target)))
                    return RejectGuide("Checkbox ownership");
                OnToggleGuideTiming(true,"leaf-owned");
            }
            for(int depth=0;depth<60;depth++) {
                stop.ThrowIfCancellationRequested();
                current=TreeWalker.RawViewWalker.GetParent(current,request);
                if(current==null)return RejectGuide("Missing control ancestor");
                var c=current.Cached;
                if(c.ProcessId!=scene.Target.Pid || c.IsPassword || c.IsOffscreen)return RejectGuide("Protected or hidden ancestor");
                if(frame.ToggleOnly && c.NativeWindowHandle!=0 && !Owned(new IntPtr(c.NativeWindowHandle),scene.Target))
                    return RejectGuide("Checkbox parent");
                if(c.ControlType!=ControlType.Document)continue;
                if(!current.GetRuntimeId().SequenceEqual(document.RuntimeId) || document.ValueDigest==null ||
                    !SafeElement(current,scene.Target,frame.ToggleOnly?59-depth:60))return RejectGuide("Document identity");
                if(checkedPage==null)return GuideAddress(current,document);
                checkedPage(current);
                return true;
            }
            return false;
        }

        static bool GuideBox(AutomationElement element,NativeRect box)
        {
            return GuideBounds(element.Current.BoundingRectangle,box);
        }

        static bool GuideBounds(System.Windows.Rect r,NativeRect box)
        {
            return !r.IsEmpty && Math.Floor(r.Left)==box.Left && Math.Floor(r.Top)==box.Top &&
                Math.Ceiling(r.Right)==box.Right && Math.Ceiling(r.Bottom)==box.Bottom;
        }

        static CacheRequest ToggleBoxRequest()
        {
            var fields=AncestorRequest(true);
            fields.Add(AutomationElement.IsEnabledProperty);
            fields.Add(AutomationElement.BoundingRectangleProperty);
            return fields;
        }

        static bool FreshToggleBox(Shot scene,Anchor anchor,NativeRect box,CacheRequest fields)
        {
            var fresh=anchor.Element.GetUpdatedCache(fields);
            var c=fresh.Cached;
            return c.ProcessId==scene.Target.Pid && !c.IsPassword && c.IsEnabled && !c.IsOffscreen &&
                c.ControlType==ControlType.CheckBox && fresh.GetRuntimeId().SequenceEqual(anchor.RuntimeId) &&
                GuideBounds(c.BoundingRectangle,box);
        }

        static bool GuideTarget(Shot scene,int id,out Frame frame,out Node node,out Anchor anchor)
        {
            frame=null;node=null;anchor=null;
            if(scene==null || scene.Target==null || id<=0 || !Frames.TryGetValue(scene,out frame) ||
                frame.Incomplete || frame.NoArtwork || frame.Caption!=scene.Target.Title ||
                !frame.Anchors.TryGetValue(id,out anchor) || anchor.RuntimeId==null)return false;
            node=scene.Nodes.SingleOrDefault(n=>n.Id==id);
            if(node==null || !node.Enabled || string.IsNullOrWhiteSpace(node.Name) ||
                node.Name.EndsWith("…",StringComparison.Ordinal) || SecretLabel.IsMatch(node.Name) ||
                Rules.Restricted(new Step { Op="click" },node) || node.RuntimeKey!=string.Join(",",anchor.RuntimeId) ||
                node.W<=0 || node.H<=0 || node.X<0 || node.Y<0 || node.X>scene.Width-node.W ||
                node.Y>scene.Height-node.H)return false;
            switch(node.Role) {
                case "field": case "button": case "checkbox": case "radio": case "combobox":
                case "link": case "listitem": case "tabitem": return true;
                case "document": return node.Editable;
                default:return false;
            }
        }

        static NativeRect GuideRect(Shot scene,Node node)
        {
            var box=new NativeRect { Left=checked(scene.Left+node.X),Top=checked(scene.Top+node.Y) };
            box.Right=checked(box.Left+node.W);box.Bottom=checked(box.Top+node.H);
            return box;
        }

        static bool GuideControl(Shot scene,Node node,Anchor anchor,NativeRect box,IntPtr pane,CancellationToken stop,
            bool branchVerified=false)
        {
            var center=new PointPx(box.Left+node.W/2,box.Top+node.H/2);
            if(!GuideClear(scene,box,center,pane,stop))return RejectGuide("Occlusion");
            OnToggleGuideTiming(branchVerified,"front-clear");
            var element=anchor.Element;
            CacheRequest fields=null;
            if(branchVerified) {
                Guard(scene,stop);
                // Refresh geometry and guards together on the one identified
                // checkbox, then query its name only after the guards pass.
                fields=ToggleBoxRequest();
                if(!FreshToggleBox(scene,anchor,box,fields))return false;
                OnToggleGuideTiming(true,"front-box");
            } else {
                GuardElement(scene,element,stop);
                var c=element.Current;
                if(c.IsPassword || Role(c.ControlType)!=node.Role || !GuideBox(element,box) ||
                    !element.GetRuntimeId().SequenceEqual(anchor.RuntimeId))return false;
            }
            if((element.Current.Name??"").Trim()!=node.Name)return false;
            var edit=EditHandle(element,scene.Target);
            if(edit!=IntPtr.Zero && ProtectedEdit(edit))return false;
            OnToggleGuideTiming(branchVerified,"name-checked");
            // Ask this element for a visible point. Do not resolve a
            // desktop point to an arbitrary application's UIA element.
            System.Windows.Point point;
            if(!element.TryGetClickablePoint(out point) || !(point.X>=box.Left && point.X<box.Right &&
                point.Y>=box.Top && point.Y<box.Bottom))return RejectGuide("Clickable point");
            OnToggleGuideTiming(branchVerified,"point-checked");
            stop.ThrowIfCancellationRequested();
            CheckCopySource(scene.Target);
            Guard(scene,stop);
            if(branchVerified) {
                OnToggleGuideTiming(true,"window-checked");
                if(!FreshToggleBox(scene,anchor,box,fields))return false;
                OnToggleGuideTiming(true,"back-box");
                return GuideClear(scene,box,center,pane,stop);
            }
            return !element.Current.IsPassword && !element.Current.IsOffscreen && element.Current.IsEnabled &&
                GuideBox(element,box) && GuideClear(scene,box,center,pane,stop);
        }

        // The caller supplies a fresh, authorized snapshot on each tick. No
        // saved coordinates, second tree capture, activation or input lease.
        internal static bool GuideVisible(Shot scene,int id,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            try {
                Frame frame;Node node;
                Anchor anchor;
                if(!GuideTarget(scene,id,out frame,out node,out anchor))return false;
                using(new PhysicalPixels()) {
                    Guard(scene,stop);
                    var box=GuideRect(scene,node);
                    IntPtr pane;
                    if(!GuidePage(scene,frame,node,anchor,box,stop,out pane))return RejectGuide("Page");
                    OnToggleGuideTiming(frame.ToggleOnly,"page-checked");
                    return GuideControl(scene,node,anchor,box,pane,stop,
                        frame.ToggleOnly && scene.Target.Name=="msedge");
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception e) { stop.ThrowIfCancellationRequested(); return RejectGuide(e.GetType().Name); }
        }

        // The shortlist uses only local snapshot data. DocumentControls
        // indexes edits and buttons. For the other roles, the control-view
        // subtree already cached by ReadTree contains the document parent.
        internal static bool TrailCandidate(Shot scene,int id)
        {
            try {
                Frame frame;Node node;Anchor anchor;
                if(!GuideTarget(scene,id,out frame,out node,out anchor) || frame.ArtworkOnly ||
                    frame.Root==null || frame.Root.Length==0 || string.IsNullOrEmpty(scene.Surface) ||
                    anchor.Element==null || anchor.RuntimeId.Length==0 ||
                    !DictationLine.VisibleLine(node.Name,180) || Excluded.Contains(scene.Target.Name))return false;
                string key=node.RuntimeKey;
                if(scene.Nodes.Count(n=>n.RuntimeKey==key)!=1)return false;
                bool edge=string.Equals(scene.Target.Name,"msedge",StringComparison.OrdinalIgnoreCase);
                if(!edge && !string.Equals(scene.Target.Name,"chrome",StringComparison.OrdinalIgnoreCase))
                    return !scene.Sensitive && frame.Panes.Count==0 && frame.SelectedBrowserTab==0 &&
                        frame.Class!="Chrome_WidgetWin_1" && frame.Class!="MozillaWindowClass" &&
                        !scene.Nodes.Any(n=>n.Role=="document" && !n.Editable && DriveOrigin(n.Value)!=null);
                if(frame.SelectedBrowserTab<=0 || (scene.Sensitive?
                    (!edge || scene.Jpeg!=null || frame.Panes.Count<1 || frame.Panes.Count>2):frame.Panes.Count!=0))return false;
                var doc=scene.Nodes.SingleOrDefault(n=>n.Role=="document");
                if(doc==null || doc.Editable || doc.ValueClipped || doc.ValueHash==null || DriveOrigin(doc.Value)==null ||
                    !frame.Pages.Contains("doc:"+doc.RuntimeKey) || !frame.Pages.Contains("address:"+doc.ValueHash) ||
                    node.X<doc.X || node.Y<doc.Y || node.X+node.W>doc.X+doc.W || node.Y+node.H>doc.Y+doc.H)return false;
                if(node.Role=="field" || node.Role=="button")return frame.DocumentControls.Contains(id);
                var document=Reference(scene,doc.Id).Element;
                var current=anchor.Element;
                for(int depth=0;depth<60;depth++) {
                    current=current.CachedParent;
                    if(current==null)return false;
                    if(object.ReferenceEquals(current,document))return true;
                }
                return false;
            }
            catch(Exception) { return false; }
        }

        // One live compositor check covers the whole set. The tab selection,
        // actual ancestry, URL, ownership and visible point remain per-target.
        // No result can be reused as an approval or a later frame's identity.
        internal static bool TrailVisible(Shot scene,int[] ids,CancellationToken stop,Action moved=null)
        {
            stop.ThrowIfCancellationRequested();
            try {
                if(ids==null || ids.Length<2 || ids.Length>6)return false;
                var batch=(int[])ids.Clone();
                if(batch.Distinct().Count()!=batch.Length || !batch.All(id=>TrailCandidate(scene,id)))return false;
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame))return false;
                var nodes=batch.Select(id=>scene.Nodes.Single(n=>n.Id==id)).ToArray();
                var boxes=nodes.Select(n=>GuideRect(scene,n)).ToArray();
                var doc=frame.SelectedBrowserTab==0?null:scene.Nodes.Single(n=>n.Role=="document");
                using(new PhysicalPixels()) {
                    Guard(scene,stop);
                    IntPtr pane=IntPtr.Zero;
                    if(scene.Sensitive) {
                        var bounds=new NativeRect { Left=boxes.Min(b=>b.Left),Top=boxes.Min(b=>b.Top),
                            Right=boxes.Max(b=>b.Right),Bottom=boxes.Max(b=>b.Bottom) };
                        if(!GuideCompositor(scene.Target,frame,bounds,out pane))return RejectGuide("Trail compositor");
                    }
                    for(int i=0;i<nodes.Length;i++) {
                        stop.ThrowIfCancellationRequested();
                        var box=boxes[i];
                        var monitor=MonitorFromPoint(new PointPx(box.Left,box.Top),0);
                        if(monitor==IntPtr.Zero || MonitorFromPoint(new PointPx(box.Right-1,box.Bottom-1),0)!=monitor)
                            return RejectGuide("Trail monitor");
                        var anchor=Reference(scene,batch[i]);
                        if(doc!=null && !GuideDocument(scene,frame,doc,anchor,stop))return RejectGuide("Trail page");
                        if(!GuideControl(scene,nodes[i],anchor,box,pane,stop)) {
                            // A page can reflow between a snapshot and a live
                            // bounding-box check. Keep this frame rejected.
                            if(moved!=null && !GuideBox(anchor.Element,box))moved();
                            return false;
                        }
                    }
                    // A panel can move over the first marker while the last
                    // provider responds. Check the entire set once more.
                    CheckCopySource(scene.Target);
                    Guard(scene,stop);
                    for(int i=0;i<nodes.Length;i++) {
                        var box=boxes[i];
                        var center=new PointPx(box.Left+nodes[i].W/2,box.Top+nodes[i].H/2);
                        if(!GuideClear(scene,box,center,pane,stop))return false;
                    }
                    stop.ThrowIfCancellationRequested();
                    return true;
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception e) { stop.ThrowIfCancellationRequested(); return RejectGuide(e.GetType().Name); }
        }
    }
}
