using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Keep window navigation usable when opening the review panel took
        // focus away from the target. Editing keys require an identified control.
        static bool WindowShortcut(Step step)
        {
            if(step.Op!="keys")return false;
            switch((step.Text??"").ToLowerInvariant().Replace(" ","").Replace("control+","ctrl+")) {
                case "ctrl+tab": case "ctrl+shift+tab": case "shift+ctrl+tab":
                case "ctrl+pageup": case "ctrl+pagedown": case "alt+left": case "alt+right":
                case "ctrl+=": case "ctrl+-": case "ctrl+0": case "ctrl+r": case "ctrl+f5":
                case "f5": case "f6": case "f11": return true;
                default: return false;
            }
        }

        static Node DriveFocus(Shot shot,Step step)
        {
            Frame frame;
            if(shot.Sensitive || !Frames.TryGetValue(shot,out frame) || frame.Incomplete ||
                frame.AmbiguousFocus || frame.FocusedId<=0)return null;
            var n=shot.Nodes.SingleOrDefault(item=>item.Id==frame.FocusedId);
            if(n==null || !n.Enabled || string.IsNullOrEmpty(n.RuntimeKey) ||
                SecretLabel.IsMatch(n.Name) || Rules.Restricted(step,n))return null;
            if(step.Op=="type" && (!n.Editable ||
                (n.Role!="field" && n.Role!="document" && n.Role!="combobox")))return null;
            return n;
        }

        static bool DriveBinding(Shot approved,Shot now,Step step)
        {
            if(approved.Sensitive || now.Sensitive || !SameSurface(approved,now) ||
                !Rules.StillBound(approved,now,step))return false;
            if((step.Op=="type" || step.Op=="keys") && !WindowShortcut(step)) {
                var a=DriveFocus(approved,step);
                var b=DriveFocus(now,step);
                return Rules.SameControl(a,b) && SameReference(Reference(approved,a.Id),Reference(now,b.Id));
            }
            return step.Id==0 || SameReference(Reference(approved,step.Id),Reference(now,step.Id));
        }

        static bool SameKeyboardTarget(Step step,Node bound,string runtime,string name,string role)
        {
            if(SecretLabel.IsMatch(name) || Rules.Restricted(step,new Node{Name=name}))return false;
            return bound==null?WindowShortcut(step):
                bound.RuntimeKey==runtime && bound.Name==Clip(name.Trim(),180) && bound.Role==role;
        }

        static void CheckKeyboardTarget(Shot shot,Step step,Node bound,bool full,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var focus=AutomationElement.FocusedElement;
            if(focus==null)throw new InvalidOperationException("Keyboard focus changed. Stopped.");
            if(full)GuardElement(shot,focus,token);
            else if(!SafeElement(focus,shot.Target))
                throw new InvalidOperationException("Cannot verify the focused control.");
            var c=focus.Current;
            if(!c.HasKeyboardFocus || !c.IsEnabled || c.IsOffscreen || c.IsPassword)
                throw new InvalidOperationException("Keyboard target is unavailable.");
            var edit=EditHandle(focus,shot.Target);
            if(edit!=IntPtr.Zero && ProtectedEdit(edit))
                throw new InvalidOperationException("Protected edit control.");
            if(step.Op=="type") {
                var value=Pattern<ValuePattern>(focus,ValuePattern.Pattern);
                if((value==null && edit==IntPtr.Zero) || (value!=null && value.Current.IsReadOnly) ||
                    (edit!=IntPtr.Zero && (GetWindowLong(edit,-16)&0x800)!=0))
                    throw new InvalidOperationException("Focus an editable control first.");
            }
            if(!SameKeyboardTarget(step,bound,string.Join(",",focus.GetRuntimeId()),c.Name??"",Role(c.ControlType)) ||
                c.IsPassword || !c.HasKeyboardFocus)
                throw new InvalidOperationException("Keyboard target changed or became protected.");
            EnsureForeground(shot,token);
        }

        static Input[] UnicodeKeys(string text,ref int index)
        {
            if(text==null || index<0 || index>=text.Length || char.IsControl(text[index]))
                throw new InvalidOperationException("Invalid text for foreground input.");
            char ch=text[index];
            if(char.IsSurrogatePair(text,index)) {
                char low=text[index+1];
                index+=2;
                return new[]{Key(ch,false,true),Key(ch,true,true),Key(low,false,true),Key(low,true,true)};
            }
            if(char.IsSurrogate(ch))throw new InvalidOperationException("Invalid Unicode character.");
            index++;
            return new[]{Key(ch,false,true),Key(ch,true,true)};
        }

        static void SendText(string text,Action<bool> check,CancellationToken token)
        {
            if(string.IsNullOrEmpty(text) || text.Any(char.IsControl))
                throw new InvalidOperationException("Use a named field to enter multi-line text.");
            new System.Text.UnicodeEncoding(false,false,true).GetByteCount(text);
            // UTF-16 offsets can skip every multiple of 16. Count scalars.
            for(int index=0,scalar=0;index<text.Length;scalar++) {
                if(scalar!=0)Pause(Math.Max(3,Math.Min(15,12000/text.Length)),token);
                var batch=UnicodeKeys(text,ref index);
                check(scalar%16==0);
                Send(token,batch);
            }
        }

        // A child label or icon may be the actual hit inside a button. Never
        // accept a sibling, a second interactive target or a protected child.
        static bool HitsControl(Shot shot,Node node,PointPx point,CancellationToken stop)
        {
            var hit=AutomationElement.FromPoint(new System.Windows.Point(point.X,point.Y));
            if(hit==null || !SafeElement(hit,shot.Target))return false;
            var anchor=Reference(shot,node.Id);
            for(int depth=0;hit!=null && depth<=8;depth++) {
                stop.ThrowIfCancellationRequested();
                var c=hit.Current;
                if(c.ProcessId!=shot.Target.Pid || c.IsPassword || !c.IsEnabled || c.IsOffscreen)return false;
                string name=c.Name??"";
                if(SecretLabel.IsMatch(name) || Rules.Restricted(new Step{Op="click"},new Node{Name=name}))return false;
                if(hit.GetRuntimeId().SequenceEqual(anchor.RuntimeId))
                    return node.Name==Clip(name.Trim(),180) && node.Role==Role(c.ControlType);
                if(c.IsKeyboardFocusable || (c.ControlType!=ControlType.Text && c.ControlType!=ControlType.Image) ||
                    Pattern<InvokePattern>(hit,InvokePattern.Pattern)!=null)return false;
                hit=TreeWalker.RawViewWalker.GetParent(hit);
            }
            return false;
        }

        static void BeforeButtonDown(Shot approved,Step step,PointPx point,CancellationToken token,PointerSpeed speed)
        {
            // Hover and the first half of a double-click can replace the target
            // inside the same HWND. Revalidate after the wait, before each down.
            CheckPoint(approved,point,token);
            var now=ReadTree(approved.Target,token);
            if(!DriveBinding(approved,now,step))
                throw new InvalidOperationException("Pointer target changed. Preview again.");
            var found=Rules.Bound(now,step);
            if(found==null)CheckPixels(approved,step,token);
            else if(!HitsControl(now,found,point,token))
                throw new InvalidOperationException("The pointer no longer hits the selected control.");
            // A floating window can cover the drop site during the approach
            // without appearing in a capture of the selected window.
            if(step.Op=="drag")
                foreach(var p in DragPath(point,At(now,step.X2,step.Y2),DragSteps(speed)))
                    CheckPoint(now,p,token);
            Guard(now,token);
            CheckPoint(now,point,token);
            RequireCursor(point);
            CheckButtons(false);
        }

        static void PointerButtons(Step step,Action check,Action drag,CancellationToken token,uint doubleClickTime)
        {
            var sinceFirst=new System.Diagnostics.Stopwatch();
            for(int click=0;click<(step.Op=="double"?2:1);click++) {
                if(click!=0)Pause(45,token);
                check();
                // A slow UIA provider must not turn a double-click into a
                // second independent click after the Windows interval.
                if(click==0)sinceFirst.Start();
                else if(sinceFirst.ElapsedMilliseconds>=doubleClickTime)
                    throw new InvalidOperationException("Double-click interval elapsed. Second click stopped.");
                Send(token,Mouse(2));
                try { if(step.Op=="drag")drag(); }
                finally { Send(CancellationToken.None,Mouse(4)); }
            }
        }
    }
}
