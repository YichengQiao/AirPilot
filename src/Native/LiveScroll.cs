using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        static partial void OnScrollProvider(bool direct);
        static partial void OnScrollStage(string stage);
        static partial void OnScrollDetail(string stage);

        static InvalidOperationException ScrollChanged([System.Runtime.CompilerServices.CallerLineNumber] int line=0)
        {
            OnGuideCheck("Scroll check "+line);
            return new InvalidOperationException("无法核实滚动区域或位置，已停止。 Cannot verify the scroll area or position. Stopped.");
        }

        // Discovery is read-only. The panel can move clear of the chosen
        // region before the caller requests a zero-step visibility check.
        internal static List<ScrollRegion> ScrollRegions(Shot origin,CancellationToken stop)
        {
            try {
                using(new PhysicalPixels())return ScrollRegion.Find(origin,stop);
            } catch(OperationCanceledException) { throw; }
            catch(Exception e) { OnGuideCheck(e.GetType().Name);stop.ThrowIfCancellationRequested();throw ScrollChanged(); }
        }

        internal static ScrollRegion ScrollStep(ScrollRegion expected,int direction,CancellationToken stop,
            Func<bool> canSend=null,bool checkProvider=false,Action<CancellationToken> beforeBind=null,
            Func<int?> inspectedPair=null)
        {
            try {
                if(expected==null || (checkProvider && direction!=0))throw ScrollChanged();
                if(inspectedPair!=null && (direction!=0 || canSend==null || checkProvider || !expected.WholePage))throw ScrollChanged();
                using(new PhysicalPixels())return expected.Next(direction,stop,canSend,checkProvider,beforeBind,inspectedPair);
            } catch(OperationCanceledException) { throw; }
            catch(Exception e) { OnGuideCheck(e.GetType().Name);stop.ThrowIfCancellationRequested();throw ScrollChanged(); }
        }

        // Record the ancestry from Walk's existing control-view traversal.
        // UIA can expose a fixed sibling over the list in the *same* HWND.
        // A list's own rows may enter or leave its viewport on every step.
        sealed class ScrollIndex
        {
            internal sealed class Item
            {
                internal AutomationElement Element;
                internal bool InDocument;
                internal Item Parent;
                internal bool Contains(Item node)
                {
                    for(;node!=null;node=node.Parent)if(node==this)return true;
                    return false;
                }
            }
            readonly Item[] path=new Item[61]; // same depth limit as Walk
            readonly List<Item> controls=new List<Item>();
            internal readonly List<Item> Areas=new List<Item>();
            internal int Visible;
            internal bool Dialog;

            internal void Visit(AutomationElement e,int depth,bool inDocument,string role)
            {
                var node=path[depth]=new Item { Element=e,Parent=depth==0?null:path[depth-1],InDocument=inDocument };
                if(depth==0 || e.Cached.IsOffscreen)return;
                if(inDocument && e.Cached.ControlType==ControlType.Window)Dialog=true;
                if(object.Equals(e.GetCachedPropertyValue(AutomationElement.IsScrollPatternAvailableProperty,true),true))
                    Areas.Add(node);
                switch(role) {
                    case "field": case "button": case "checkbox": case "combobox": case "radio":
                    case "link": case "menuitem": case "listitem": case "treeitem": case "slider":
                    case "tabitem": case "spinner": controls.Add(node);break;
                }
            }

            internal bool Uncovered(Item area)
            {
                var box=area.Element.Cached.BoundingRectangle;
                foreach(var control in controls) {
                    var other=control.Element.Cached.BoundingRectangle;
                    if(other.IsEmpty || other.Width<=0 || other.Height<=0 || other.Left>=box.Right ||
                        other.Right<=box.Left || other.Top>=box.Bottom || other.Bottom<=box.Top)continue;
                    if(!area.Contains(control) && !control.Contains(area))return false;
                }
                return true;
            }
        }

        // Each returned token is good for one check or step. Never infer a
        // scroll target from the pointer, focus, a child label or a node ID.
        internal sealed class ScrollRegion
        {
            internal Shot Scene { get; private set; }
            internal string Name { get; private set; }
            internal bool WholePage { get; private set; }
            internal double Position { get; private set; }
            internal Node Box { get { return new Node { Name=Name,Role="region",Enabled=true,
                X=rect.Left-Scene.Left,Y=rect.Top-Scene.Top,W=rect.Right-rect.Left,H=rect.Bottom-rect.Top }; } }

            static readonly int[] EdgePollDelays={5,5,10,20,40,70};
            readonly AutomationElement element;
            readonly NativeRect rect;
            readonly ControlType kind;
            readonly string key,parent,automationId;
            readonly double view,horizontal;
            int consumed;

            ScrollRegion(Shot scene,AutomationElement e,string name,ScrollPattern pattern,NativeRect box,string owner)
            {
                Scene=scene;Name=name;element=e;rect=box;
                kind=e.Cached.ControlType;
                key=Identity(e);
                WholePage=scene.Target.Name=="msedge" && kind==ControlType.Document &&
                    scene.Nodes.Single(n=>n.Role=="document").RuntimeKey==key;
                parent=owner;
                automationId=e.Current.AutomationId;
                var c=pattern.Current;
                Position=c.VerticalScrollPercent;
                view=c.VerticalViewSize;
                horizontal=c.HorizontalScrollPercent;
                if(!(Position>=0 && Position<=100 && view>0 && view<100) ||
                    !(horizontal==ScrollPattern.NoScroll || (horizontal>=0 && horizontal<=100)))throw ScrollChanged();
            }

            static string Identity(AutomationElement e)
            {
                if(e==null)throw ScrollChanged();
                var id=e.GetRuntimeId();
                if(id==null || id.Length==0)throw ScrollChanged();
                return string.Join(",",id);
            }

            static Frame Scope(Shot scene)
            {
                Frame f;
                if(scene==null || scene.Target==null || string.IsNullOrEmpty(scene.Surface) ||
                    !Frames.TryGetValue(scene,out f) || f.Incomplete || f.NoArtwork ||
                    f.Caption!=scene.Target.Title || f.Root==null || f.Root.Length==0)throw ScrollChanged();
                if(scene.Target.Name!="msedge") {
                    if(scene.Sensitive || f.Panes.Count!=0 || f.SelectedBrowserTab!=0 ||
                        scene.Nodes.Any(n=>n.Role=="document" && DriveOrigin(n.Value)!=null))throw ScrollChanged();
                } else {
                    var doc=scene.Nodes.Single(n=>n.Role=="document");
                    var tab=scene.Nodes.Single(n=>n.Role=="tabitem" && n.Id==f.SelectedBrowserTab);
                    if(doc.Editable || doc.ValueClipped || DriveOrigin(doc.Value)==null ||
                        doc.ValueHash!=Convert.ToBase64String(Digest(doc.Value)) ||
                        !f.Pages.Contains("address:"+doc.ValueHash) || !f.Pages.Contains("doc:"+doc.RuntimeKey) ||
                        !f.Pages.Contains("tab:"+tab.RuntimeKey) ||
                        (scene.Sensitive?(scene.Jpeg!=null || f.Panes.Count!=1):f.Panes.Count!=0))throw ScrollChanged();
                }
                return f;
            }

            static bool Container(ControlType type)
            {
                return type==ControlType.List || type==ControlType.Tree || type==ControlType.Table ||
                    type==ControlType.DataGrid || type==ControlType.Document || type==ControlType.Group ||
                    type==ControlType.Pane || type==ControlType.Custom;
            }

            // Fetch the security metadata for one ancestor in one call.
            // Neither names nor values are requested on unverified branches.
            static string Branch(Shot scene,Frame frame,AutomationElement source,string documentKey,
                CancellationToken stop,out AutomationElement document)
            {
                var fields=new CacheRequest { TreeScope=TreeScope.Element };
                fields.Add(AutomationElement.ProcessIdProperty);
                fields.Add(AutomationElement.NativeWindowHandleProperty);
                fields.Add(AutomationElement.IsPasswordProperty);
                fields.Add(AutomationElement.IsOffscreenProperty);
                fields.Add(AutomationElement.ControlTypeProperty);
                string parentKey=null;
                document=null;
                var item=source.GetUpdatedCache(fields);
                for(int depth=0;item!=null && depth<=60;depth++) {
                    stop.ThrowIfCancellationRequested();
                    var c=item.Cached;
                    if(c.ProcessId!=scene.Target.Pid || c.IsPassword || c.IsOffscreen)throw ScrollChanged();
                    if(depth==1)parentKey=Identity(item);
                    if(c.ControlType==ControlType.Document && scene.Target.Name=="msedge") {
                        if(document!=null || Identity(item)!=documentKey)throw ScrollChanged();
                        document=item;
                    }
                    if(c.NativeWindowHandle!=0) {
                        var h=new IntPtr(c.NativeWindowHandle);
                        if(!Owned(h,scene.Target))throw ScrollChanged();
                        if(h.ToInt64()==scene.Target.Handle) {
                            if(parentKey==null || !item.GetRuntimeId().SequenceEqual(frame.Root) ||
                                (documentKey!=null && document==null))throw ScrollChanged();
                            return parentKey;
                        }
                    }
                    item=TreeWalker.RawViewWalker.GetParent(item,fields);
                }
                throw ScrollChanged();
            }

            internal static List<ScrollRegion> Find(Shot origin,CancellationToken stop)
            {
                stop.ThrowIfCancellationRequested();
                var before=Scope(origin);
                Guard(origin,stop);
                // As for local picture checks, omit edit values and visit
                // protected branches only far enough to reject the tree.
                var scene=ReadTree(origin.Target,stop,copySource:true,artworkOnly:true,scrollRegions:true);
                OnScrollStage("tree");
                var f=Scope(scene);
                if(!SameSurface(origin,scene) || origin.Left!=scene.Left || origin.Top!=scene.Top ||
                    origin.Width!=scene.Width || origin.Height!=scene.Height || origin.Sensitive!=scene.Sensitive ||
                    !before.Panes.SequenceEqual(f.Panes) || f.Scroll==null || f.Scroll.Dialog)throw ScrollChanged();
                var doc=scene.Target.Name=="msedge"?scene.Nodes.Single(n=>n.Role=="document"):null;
                if(scene.Sensitive && !BrowserCompositor(scene.Target,f.Panes))throw ScrollChanged();
                OnScrollStage("surface");
                var list=new List<ScrollRegion>();
                var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var duplicates=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var item in f.Scroll.Areas) {
                    stop.ThrowIfCancellationRequested();
                    var e=item.Element;
                    var c=e.Cached;
                    if((doc!=null && !item.InDocument) || !Container(c.ControlType))continue;
                    var pattern=Pattern<ScrollPattern>(e,ScrollPattern.Pattern);
                    if(pattern==null || !pattern.Current.VerticallyScrollable)continue;
                    AutomationElement page;
                    string owner=Branch(scene,f,e,doc==null?null:doc.RuntimeKey,stop,out page);
                    if(e.Current.IsPassword)throw ScrollChanged();
                    var name=(e.Current.Name??"").Trim();
                    if(!DictationLine.VisibleLine(name,180) || name.EndsWith("…",StringComparison.Ordinal) ||
                        SecretLabel.IsMatch(name) || Rules.Restricted(new Step { Op="scroll" },new Node { Name=name }))continue;
                    // A disabled or partially clipped namesake is still
                    // ambiguous, even though we would never offer it.
                    string normalized=name.Normalize(NormalizationForm.FormKC);
                    if(!names.Add(normalized))duplicates.Add(normalized);
                    var r=c.BoundingRectangle;
                    if(!c.IsEnabled || r.IsEmpty || r.Width<1 || r.Height<2 || r.Left<scene.Left || r.Top<scene.Top ||
                        r.Right>scene.Left+scene.Width || r.Bottom>scene.Top+scene.Height)continue;
                    var box=new NativeRect { Left=(int)Math.Floor(r.Left),Top=(int)Math.Floor(r.Top),
                        Right=(int)Math.Ceiling(r.Right),Bottom=(int)Math.Ceiling(r.Bottom) };
                    if(doc!=null) {
                        if(box.Left<scene.Left+doc.X || box.Top<scene.Top+doc.Y ||
                            box.Right>scene.Left+doc.X+doc.W || box.Bottom>scene.Top+doc.Y+doc.H)continue;
                    }
                    if(!f.Scroll.Uncovered(item)) { OnGuideCheck("Overlapping control outside scroll area");continue; }
                    list.Add(new ScrollRegion(scene,e,name,pattern,box,owner));
                }
                Guard(scene,stop);
                return list.Where(x=>!duplicates.Contains(x.Name.Normalize(NormalizationForm.FormKC))).ToList();
            }

            // The same branch walk proves the native root, direct parent and
            // active document. Never look up a target through a screen point.
            bool CheckPage(Frame frame,CancellationToken stop,Func<bool> observe)
            {
                var doc=Scene.Target.Name=="msedge"?Scene.Nodes.Single(n=>n.Role=="document"):null;
                AutomationElement page,unused;
                if(Branch(Scene,frame,element,doc==null?null:doc.RuntimeKey,stop,out page)!=parent)throw ScrollChanged();
                OnScrollDetail("area-branch");
                if(doc==null)return observe==null;
                var tab=Reference(Scene,frame.SelectedBrowserTab);
                Branch(Scene,frame,tab.Element,null,stop,out unused);
                OnScrollDetail("tab-branch");
                // Chromium can render while we prove both ancestries after a
                // write. No waiting inside this check. Read the selected tab,
                // URL, geometry and final position *after* observing the echo.
                bool reached=observe==null || observe();
                if(observe!=null)Guard(Scene,stop);
                if(!tab.Element.GetRuntimeId().SequenceEqual(tab.RuntimeId) || page.Current.IsPassword)throw ScrollChanged();
                var selected=Pattern<SelectionItemPattern>(tab.Element,SelectionItemPattern.Pattern);
                var url=Pattern<ValuePattern>(page,ValuePattern.Pattern);
                if(selected==null || !selected.Current.IsSelected || url==null || !url.Current.IsReadOnly ||
                    url.Current.Value!=doc.Value)throw ScrollChanged();
                OnScrollDetail("page");
                return reached;
            }

            // Only the already identified Edge document gets this single-node
            // request. No text, URL, descendant or previous cache is included.
            AutomationElement FreshDocument()
            {
                var fields=new CacheRequest { TreeScope=TreeScope.Element };
                fields.Add(AutomationElement.IsPasswordProperty);
                fields.Add(AutomationElement.IsEnabledProperty);
                fields.Add(AutomationElement.IsOffscreenProperty);
                fields.Add(AutomationElement.ControlTypeProperty);
                fields.Add(AutomationElement.AutomationIdProperty);
                var fresh=element.GetUpdatedCache(fields);
                if(Identity(fresh)!=key)throw ScrollChanged();
                return fresh;
            }

            ScrollPattern CheckPattern()
            {
                ScrollPattern pattern;
                if(WholePage) {
                    // Full references keep the final vertical position read,
                    // dispatch and echo live. Never cache the position itself.
                    var fields=new CacheRequest { TreeScope=TreeScope.Element,AutomationElementMode=AutomationElementMode.Full };
                    fields.Add(ScrollPattern.Pattern);
                    fields.Add(ScrollPattern.VerticallyScrollableProperty);
                    fields.Add(ScrollPattern.VerticalViewSizeProperty);
                    fields.Add(ScrollPattern.HorizontalScrollPercentProperty);
                    var fresh=element.GetUpdatedCache(fields);
                    object value;
                    if(Identity(fresh)!=key || !fresh.TryGetCachedPattern(ScrollPattern.Pattern,out value))throw ScrollChanged();
                    pattern=value as ScrollPattern;
                } else pattern=Pattern<ScrollPattern>(element,ScrollPattern.Pattern);
                if(pattern==null)throw ScrollChanged();
                var state=WholePage?pattern.Cached:pattern.Current;
                if(!state.VerticallyScrollable || state.VerticalViewSize!=view ||
                    state.HorizontalScrollPercent!=horizontal)throw ScrollChanged();
                return pattern;
            }

            ScrollPattern Verify(CancellationToken stop,Func<bool> observe=null)
            {
                stop.ThrowIfCancellationRequested();
                var frame=Scope(Scene);
                Guard(Scene,stop);
                OnScrollDetail("guard");
                if(!CheckPage(frame,stop,observe))return null;
                var c=WholePage?FreshDocument().Cached:element.Current;
                if(c.IsPassword || !c.IsEnabled || c.IsOffscreen || c.ControlType!=kind ||
                    Identity(element)!=key || c.AutomationId!=automationId)throw ScrollChanged();
                OnScrollDetail("metadata");
                if((element.Current.Name??"").Trim()!=Name || !GuideBox(element,rect))throw ScrollChanged();
                OnScrollDetail("name-box");
                var monitor=MonitorFromPoint(new PointPx(rect.Left,rect.Top),0);
                var center=new PointPx(rect.Left+(rect.Right-rect.Left)/2,rect.Top+(rect.Bottom-rect.Top)/2);
                var pane=frame.Panes.Count==0?IntPtr.Zero:new IntPtr(frame.Panes[0].Item2);
                if(monitor==IntPtr.Zero || MonitorFromPoint(new PointPx(rect.Right-1,rect.Bottom-1),0)!=monitor ||
                    !GuideClear(Scene,rect,center,pane,stop))throw ScrollChanged();
                OnScrollDetail("visibility");
                System.Windows.Point point;
                if(!element.TryGetClickablePoint(out point) || !(point.X>=rect.Left && point.X<rect.Right &&
                    point.Y>=rect.Top && point.Y<rect.Bottom))throw ScrollChanged();
                OnScrollDetail("point");
                var pattern=CheckPattern();
                OnScrollDetail("pattern");
                CheckCopySource(Scene.Target);
                Guard(Scene,stop);
                if(!GuideClear(Scene,rect,center,pane,stop))throw ScrollChanged();
                OnScrollDetail("window");
                if(pattern.Current.VerticalScrollPercent!=Position)throw ScrollChanged();
                OnScrollDetail("position");
                stop.ThrowIfCancellationRequested();
                return pattern;
            }

            bool Observe(ScrollPattern pattern,int direction,double goal,double tolerance,CancellationToken stop)
            {
                stop.ThrowIfCancellationRequested();
                double result=pattern.Current.VerticalScrollPercent;
                OnScrollDetail("read");
                if(!(result>=0 && result<=100) || (result-Position)*direction<0)throw ScrollChanged();
                if(result==Position || Math.Abs(result-goal)>tolerance)return false;
                Position=result;
                OnScrollDetail("echo");
                OnScrollStage("echo");
                return true;
            }

            internal ScrollRegion Next(int direction,CancellationToken stop,Func<bool> canSend,bool checkProvider,
                Action<CancellationToken> beforeBind,Func<int?> inspectedPair)
            {
                if(Interlocked.Exchange(ref consumed,1)!=0 || direction< -1 || direction>1)throw ScrollChanged();
                OnScrollDetail("begin");
                OnScrollStage(direction==0 && inspectedPair==null?"idle":"begin");
                var now=Find(Scene,stop).Single(x=>x.key==key);
                OnScrollDetail("find");
                OnScrollStage("found");
                if(now.Name!=Name || now.kind!=kind || now.WholePage!=WholePage || now.parent!=parent || now.automationId!=automationId ||
                    now.Position!=Position || now.view!=view || now.horizontal!=horizontal ||
                    now.rect.Left!=rect.Left || now.rect.Top!=rect.Top || now.rect.Right!=rect.Right ||
                    now.rect.Bottom!=rect.Bottom)throw ScrollChanged();
                bool moving=direction<0?Position!=0:direction>0 && Position!=100;
                if((moving || inspectedPair!=null) && beforeBind!=null)beforeBind(stop);
                OnScrollDetail("align");
                // A prefix can overlap only the read-only work. No provider
                // is retained across a wait, a speech callback or a retry.
                var direct=moving || checkProvider || inspectedPair!=null?
                    EdgeProvider.BindScroll(now.Scene,now.element,Position,horizontal,view,stop):null;
                OnScrollDetail("bind");
                OnScrollStage("bound");
                var pattern=now.Verify(stop);
                if(inspectedPair!=null) {
                    var observed=inspectedPair();
                    // Only null denotes one still-current direction in this
                    // inspection. Check the live surface up to two more times
                    // without sleeping. Never carry a proof into a later read.
                    for(int i=0;!observed.HasValue && i<2;i++) {
                        stop.ThrowIfCancellationRequested();
                        OnScrollStage("recheck");
                        OnScrollDetail("recheck");
                        pattern=now.Verify(stop);
                        observed=inspectedPair();
                    }
                    direction=observed.GetValueOrDefault();
                    if(direction< -1 || direction>1)throw ScrollChanged();
                }
                OnScrollStage("ready");
                if(direction==0)return now;
                // UIA reports a position over the *scrollable* distance,
                // whereas VerticalViewSize is a fraction of the full extent.
                double span=100.0*view/(100.0-view);
                double goal=Math.Min(100,Math.Max(0,Position+direction*span/2));
                // Percentages round to device pixels. A half-view down and
                // back can otherwise strand the reader one pixel from the
                // edge and issue an entire second action for that pixel.
                double tolerance=Math.Max(.001,span*2/(rect.Bottom-rect.Top));
                double edge=Math.Min(tolerance,span/40);
                if(direction<0 && goal<=edge)goal=0;
                if(direction>0 && 100-goal<=edge)goal=100;
                if(goal==Position)return now;
                if(canSend!=null && !canSend()) { stop.ThrowIfCancellationRequested();return now; }
                stop.ThrowIfCancellationRequested();
                if(direct!=null)direct(goal);
                else pattern.SetScrollPercent(Scene.Target.Name=="msedge"?horizontal:ScrollPattern.NoScroll,goal);
                OnScrollDetail("send");
                OnScrollStage("sent");
                OnScrollProvider(direct!=null);
                OnScrollDetail("callback");
                // Read only. Never replay an uncertain or delayed dispatch.
                // After a direct whole-page write, overlap one fresh proof of
                // ownership with rendering. On a miss, discard that proof and
                // use the normal bounded poll and a full fresh verification.
                for(int i=0;i<7;i++) {
                    if(i!=0)Pause(direct==null?25:EdgePollDelays[i-1],stop);
                    if(i!=0)OnScrollDetail("wait");
                    if(now.Observe(pattern,direction,goal,tolerance,stop))now.Verify(stop);
                    else if(i!=0 || direct==null || !WholePage ||
                        now.Verify(stop,()=>now.Observe(pattern,direction,goal,tolerance,stop))==null)continue;
                    OnScrollStage("verified");
                    return now;
                }
                throw ScrollChanged();
            }
        }
    }
}
