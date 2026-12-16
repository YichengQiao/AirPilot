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

        // Use both the provider's ancestry and the native root. A second window of
        // the same application is not part of the approved target.
        static bool SafeElement(AutomationElement e, Target t)
        {
            for (int depth = 0; e != null && depth <= 60; depth++)
            {
                var c = e.Current;
                if (c.ProcessId != t.Pid || c.IsPassword) return false;
                if (c.NativeWindowHandle != 0)
                {
                    IntPtr hwnd = new IntPtr(c.NativeWindowHandle);
                    if (!Owned(hwnd, t)) return false;
                    if (hwnd.ToInt64() == t.Handle) return true;
                }
                e = TreeWalker.RawViewWalker.GetParent(e);
            }
            return false;
        }

        static void GuardElement(Shot shot, AutomationElement element, CancellationToken stop)
        {
            if (!SafeElement(element, shot.Target) || !element.Current.IsEnabled || element.Current.IsOffscreen)
                throw new InvalidOperationException("Control is unavailable or protected.");
            Guard(shot, stop);
        }

        static Receipt Edit(Shot shot, Anchor anchor, Step step, CancellationToken stop)
        {
            var e = anchor.Element;
            var pattern = Pattern<ValuePattern>(e, ValuePattern.Pattern);
            if ((pattern != null && pattern.Current.IsReadOnly) || anchor.ValueDigest == null)
                throw new InvalidOperationException("This control does not support direct editing.");
            GuardElement(shot, e, stop);
            string before = pattern == null ? ClassicValue(e, shot.Target) : pattern.Current.Value ?? "";
            if (before == null || !Digest(before).SequenceEqual(anchor.ValueDigest))
                throw new InvalidOperationException("Field changed. Preview again.");
            string value = (step.Op == "append" ? before : "") + step.Text;
            if (value == before) return Result(true, "Already matches");
            GuardElement(shot, e, stop);
            if (value.IndexOf('\0') >= 0) throw new InvalidOperationException("Invalid text.");
            if (pattern == null) SetClassicValue(e, shot, before, step, stop);
            else pattern.SetValue(value);
            // Single write, bounded read-back. A stale or delayed echo is never
            // an excuse to replay a mutating operation.
            for (int i = 0; i < 4; i++)
            {
                if (i != 0) Pause(45, stop);
                GuardElement(shot, e, stop);
                string after = pattern == null ? ClassicValue(e, shot.Target) : pattern.Current.Value ?? "";
                if (after == value) return Result(true, "Text verified");
            }
            return Result(false, "Write dispatched. Text did not match during read-back.");
        }

        static Receipt Press(Shot shot, AutomationElement e, Step step, CancellationToken stop)
        {
            if (step.Op == "click")
            {
                var invoke = Pattern<InvokePattern>(e, InvokePattern.Pattern);
                if (invoke != null && e.Current.ControlType != ControlType.CheckBox)
                {
                    GuardElement(shot, e, stop);
                    invoke.Invoke();
                    return Result(false, "Invoked. Check the app for the result.");
                }
            }
            var toggle = Pattern<TogglePattern>(e, TogglePattern.Pattern);
            if (toggle != null)
            {
                var previous = toggle.Current.ToggleState;
                GuardElement(shot, e, stop);
                toggle.Toggle();
                Pause(60, stop);
                if (toggle.Current.ToggleState != previous) return Result(true, "Toggle verified");
                return Result(false, "Toggle sent. Check the current state.");
            }
            var item = Pattern<SelectionItemPattern>(e, SelectionItemPattern.Pattern);
            if (item != null)
            {
                GuardElement(shot, e, stop);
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

        static Receipt Wheel(Shot shot, Step step, Node n, CancellationToken stop)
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
            if (!Owned(handle, shot.Target) || ScrollWindow(shot, screen) != handle ||
                !PostMessage(handle, 0x020A, new IntPtr(delta << 16), position))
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
                                        Func<Shot,bool> checkSequence)
        {
            using (new PhysicalPixels())
            {
                Guard(shot, token);
                Rules.Validate(shot, step);
                if (!Rules.Writes(step)) throw new InvalidOperationException("This is a guidance step.");
                Shot now = ReadTree(shot.Target, token);
                if (!SameSurface(shot, now) || !Rules.StillBound(shot, now, step) ||
                    (checkSequence!=null && !checkSequence(now)))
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
                if (step.Op == "scroll") return Wheel(now, step, node, token);
                if (step.Op == "set" || step.Op == "append") return Edit(now, anchor, step, token);
                if ((step.Op == "click" || step.Op == "toggle") && node != null)
                {
                    Receipt result = Press(now, anchor.Element, step, token);
                    if (result != null) return result;
                }
                if (!drive)
                    throw new InvalidOperationException("This action requires foreground control. Review in Drive mode.");
                if (step.Op == "focus" || (node != null && node.Editable && step.Op == "click"))
                {
                    if (node == null) throw new InvalidOperationException("Choose a control to focus.");
                    Activate(now, token);
                    GuardElement(now, anchor.Element, token);
                    anchor.Element.SetFocus();
                    Pause(60, token);
                    return anchor.Element.Current.HasKeyboardFocus ? Result(true, "Focus verified") :
                        Result(false, "Focus requested. Check the selected field.");
                }
                if (now.Sensitive)
                    throw new InvalidOperationException("Protected window. Use a named control.");
                return Drive(shot, step, node, token);
            }
        }
    }
}
