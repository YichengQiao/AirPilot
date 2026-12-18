using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Show the origin, never URL credentials, path, query or fragment.
        // The full address digest remains part of the local binding.
        internal static string DriveOrigin(string address)
        {
            Uri uri;
            if(!Uri.TryCreate(address,UriKind.Absolute,out uri) || !string.IsNullOrEmpty(uri.UserInfo))return null;
            if(uri.IsFile)return !uri.IsUnc && uri.Host=="" && address.StartsWith("file:///",StringComparison.OrdinalIgnoreCase)
                ?"file://":null;
            if((uri.Scheme!="http" && uri.Scheme!="https") || string.IsNullOrEmpty(uri.Host))return null;
            try {
                string host=uri.IdnHost;
                if(uri.HostNameType==UriHostNameType.IPv6)host="["+host+"]";
                return uri.Scheme+"://"+host+(uri.IsDefaultPort?"":":"+uri.Port);
            } catch(UriFormatException) { return null; }
        }

        // A foreign process normally rules out foreground typing. Edge's
        // verified, non-interactive GPU surface may coexist with controls on
        // one identified page. Keep Sensitive set for all other operations.
        internal static bool DriveScope(Shot shot,int id)
        {
            Frame frame;
            if(!Frames.TryGetValue(shot,out frame) || frame.Incomplete || frame.NoArtwork)return false;
            if(shot.Target.Name!="msedge" && shot.Target.Name!="chrome")return !shot.Sensitive;
            if(!frame.DocumentControls.Contains(id) || frame.SelectedBrowserTab==0)return false;
            var docs=shot.Nodes.Where(n=>n.Role=="document").ToArray();
            if(docs.Length!=1 || docs[0].Editable || docs[0].ValueClipped || docs[0].ValueHash==null ||
                DriveOrigin(docs[0].Value)==null)return false;
            if(!shot.Sensitive)return true;
            if(shot.Target.Name!="msedge" || frame.Panes.Count!=1 || shot.Jpeg!=null)return false;
            if(!frame.VerifiedCompositor.HasValue)frame.VerifiedCompositor=BrowserCompositor(shot.Target,frame.Panes);
            return frame.VerifiedCompositor.Value;
        }

        static void DriveReady(Shot shot,CancellationToken token)
        {
            EnsureForeground(shot,token);
            if(GetAsyncKeyState(1)<0 || GetAsyncKeyState(2)<0 || GetAsyncKeyState(4)<0 ||
                GetAsyncKeyState(5)<0 || GetAsyncKeyState(6)<0)
                throw new InvalidOperationException("Release mouse buttons first.");
        }

        // Re-read every binding, including completed and future steps. A
        // partial value is admissible only on the field currently being typed.
        static Shot DriveScene(Shot shot,Step step,int focus,string prefix,
            Func<Shot,string,bool> approved,CancellationToken token)
        {
            var now=ReadTree(shot.Target,token);
            Frame frame;
            if(!DriveScope(now,step.Id) || !Frames.TryGetValue(now,out frame) || frame.Incomplete ||
                !SameSurface(shot,now) || !approved(now,prefix) ||
                (prefix==null && (!Rules.StillBound(shot,now,step) ||
                    !SameReference(Reference(shot,step.Id),Reference(now,step.Id)))))
                throw new InvalidOperationException("窗口或字段已变化，已停止。 Window or field changed. Stopped.");
            if(focus!=0) {
                if(frame.AmbiguousFocus || frame.FocusedId!=focus)
                    throw new InvalidOperationException("焦点已改变，已停止。 Keyboard focus changed. Stopped.");
                CheckKeyboardTarget(now,step,now.Nodes.Single(n=>n.Id==focus),true,token);
            }
            return now;
        }

        // The caller has already checked ancestry and ownership, either
        // directly for SetFocus or on the matching focused runtime identity.
        static ValuePattern WritableValue(AutomationElement e,string expected)
        {
            var value=Pattern<ValuePattern>(e,ValuePattern.Pattern);
            if(e.Current.ControlType!=ControlType.Edit || !e.Current.IsKeyboardFocusable ||
                value==null || value.Current.IsReadOnly || value.Current.Value!=expected)
                throw new InvalidOperationException("输入框已变化或不可编辑。 Field changed or is unavailable.");
            return value;
        }

        static void BeforeFocusChange(Shot now,Node n,AutomationElement e,int previousId,CancellationToken token)
        {
            var c=e.Current;
            if(c.IsPassword || c.IsOffscreen || !c.IsEnabled || c.ControlType!=(n.Role=="button"?ControlType.Button:ControlType.Edit) ||
                (c.Name??"").Trim()!=n.Name || string.Join(",",e.GetRuntimeId())!=n.RuntimeKey)
                throw new InvalidOperationException("控件已改变，已停止。 Control changed. Stopped.");
            if(previousId!=0 && !Reference(now,previousId).Element.Current.HasKeyboardFocus)
                throw new InvalidOperationException("焦点已改变，已停止。 Keyboard focus changed. Stopped.");
            DriveReady(now,token);
        }

        // Only the first step may bring a window forward. Later steps must
        // find the last verified field still focused, even between steps.
        internal static Receipt ExecuteFocused(Shot shot,Step step,int previousId,CancellationToken token,
            Func<Shot,string,bool> approved,Action sending,Action authorize)
        {
            using(new PhysicalPixels()) {
                Guard(shot,token);
                Rules.Validate(shot,step);
                var n=Rules.Bound(shot,step);
                if(approved==null || sending==null || authorize==null || !DriveScope(shot,step.Id) || n==null || !n.Enabled ||
                    string.IsNullOrWhiteSpace(n.Name) || SecretLabel.IsMatch(n.Name) || Rules.Restricted(step,n) ||
                    !approved(shot,null))throw new InvalidOperationException("Unapproved Drive step.");
                if(previousId==0) {
                    if(step.Op!="set")throw new InvalidOperationException("Expected an empty text field.");
                    DriveScene(shot,step,0,null,approved,token);
                    var front=GetForegroundWindow();
                    if(front.ToInt64()!=shot.Target.Handle && Owner(front)!=Self)
                        throw new InvalidOperationException("前台窗口已改变。 Another window is in focus.");
                    authorize();
                    Activate(shot,token);
                }
                DriveReady(shot,token);
                var now=DriveScene(shot,step,previousId,null,approved,token);
                var anchor=Reference(now,n.Id);
                if(step.Op=="click" && n.Role=="button") {
                    var invoke=Pattern<InvokePattern>(anchor.Element,InvokePattern.Pattern);
                    if(invoke==null || anchor.Element.Current.ControlType!=ControlType.Button)
                        throw new InvalidOperationException("No verified button action.");
                    GuardElement(now,anchor.Element,token);
                    if(!HitsControl(now,n,At(now,n.X+n.W/2,n.Y+n.H/2),token))
                        throw new InvalidOperationException("按钮被遮挡或已改变，已停止。 Button covered or changed. Stopped.");
                    BeforeFocusChange(now,n,anchor.Element,previousId,token);
                    authorize();
                    BeforeMutation(sending,token);
                    invoke.Invoke();
                    return Result(false,"Invoked once. Check the app for the result.");
                }
                string text=step.Text;
                if(step.Op!="set" || n.Role!="field" || !n.Editable || n.Value!="" || n.ValueClipped ||
                    n.ValueHash!=Convert.ToBase64String(Digest("")) || string.IsNullOrWhiteSpace(text) ||
                    text.Length>128 || text.Any(char.IsControl))throw new InvalidOperationException("Expected a short text entry.");
                new System.Text.UnicodeEncoding(false,false,true).GetByteCount(text);
                GuardElement(now,anchor.Element,token);
                WritableValue(anchor.Element,"");
                BeforeFocusChange(now,n,anchor.Element,previousId,token);
                authorize();
                anchor.Element.SetFocus();
                Pause(35,token);
                string prefix="";
                for(int i=0;i<text.Length;) {
                    now=DriveScene(shot,step,n.Id,prefix,approved,token);
                    anchor=Reference(now,n.Id);
                    var value=WritableValue(anchor.Element,prefix);
                    var batch=UnicodeKeys(text,ref i);
                    string next=text.Substring(0,i);
                    if(!anchor.Element.Current.HasKeyboardFocus || anchor.Element.Current.IsPassword)
                        throw new InvalidOperationException("Keyboard focus changed. Stopped.");
                    DriveReady(now,token);
                    authorize();
                    BeforeMutation(sending,token);
                    Send(token,batch);
                    // A delayed echo may be read again, never typed again.
                    for(int attempt=0;;attempt++) {
                        if(attempt>0)Pause(25,token);
                        DriveReady(now,token);
                        if(!anchor.Element.Current.HasKeyboardFocus || anchor.Element.Current.IsPassword)
                            throw new InvalidOperationException("Keyboard focus changed. Stopped.");
                        var echo=value.Current.Value;
                        if(echo==next)break;
                        if(echo!=prefix || attempt>=8)
                            throw new InvalidOperationException("输入未核实，已停止。 Could not verify typed text. Stopped.");
                    }
                    prefix=next;
                }
                DriveScene(shot,step,n.Id,text,approved,token);
                return Result(true,"Text verified");
            }
        }
    }
}
