using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal sealed class ListItem
        {
            internal Shot Scene;
            internal string Name, Key, ParentKey, ParentName;
            internal double Position;
            internal AutomationElement Element, Parent;
            internal Node Visible;
            internal Node ParentBox;
            internal System.Windows.Rect Viewport, EditBounds;
            internal double ViewSize, Horizontal;
            internal ControlType Container;
            internal int ScrollClaimed;
            internal string Path,Context;
            internal string Stamp {
                get {
                    if(Path==null || Visible==null)return null;
                    return Convert.ToBase64String(Digest(string.Join("|",Path,
                        Position.ToString("R",System.Globalization.CultureInfo.InvariantCulture),
                        Visible.X,Visible.Y,Visible.W,Visible.H)));
                }
            }

            internal bool SameList(ListItem other)
            {
                return other!=null && Key==other.Key && ParentKey==other.ParentKey && ParentName==other.ParentName &&
                    Container==other.Container && (Container==null || (Path!=null && Path==other.Path && Name==other.Name && Viewport==other.Viewport &&
                    ViewSize==other.ViewSize && Horizontal==other.Horizontal));
            }
        }

        // A direct scrollable ancestor is required. Never send wheel events
        // to an estimated coordinate, or invoke an invisible button.
        internal static ListItem LocateButton(Shot origin,string name,CancellationToken stop)
        {
            using(new PhysicalPixels()) {
                Shot scene=ReadTree(origin.Target,stop,name);
                Frame frame;
                if(!SameSurface(origin,scene) || !Frames.TryGetValue(scene,out frame) ||
                    frame.Incomplete || frame.Matches.Count!=1) return null;
                Guard(origin,stop);
                var button=frame.Matches[0];
                if(!SafeElement(button,scene.Target) || !button.Current.IsEnabled ||
                    Rules.Restricted(new Step{Op="click"},new Node{Name=name}))return null;
                var parent=TreeWalker.ControlViewWalker.GetParent(button);
                if(parent==null || !SafeElement(parent,scene.Target) || parent.Current.IsOffscreen ||
                    !parent.Current.IsEnabled || parent.Current.ControlType==ControlType.Document)return null;
                var scroll=Pattern<ScrollPattern>(parent,ScrollPattern.Pattern);
                if(scroll==null || !scroll.Current.VerticallyScrollable)return null;
                string key=string.Join(",",button.GetRuntimeId());
                var node=scene.Nodes.SingleOrDefault(n=>n.RuntimeKey==key && n.Role=="button" &&
                    n.Enabled && n.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
                if(node!=null) {
                    var viewport=parent.Current.BoundingRectangle;
                    if(button.Current.IsOffscreen ||
                        !viewport.Contains(scene.Left+node.X+node.W/2.0,scene.Top+node.Y+node.H/2.0)) return null;
                } else if(!button.Current.IsOffscreen || Pattern<ScrollItemPattern>(button,ScrollItemPattern.Pattern)==null)
                    return null;
                string parentName=(parent.Current.Name??"").Trim();
                if(parentName.Length>100 || SecretLabel.IsMatch(parentName))return null;
                Guard(scene,stop);
                return new ListItem { Scene=scene, Name=name, Key=key, Element=button,
                    ParentKey=string.Join(",",parent.GetRuntimeId()), Parent=parent,
                    ParentName=parentName,
                    Position=scroll.Current.VerticalScrollPercent, Visible=node };
            }
        }

        internal static ListItem RevealButton(ListItem approved,CancellationToken stop)
        {
            using(new PhysicalPixels()) {
                if(approved.Container!=null)return null;
                var current=LocateButton(approved.Scene,approved.Name,stop);
                if(!approved.SameList(current) || approved.Visible!=null || current.Visible!=null ||
                    // The selected Edge tab may gain an accessibility status
                    // suffix. The page, title, runtime keys, values and all
                    // bounds remain pinned by SameSurface and ChoiceStamp.
                    ChoiceStamp(approved.Scene)!=ChoiceStamp(current.Scene) ||
                    approved.Position!=current.Position)return null;
                var item=Pattern<ScrollItemPattern>(current.Element,ScrollItemPattern.Pattern);
                if(item==null || !SafeElement(current.Element,current.Scene.Target) ||
                    !current.Element.Current.IsOffscreen)return null;
                GuardElement(current.Scene,current.Parent,stop);
                item.ScrollIntoView();
                for(int attempt=0;attempt<5;attempt++) {
                    Pause(100,stop);
                    var shown=LocateButton(approved.Scene,approved.Name,stop);
                    if(!approved.SameList(shown))return null;
                    if(shown.Visible!=null && shown.Position!=approved.Position)return shown;
                }
                return null;
            }
        }

        // Unlike a general snapshot, this explicit search may compare the
        // names of off-screen edits. Never request their text or cache a
        // ValuePattern property in the subtree. Count disabled aliases too.
        sealed class FieldSearch
        {
            internal readonly ScrollIndex Index=new ScrollIndex();
            internal readonly string Label;
            internal AutomationElement Match;
            internal bool Ambiguous;

            internal FieldSearch(string name) { Label=DictationLabel(name); }
            internal void Visit(AutomationElement e,Shot scene,int depth,bool page,string role)
            {
                Index.Visit(e,depth,page,role);
                if(role!="field" || (!page && scene.Target.Name=="msedge"))return;
                if(!SafeElement(e,scene.Target) || e.Current.IsOffscreen!=e.Cached.IsOffscreen ||
                    e.Current.ControlType!=ControlType.Edit)throw new InvalidOperationException();
                var edit=EditHandle(e,scene.Target);
                if((edit!=IntPtr.Zero && ProtectedEdit(edit)) || e.Current.IsPassword)throw new InvalidOperationException();
                if(!string.Equals(DictationLabel(e.Current.Name),Label,StringComparison.OrdinalIgnoreCase))return;
                if(Match!=null)Ambiguous=true;
                Match=e;
            }
        }

        static bool FieldListName(string name)
        {
            if(!DictationLine.VisibleLine(name,180) || name.Trim()!=name ||
                name.EndsWith("…",StringComparison.Ordinal) || SecretLabel.IsMatch(name))return false;
            string label=DictationLabel(name);
            return label.Length!=0 && !DictationSecrets.IsMatch(label) &&
                !DictationSecrets.IsMatch(name.Normalize(System.Text.NormalizationForm.FormKC).Replace('_',' ')) &&
                !Rules.Restricted(new Step { Op="set" },new Node { Name=name });
        }

        static string FieldListKey(AutomationElement e)
        {
            var id=e.GetRuntimeId();
            if(id==null || id.Length==0)throw new InvalidOperationException();
            return string.Join(",",id);
        }

        // Follow only structural containers. The cached walk selects the
        // nearest list, and the live control-view walk must reproduce that
        // path. Never jump over a hidden or clipped scrolling ancestor.
        static ScrollIndex.Item FieldArea(FieldSearch search)
        {
            var e=search.Match;
            for(int depth=0;depth<=6;depth++) {
                e=e.CachedParent;
                if(e==null)return null;
                if(object.Equals(e.GetCachedPropertyValue(AutomationElement.IsScrollPatternAvailableProperty,true),true))
                    return search.Index.Areas.SingleOrDefault(a=>object.ReferenceEquals(a.Element,e));
                if(!FieldGroup(e.Cached.ControlType))return null;
            }
            return null;
        }

        static bool FieldGroup(ControlType type)
        {
            return type==ControlType.Group || type==ControlType.Pane || type==ControlType.Custom;
        }

        // Only a digest survives the highlight. The list's own vertical
        // position and the field bounds are expected to change on reveal.
        // Any enclosing scroller must stay at exactly the same position.
        static bool FieldPath(ListItem item,CancellationToken stop)
        {
            var scene=item.Scene;
            var request=ToggleBoxRequest();
            request.TreeFilter=Automation.ControlViewCondition;
            request.Add(AutomationElement.IsScrollPatternAvailableProperty);
            var cached=item.Element;
            var live=cached;
            var labels=new System.Collections.Generic.List<string>();
            bool found=false;
            using(var bytes=new System.IO.MemoryStream())
            using(var writer=new System.IO.BinaryWriter(bytes))
            using(var hash=System.Security.Cryptography.SHA256.Create()) {
                writer.Write(item.Key);
                writer.Write(item.Name);
                for(int depth=0;depth<16;depth++) {
                    stop.ThrowIfCancellationRequested();
                    cached=cached.CachedParent;
                    live=TreeWalker.ControlViewWalker.GetParent(live,request);
                    if(cached==null || live==null)return false;
                    var c=live.Cached;
                    string key=FieldListKey(live);
                    var type=c.ControlType;
                    if(key!=FieldListKey(cached) || c.ProcessId!=scene.Target.Pid || c.IsPassword || !c.IsEnabled ||
                        type!=cached.Cached.ControlType || c.IsOffscreen!=cached.Cached.IsOffscreen ||
                        c.BoundingRectangle!=cached.Cached.BoundingRectangle)return false;
                    writer.Write(key);
                    writer.Write(type.Id);
                    if(type==ControlType.Document || type==ControlType.Window) {
                        if(!found || c.IsOffscreen || (scene.Target.Name=="msedge" && type!=ControlType.Document))return false;
                        bytes.Position=0;
                        var path=Convert.ToBase64String(hash.ComputeHash(bytes));
                        if(item.Path!=null)return item.Path==path;
                        item.Path=path;
                        item.Context=string.Join(" › ",labels);
                        return true;
                    }
                    // Edge reports NotSupported for a non-scrolling group.
                    // Confirm the actual pattern instead of inferring support
                    // (or its absence) from a default property value.
                    var scroll=Pattern<ScrollPattern>(live,ScrollPattern.Pattern);
                    bool scrollable=scroll!=null;
                    var property=AutomationElement.IsScrollPatternAvailableProperty;
                    if(scrollable!=object.Equals(live.GetCachedPropertyValue(property,true),true) ||
                        scrollable!=object.Equals(cached.GetCachedPropertyValue(property,true),true) ||
                        (!scrollable && !FieldGroup(type)))return false;
                    string label=live.Current.Name??"";
                    if(label!="" && !FieldListName(label))return false;
                    writer.Write(label);
                    writer.Write(scrollable);
                    if(!found && key!=item.ParentKey && label!="")labels.Insert(0,label);
                    if(!scrollable) {
                        if(c.IsOffscreen && (found || item.Visible!=null))return false;
                        continue;
                    }
                    if(c.IsOffscreen || !c.BoundingRectangle.Contains(item.Viewport))return false;
                    if(!scroll.Current.VerticallyScrollable)return false;
                    var view=scroll.Current;
                    var rect=c.BoundingRectangle;
                    writer.Write(rect.Left);writer.Write(rect.Top);writer.Write(rect.Width);writer.Write(rect.Height);
                    writer.Write(view.HorizontalViewSize);writer.Write(view.HorizontalScrollPercent);
                    writer.Write(view.VerticalViewSize);
                    if(!found) {
                        if(key!=item.ParentKey || label!=item.ParentName || type!=item.Container ||
                            rect!=item.Viewport || view.VerticalScrollPercent!=item.Position ||
                            view.VerticalViewSize!=item.ViewSize || view.HorizontalScrollPercent!=item.Horizontal)return false;
                        found=true;
                    } else {
                        if(!(view.VerticalScrollPercent>=0 && view.VerticalScrollPercent<=100 &&
                            view.VerticalViewSize>0 && view.VerticalViewSize<100))return false;
                        writer.Write(view.VerticalScrollPercent);
                    }
                }
                return false;
            }
        }

        // Full, local name search also catches a duplicate that just
        // appeared outside the viewport. No hidden value is inspected.
        internal static bool ListFieldBound(Shot scene,Node field,string stamp,CancellationToken stop,string written=null)
        {
            if(stamp==null)return true;
            stop.ThrowIfCancellationRequested();
            try {
                using(new PhysicalPixels()) {
                    if(field==null || !ExactField(scene,field,field.Value))return false;
                    var item=ReadListField(scene,field.Name,stop,written!=null);
                    return item!=null && item.Visible!=null && item.Stamp==stamp &&
                        Rules.SameControl(field,item.Visible) && item.Visible.Value==(written??field.Value) &&
                        GuideVisible(item.Scene,item.Visible.Id,stop);
                }
            } catch(OperationCanceledException) { throw; }
            catch(Exception) { stop.ThrowIfCancellationRequested();return false; }
        }

        // The first lookup lets the panel move clear. The scroll itself
        // requires a new tree plus live checks of the entire viewport.
        static bool FieldListReady(ListItem item,Frame frame,bool clear,CancellationToken stop)
        {
            var scene=item.Scene;
            var parent=item.Parent;
            var edit=item.Element;
            GuardElement(scene,parent,stop);
            var box=GuideRect(scene,item.ParentBox);
            IntPtr pane;
            var anchor=new Anchor { Element=parent,RuntimeId=parent.GetRuntimeId() };
            if(!GuidePage(scene,frame,item.ParentBox,anchor,box,stop,out pane) ||
                !SafeElement(edit,scene.Target) || edit.Current.ControlType!=ControlType.Edit ||
                !edit.Current.IsEnabled || edit.Current.IsOffscreen!=(item.Visible==null) ||
                FieldListKey(edit)!=item.Key || edit.Current.BoundingRectangle!=item.EditBounds ||
                (edit.Current.Name??"").Trim()!=item.Name)return false;
            var handle=EditHandle(edit,scene.Target);
            var value=Pattern<ValuePattern>(edit,ValuePattern.Pattern);
            if((handle!=IntPtr.Zero && ProtectedEdit(handle)) || value==null || value.Current.IsReadOnly ||
                edit.Current.IsPassword)return false;
            // Only the visible branch has a value baseline. There is no
            // honest way to compare a hidden value without first reading it.
            if(item.Visible!=null && (edit.Current.IsOffscreen ||
                EditableValue(edit,scene.Target,value,handle)!=item.Visible.Value))return false;
            if(FieldListKey(parent)!=item.ParentKey ||
                parent.Current.ControlType!=item.Container || parent.Current.IsPassword ||
                (parent.Current.Name??"").Trim()!=item.ParentName || parent.Current.BoundingRectangle!=item.Viewport)
                return false;
            var scroll=Pattern<ScrollPattern>(parent,ScrollPattern.Pattern);
            if(scroll==null || !scroll.Current.VerticallyScrollable || scroll.Current.VerticalViewSize!=item.ViewSize ||
                scroll.Current.HorizontalScrollPercent!=item.Horizontal)return false;
            if(clear) {
                var monitor=MonitorFromPoint(new PointPx(box.Left,box.Top),0);
                var center=new PointPx(box.Left+item.ParentBox.W/2,box.Top+item.ParentBox.H/2);
                if(monitor==IntPtr.Zero || MonitorFromPoint(new PointPx(box.Right-1,box.Bottom-1),0)!=monitor ||
                    !GuideClear(scene,box,center,pane,stop))return false;
            }
            CheckCopySource(scene.Target);
            GuardElement(scene,parent,stop);
            return FieldPath(item,stop) && scroll.Current.VerticalScrollPercent==item.Position && !edit.Current.IsPassword &&
                edit.Current.IsEnabled && edit.Current.IsOffscreen==(item.Visible==null) &&
                edit.Current.BoundingRectangle==item.EditBounds;
        }

        static ListItem ReadListField(Shot origin,string name,CancellationToken stop,bool afterScroll)
        {
            Frame original,frame;
            if(origin==null || origin.Target==null || !FieldListName(name) || Excluded.Contains(origin.Target.Name) ||
                !Frames.TryGetValue(origin,out original) || original.Incomplete || original.NoArtwork ||
                original.ArtworkOnly || original.ToggleOnly)return null;
            Guard(origin,stop);
            var search=new FieldSearch(name);
            var scene=ReadTree(origin.Target,stop,copySource:true,fields:search);
            if(!SameSurface(origin,scene) || !Frames.TryGetValue(scene,out frame) || frame.Incomplete ||
                frame.NoArtwork || scene.Sensitive!=origin.Sensitive || !original.Panes.SequenceEqual(frame.Panes) ||
                scene.Left!=origin.Left || scene.Top!=origin.Top || scene.Width!=origin.Width || scene.Height!=origin.Height ||
                search.Match==null || search.Ambiguous || search.Index.Dialog)return null;
            // A hidden target must satisfy the same renderer restrictions
            // that ExactField will enforce when it becomes visible.
            if(scene.Target.Name=="msedge") {
                if(frame.SelectedBrowserTab<=0 || (scene.Sensitive?frame.Panes.Count!=1:frame.Panes.Count!=0))return null;
            } else if(scene.Sensitive || frame.Panes.Count!=0 || frame.SelectedBrowserTab!=0 ||
                scene.Nodes.Any(n=>n.Role=="document" && !n.Editable))return null;
            var edit=search.Match;
            string key=FieldListKey(edit);
            if(!SafeElement(edit,scene.Target))return null;
            string actual=(edit.Current.Name??"").Trim();
            if(!FieldListName(actual) || !string.Equals(actual,name,StringComparison.OrdinalIgnoreCase))return null;
            var area=FieldArea(search);
            if(area==null || (scene.Target.Name=="msedge" && !area.InDocument) ||
                !search.Index.Uncovered(area))return null;
            var parent=area.Element;
            if(!SafeElement(parent,scene.Target))return null;
            string owner=FieldListKey(parent);
            var c=area.Element.Cached;
            if(!c.IsEnabled || c.IsOffscreen || c.ControlType==ControlType.Document ||
                c.ControlType==ControlType.Window || parent.Current.IsPassword)return null;
            string list=(parent.Current.Name??"").Trim();
            var box=new Node { Name=list,Role="region",Enabled=true };
            var view=c.BoundingRectangle;
            if(!FieldListName(list) || !Place(box,view,scene) || !GuideBounds(view,GuideRect(scene,box)))return null;
            var scroll=Pattern<ScrollPattern>(parent,ScrollPattern.Pattern);
            if(scroll==null || !scroll.Current.VerticallyScrollable)return null;
            var node=scene.Nodes.SingleOrDefault(n=>n.RuntimeKey==key);
            if(node!=null) {
                if(node.Name!=actual || !ExactField(scene,node,node.Value) || !ToggleUnique(scene,node) ||
                    !view.Contains(edit.Cached.BoundingRectangle))return null;
            } else if(!edit.Cached.IsOffscreen || Pattern<ScrollItemPattern>(edit,ScrollItemPattern.Pattern)==null)
                return null;
            if(!afterScroll) {
                var old=origin.Nodes.SingleOrDefault(n=>n.RuntimeKey==key || (n.Role=="field" &&
                    string.Equals(DictationLabel(n.Name),search.Label,StringComparison.OrdinalIgnoreCase)));
                if((old==null)!=(node==null))return null;
                if(old!=null && (!ExactField(origin,old,old.Value) || !Rules.SameControl(old,node) ||
                    !Rules.StillBound(origin,scene,new Step { Id=old.Id })))return null;
            }
            var item=new ListItem { Scene=scene,Visible=node,Element=edit,Name=actual,Key=key,
                Parent=parent,ParentName=list,ParentKey=owner,ParentBox=box,Container=c.ControlType,
                Viewport=view,EditBounds=edit.Cached.BoundingRectangle,Position=scroll.Current.VerticalScrollPercent,
                ViewSize=scroll.Current.VerticalViewSize,Horizontal=scroll.Current.HorizontalScrollPercent };
            if(!(item.Position>=0 && item.Position<=100 && item.ViewSize>0 && item.ViewSize<100) ||
                !(item.Horizontal==ScrollPattern.NoScroll || (item.Horizontal>=0 && item.Horizontal<=100)) ||
                !FieldListReady(item,frame,afterScroll,stop))return null;
            return item;
        }

        internal static ListItem LocateField(Shot origin,string name,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            try {
                using(new PhysicalPixels())return ReadListField(origin,name,stop,false);
            } catch(OperationCanceledException) { throw; }
            catch(Exception) { stop.ThrowIfCancellationRequested();return null; }
        }

        internal static ListItem RevealField(ListItem approved,CancellationToken stop,Action authorize)
        {
            stop.ThrowIfCancellationRequested();
            if(approved==null || approved.Container==null || approved.Visible!=null || authorize==null ||
                Interlocked.Exchange(ref approved.ScrollClaimed,1)!=0)return null;
            try {
                using(new PhysicalPixels()) {
                    var current=ReadListField(approved.Scene,approved.Name,stop,false);
                    if(!approved.SameList(current) || current.Visible!=null || approved.Position!=current.Position ||
                        approved.EditBounds!=current.EditBounds || ChoiceStamp(approved.Scene)!=ChoiceStamp(current.Scene))
                        return null;
                    var pattern=Pattern<ScrollItemPattern>(current.Element,ScrollItemPattern.Pattern);
                    Frame frame;
                    if(pattern==null || !Frames.TryGetValue(current.Scene,out frame) ||
                        !FieldListReady(current,frame,true,stop))return null;
                    BeforeMutation(authorize,stop);
                    pattern.ScrollIntoView();
                    // Poll only for the effect. Never resend a failed scroll.
                    for(int i=0;i<5;i++) {
                        Pause(100,stop);
                        var shown=ReadListField(approved.Scene,approved.Name,stop,true);
                        if(!approved.SameList(shown))return null;
                        if(shown.Visible!=null)
                            return shown.Position!=approved.Position && GuideVisible(shown.Scene,shown.Visible.Id,stop)?shown:null;
                        if(shown.Position!=approved.Position)return null;
                    }
                    return null;
                }
            } catch(OperationCanceledException) { throw; }
            catch(Exception) { stop.ThrowIfCancellationRequested();return null; }
        }
    }
}
