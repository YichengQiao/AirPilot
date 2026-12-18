using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        [StructLayout(LayoutKind.Sequential)]
        struct PointPx
        {
            public int X, Y;
            public PointPx(int x, int y) { X = x; Y = y; }
        }
        [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd, ref PointPx pt);
        [DllImport("user32.dll")] static extern IntPtr ChildWindowFromPointEx(IntPtr hwnd, PointPx pt, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")] static extern bool GetScrollInfo(IntPtr hwnd, int bar, ref ScrollInfo info);
        [StructLayout(LayoutKind.Sequential)]
        struct ScrollInfo { public int Size, Mask, Min, Max, Page, Pos, TrackPos; }

        static Receipt Result(bool verified, string detail)
        {
            return new Receipt { Verified = verified, Detail = detail };
        }

        static void Pause(int ms, CancellationToken stop)
        {
            if (stop.WaitHandle.WaitOne(ms)) stop.ThrowIfCancellationRequested();
        }

        // Fetch only the guard properties during each live navigation. Never
        // reuse a parent across checks or request its name, text or value.
        static CacheRequest AncestorRequest(bool document)
        {
            var request=new CacheRequest { TreeScope=TreeScope.Element,TreeFilter=Automation.RawViewCondition };
            request.Add(AutomationElement.ProcessIdProperty);
            request.Add(AutomationElement.IsPasswordProperty);
            if(document) {
                request.Add(AutomationElement.IsOffscreenProperty);
                request.Add(AutomationElement.ControlTypeProperty);
            } else request.Add(AutomationElement.NativeWindowHandleProperty);
            return request;
        }

        // Use both the provider's ancestry and the native root. A second window of
        // the same application is not part of the approved target.
        static bool SafeElement(AutomationElement e, Target t,int maxDepth=60)
        {
            CacheRequest request=null;
            for (int depth = 0; e != null && depth <= maxDepth; depth++)
            {
                var c = depth==0 ? e.Current : e.Cached;
                if (c.ProcessId != t.Pid || c.IsPassword) return false;
                int handle=c.NativeWindowHandle;
                if (handle != 0)
                {
                    IntPtr hwnd = new IntPtr(handle);
                    if (!Owned(hwnd, t)) return false;
                    if (hwnd.ToInt64() == t.Handle) return true;
                }
                if(request==null)request=AncestorRequest(false);
                e = TreeWalker.RawViewWalker.GetParent(e,request);
            }
            return false;
        }

        static void GuardElement(Shot shot, AutomationElement element, CancellationToken stop)
        {
            if (!SafeElement(element, shot.Target) || !element.Current.IsEnabled || element.Current.IsOffscreen)
                throw new InvalidOperationException("Control is unavailable or protected.");
            Guard(shot, stop);
        }

        static void BeforeMutation(Action sending,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(sending!=null)sending();
            stop.ThrowIfCancellationRequested();
        }

        static void CheckEditAllowed(CancellationToken stop,Func<bool> editAllowed)
        {
            stop.ThrowIfCancellationRequested();
            if(editAllowed==null)return;
            if(!editAllowed())throw new OperationCanceledException(stop);
            stop.ThrowIfCancellationRequested();
        }

        // The send notification can consume a one-shot approval. Only the
        // read-only predicate may run again after a blocking provider call.
        static void ApplyEdit(CancellationToken stop,Action sending,Func<bool> editAllowed,
            Action selectAndVerify,Action write)
        {
            CheckEditAllowed(stop,editAllowed);
            if(sending!=null) {
                sending();
                CheckEditAllowed(stop,editAllowed);
            }
            if(selectAndVerify!=null) {
                selectAndVerify();
                CheckEditAllowed(stop,editAllowed);
            }
            write();
        }

        static partial void OnDictationProvider(bool direct);
        static partial void OnFieldEditStage(string stage);

        static bool Echo(Shot shot,AutomationElement element,ValuePattern pattern,IntPtr edit,string value,CancellationToken stop)
        {
            // Read only. A stale or delayed echo never authorizes a retry.
            for(int i=0;i<4;i++) {
                if(i!=0)Pause(45,stop);
                GuardElement(shot,element,stop);
                if(EditableValue(element,shot.Target,pattern,edit)==value)return true;
            }
            return false;
        }

        // A single approved background edit addresses a control, never a
        // screen point. Another app may be in front of this window. Require
        // the live selected page, raw ancestry and renderer that own the
        // field. A hidden tab, popup or changed page still fails the proof.
        sealed class PageEditBinding : FieldBinding
        {
            internal PageEditBinding(Shot approved,Node field) : base(approved,field) {}
            protected override bool CheckSurface(Shot scene,Node field,NativeRect box,CancellationToken stop)
            {
                Frame frame;Node node;Anchor anchor;IntPtr pane;
                if(scene.Target.Name!="msedge" || !scene.Sensitive ||
                    !GuideTarget(scene,field.Id,out frame,out node,out anchor) || node!=field ||
                    !GuidePage(scene,frame,node,anchor,box,stop,out pane,true))return false;
                GuardElement(scene,anchor.Element,stop);
                return true;
            }
            protected override bool CheckLocation(Shot scene,NativeRect box,IntPtr pane,CancellationToken stop)
            {
                stop.ThrowIfCancellationRequested();
                CheckCopySource(scene.Target);
                NativeRect bounds;
                return pane!=IntPtr.Zero && GetAncestor(pane,1)==new IntPtr(scene.Target.Handle) &&
                    IsWindowVisible(pane) && GetWindowRect(pane,out bounds) && bounds.Left<=box.Left &&
                    bounds.Top<=box.Top && bounds.Right>=box.Right && bounds.Bottom>=box.Bottom;
            }
        }

        // The client-side SetValue call can wait for foreground activation.
        // Bind a single native provider for a fully readable Edge page field.
        // Neither the provider nor a snapshot survives this approved edit.
        static Receipt EditPage(PageEditBinding binding,Shot shot,Anchor anchor,Step step,ValuePattern pattern,
            IntPtr edit,string before,string value,CancellationToken stop,Action sending,Func<bool> editAllowed)
        {
            bool sent=false;
            try {
                var field=binding.Bound(shot,before);
                if(field.Id!=step.Id || pattern==null)throw new InvalidOperationException();
                var set=EdgeProvider.BindValue(shot,field.Id,anchor.Element,before,stop);
                if(set==null)throw new InvalidOperationException();
                OnFieldEditStage("bound");
                binding.Confirm(shot,field,before,stop);
                OnFieldEditStage("ready");
                ApplyEdit(stop,sending,editAllowed,null,delegate {
                    sent=true;
                    OnFieldEditStage("sending");
                    set(value);
                });
                OnFieldEditStage("sent");
                if(!Echo(shot,anchor.Element,pattern,edit,value,stop))throw new InvalidOperationException();
                OnFieldEditStage("echo");
                binding.Verify(value,stop);
                if(!ListFieldBound(shot,field,step.ListStamp,stop,value))throw new InvalidOperationException();
                OnFieldEditStage("verified");
                stop.ThrowIfCancellationRequested();
                return Result(true,"Text verified");
            } catch(OperationCanceledException) { throw; }
            catch(Exception) {
                stop.ThrowIfCancellationRequested();
                if(sent)return Result(false,"Write dispatched. Check the field before trying again.");
                throw new InvalidOperationException("字段或页面已变化，请重新预览。 Field or page changed. Preview again.");
            }
        }

        static Receipt Edit(Shot approved,Shot shot, Anchor anchor, Step step, CancellationToken stop,Action sending,
            bool requireValuePattern,Func<bool> editAllowed)
        {
            var e = anchor.Element;
            var pattern = Pattern<ValuePattern>(e, ValuePattern.Pattern);
            if ((requireValuePattern && pattern==null) || (pattern != null && pattern.Current.IsReadOnly) ||
                anchor.ValueDigest == null)
                throw new InvalidOperationException("This control does not support direct editing.");
            GuardElement(shot, e, stop);
            var edit=EditHandle(e,shot.Target);
            string before=EditableValue(e,shot.Target,pattern,edit);
            if (before == null || !Digest(before).SequenceEqual(anchor.ValueDigest))
                throw new InvalidOperationException("Field changed. Preview again.");
            string value = (step.Op == "append" ? before : "") + step.Text;
            if(step.ListStamp!=null) {
                var field=Rules.Bound(shot,step);
                var approvedEdit=editAllowed;
                // Provider binding can block. Repeat the read-only scope
                // check at ApplyEdit, bracketed by the audio/stop guard.
                editAllowed=()=>{
                    CheckEditAllowed(stop,approvedEdit);
                    if(!ListFieldBound(shot,field,step.ListStamp,stop))
                        throw new InvalidOperationException("列表或分组已变化。 List or group changed.");
                    CheckEditAllowed(stop,approvedEdit);
                    return true;
                };
            }
            if (value == before) {
                CheckEditAllowed(stop,editAllowed);
                return Result(true, "Already matches");
            }
            GuardElement(shot, e, stop);
            if (value.IndexOf('\0') >= 0) throw new InvalidOperationException("Invalid text.");
            if(!requireValuePattern && approved!=null && approved.Target.Name=="msedge" && approved.Sensitive &&
                DictationLine.VisibleLine(value,512) && (before.Length==0 || DictationLine.VisibleLine(before,512))) {
                var original=Rules.Bound(approved,step);
                if(ExactField(approved,original,before))
                    return EditPage(new PageEditBinding(approved,original),shot,anchor,step,pattern,edit,
                        before,value,stop,sending,editAllowed);
            }
            var direct=requireValuePattern?EdgeProvider.BindValue(shot,step.Id,e,before,stop):null;
            if (direct!=null) OnDictationBoundary("bound");
            if (!requireValuePattern) OnFieldEditStage("classic");
            if (pattern == null) SetClassicValue(e,shot,before,step,stop,sending,editAllowed);
            else ApplyEdit(stop,sending,editAllowed,null,delegate {
                if(direct!=null)direct(value);
                else pattern.SetValue(value);
            });
            if (requireValuePattern) OnDictationProvider(direct!=null);
            if (Echo(shot,e,pattern,edit,value,stop) &&
                ListFieldBound(shot,Rules.Bound(shot,step),step.ListStamp,stop,value))return Result(true,"Text verified");
            return Result(false, "Write dispatched. Text did not match during read-back.");
        }

        static Receipt Press(Shot shot, AutomationElement e, Step step, CancellationToken stop,Action sending)
        {
            if (step.Op == "click")
            {
                var invoke = Pattern<InvokePattern>(e, InvokePattern.Pattern);
                if (invoke != null && e.Current.ControlType != ControlType.CheckBox)
                {
                    GuardElement(shot, e, stop);
                    BeforeMutation(sending,stop);
                    invoke.Invoke();
                    return Result(false, "Invoked. Check the app for the result.");
                }
            }
            var toggle = Pattern<TogglePattern>(e, TogglePattern.Pattern);
            var node=Rules.Bound(shot,step);
            bool checkbox=node!=null && node.Role=="checkbox";
            if(checkbox && toggle==null)
                throw new InvalidOperationException("Checkbox unavailable. Preview again.");
            if (toggle != null)
            {
                GuardElement(shot, e, stop);
                var previous = toggle.Current.ToggleState;
                if(checkbox && ((previous!=ToggleState.On && previous!=ToggleState.Off) || previous.ToString()!=node.Value))
                    throw new InvalidOperationException("Checkbox state changed. Preview again.");
                BeforeMutation(sending,stop);
                toggle.Toggle();
                Pause(60, stop);
                var current=toggle.Current.ToggleState;
                if (current!=previous && (!checkbox || current!=ToggleState.Indeterminate)) return Result(true, "Toggle verified");
                return Result(false, "Toggle sent. Check the current state.");
            }
            var item = Pattern<SelectionItemPattern>(e, SelectionItemPattern.Pattern);
            if (item != null)
            {
                GuardElement(shot, e, stop);
                BeforeMutation(sending,stop);
                item.Select();
                Pause(60, stop);
                return item.Current.IsSelected ? Result(true, "Selection verified") :
                    Result(false, "Selection sent. Check the current state.");
            }
            var expand = Pattern<ExpandCollapsePattern>(e, ExpandCollapsePattern.Pattern);
            if (expand != null && expand.Current.ExpandCollapseState != ExpandCollapseState.LeafNode)
            {
                var previous = expand.Current.ExpandCollapseState;
                GuardElement(shot, e, stop);
                BeforeMutation(sending,stop);
                if (previous == ExpandCollapseState.Collapsed) expand.Expand(); else expand.Collapse();
                Pause(60, stop);
                return expand.Current.ExpandCollapseState != previous ? Result(true, "State change verified") :
                    Result(false, "Command sent. Check the current state.");
            }
            if (step.Op == "toggle") throw new InvalidOperationException("Select a checkbox or a selectable item.");
            return null;
        }

        static PointPx At(Shot shot, int x, int y)
        {
            if (x < 0 || y < 0 || x >= shot.Width || y >= shot.Height)
                throw new InvalidOperationException("Point outside the target window.");
            return new PointPx(checked(shot.Left + x), checked(shot.Top + y));
        }

        // Resolve children inside the target's own HWND hierarchy. WindowFromPoint
        // would instead see an unrelated window covering the intended control.
        static IntPtr ScrollWindow(Shot shot, PointPx screen)
        {
            IntPtr handle = new IntPtr(shot.Target.Handle);
            for (int i = 0; i < 32; i++)
            {
                PointPx p = screen;
                if (!ScreenToClient(handle, ref p)) throw new InvalidOperationException("Unavailable scroll target.");
                IntPtr child = ChildWindowFromPointEx(handle, p, 7);
                if (child == IntPtr.Zero || child == handle) break;
                if (!Owned(child, shot.Target)) throw new InvalidOperationException("Scroll target changed.");
                handle = child;
            }
            return handle;
        }

        static int? ScrollPosition(IntPtr hwnd)
        {
            var info = new ScrollInfo { Size = Marshal.SizeOf(typeof(ScrollInfo)), Mask = 1 | 2 | 4 };
            return GetScrollInfo(hwnd, 1, ref info) && info.Max > info.Min ? (int?)info.Pos : null;
        }

        static Receipt Wheel(Shot shot, Step step, Node n, CancellationToken stop,Action authorize)
        {
            int x = n != null ? n.X + n.W / 2 : step.X < 0 ? shot.Width / 2 : step.X;
            int y = n != null ? n.Y + n.H / 2 : step.Y < 0 ? shot.Height / 2 : step.Y;
            var screen = At(shot, x, y);
            if (screen.X < short.MinValue || screen.X > short.MaxValue ||
                screen.Y < short.MinValue || screen.Y > short.MaxValue)
                throw new InvalidOperationException("Point outside the Windows wheel coordinate range.");
            IntPtr handle = ScrollWindow(shot, screen);
            int? before = ScrollPosition(handle);
            // The public API always takes notches, positive downwards. Windows
            // takes signed wheel deltas, positive upwards. Convert once here.
            int delta = checked(step.Amount * -120);
            IntPtr position = new IntPtr((screen.Y << 16) | (screen.X & 0xffff));
            Guard(shot, stop);
            if (!Owned(handle, shot.Target) || ScrollWindow(shot, screen) != handle)
                throw new InvalidOperationException("Scroll target changed.");
            BeforeMutation(authorize,stop);
            if (!PostMessage(handle, 0x020A, new IntPtr(delta << 16), position))
                throw new InvalidOperationException("Scroll could not be posted to this window.");
            if (before.HasValue)
            {
                for (int i = 0; i < 4; i++)
                {
                    Pause(45, stop);
                    if (!Owned(handle, shot.Target)) break;
                    int? now = ScrollPosition(handle);
                    if (!now.HasValue || now == before) continue;
                    if ((now > before) == (step.Amount > 0)) return Result(true, "Scroll direction verified");
                    return Result(false, "Scroll moved the other way. Check the app.");
                }
            }
            return Result(false, "Scroll sent. The app did not expose a position change.");
        }

        public static Receipt Execute(Shot shot, Step step, bool drive, CancellationToken token)
        {
            return Execute(shot,step,drive,token,null);
        }

        internal static Receipt Execute(Shot shot, Step step, bool drive, CancellationToken token,
            Func<Shot,bool> stillApproved,ListItem listItem=null,Action sending=null,Func<bool> editAllowed=null,
            PointerSpeed mouseSpeed=PointerSpeed.Fast,Action authorizeDrive=null,bool pinCaption=false)
        {
            return Execute(shot,step,drive,token,stillApproved,listItem,sending,false,editAllowed,mouseSpeed,authorizeDrive,pinCaption);
        }

        static Receipt Execute(Shot shot, Step step, bool drive, CancellationToken token,
            Func<Shot,bool> stillApproved,ListItem listItem,Action sending,bool requireValuePattern,Func<bool> editAllowed=null,
            PointerSpeed mouseSpeed=PointerSpeed.Fast,Action authorizeDrive=null,bool pinCaption=false)
        {
            if(requireValuePattern && (drive || step.Op!="set" || stillApproved==null || listItem!=null || sending==null))
                throw DictationStopped();
            if(editAllowed!=null && step.Op!="set" && step.Op!="append")
                throw new InvalidOperationException("An edit guard requires a text operation.");
            using (new PhysicalPixels())
            {
                Guard(shot, token);
                Rules.Validate(shot, step);
                if (!Rules.Writes(step)) throw new InvalidOperationException("This is a guidance step.");
                Shot now;
                if(listItem!=null) {
                    var current=LocateButton(shot,listItem.Name,token);
                    if(step.Op!="click" || listItem.Scene!=shot || !listItem.SameList(current) ||
                        current.Visible==null || current.Visible.Id!=step.Id || current.Position!=listItem.Position)
                        throw new InvalidOperationException("列表或项目已变化，未点击。 List changed. Click canceled.");
                    now=current.Scene;
                } else now=ReadTree(shot.Target,token,null,pinCaption);
                if (!SameSurface(shot, now) || !Rules.StillBound(shot, now, step) ||
                    (stillApproved!=null && !stillApproved(now)))
                    throw new InvalidOperationException("Something changed. Preview the target again.");
                Node node = Rules.Bound(now, step);
                if (node != null && (step.Op == "type" || step.Op == "keys" || step.Op == "drag"))
                    throw new InvalidOperationException("Conflicting action target.");
                if (Rules.Restricted(step, node))
                    throw new InvalidOperationException("Complete this sensitive step yourself.");
                Anchor anchor = null;
                if (node != null)
                {
                    anchor = Reference(now, node.Id);
                    if (!SameReference(Reference(shot, node.Id), anchor))
                        throw new InvalidOperationException("The control changed. Preview again.");
                    GuardElement(now, anchor.Element, token);
                }
                if (step.Op == "scroll") return Wheel(now, step, node, token,authorizeDrive);
                if (step.Op == "set" || step.Op == "append") return Edit(drive?null:shot,now,anchor,step,token,sending,requireValuePattern,editAllowed);
                if ((step.Op == "click" || step.Op == "toggle") && node != null)
                {
                    Receipt result = Press(now, anchor.Element, step, token,sending);
                    if (result != null) return result;
                }
                if (!drive)
                    throw new InvalidOperationException("This action requires foreground control. Review in Drive mode.");
                if (step.Op == "focus" || (node != null && node.Editable && step.Op == "click"))
                {
                    if (node == null) throw new InvalidOperationException("Choose a control to focus.");
                    if(authorizeDrive!=null)authorizeDrive();
                    Activate(now, token);
                    GuardElement(now, anchor.Element, token);
                    if(authorizeDrive!=null)authorizeDrive();
                    anchor.Element.SetFocus();
                    Pause(60, token);
                    return anchor.Element.Current.HasKeyboardFocus ? Result(true, "Focus verified") :
                        Result(false, "Focus requested. Check the selected field.");
                }
                if (now.Sensitive)
                    throw new InvalidOperationException("Protected window. Use a named control.");
                return Drive(shot, step, node, token,mouseSpeed,authorizeDrive);
            }
        }
    }
}
