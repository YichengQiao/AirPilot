using System;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        static readonly Regex DictationSecrets=new Regex(
            @"密码|口令|验证码|安全码|密钥|私钥|令牌|助记词|恢复短语|信用卡|银行卡|卡号|支付|付款|登录|授权|地址栏|网址栏|地址和搜索栏|"+
            @"password|passphrase|passcode|secret|apikey|token|privatekey|securitycode|verificationcode|"+
            @"onetimecode|recoveryphrase|securityanswer|creditcard|debitcard|cardnumber|addressbar|addressandsearchbar|locationbar|"+
            @"(?<![a-z])(?:pin|otp|cvv|cvc|2fa|ssn)(?![a-z])|\b(?:payment|login|sign in|log in|authorize)\b",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(75));

        static string DictationLabel(string name)
        {
            return Regex.Replace((name??"").Normalize(NormalizationForm.FormKC),@"[\s_&:：….\-]+","");
        }

        // Pure shortlist check. A row in the chooser never grants a write.
        internal static bool DictationCandidate(Shot shot,Node field)
        {
            try { return ExactField(shot,field,""); }
            catch(ArgumentException) { return false; }
            catch(RegexMatchTimeoutException) { return false; }
        }

        static bool ExactField(Shot shot,Node field,string expected)
        {
            Frame frame;
            Anchor anchor;
            if(shot==null || shot.Target==null || field==null || shot.Nodes==null ||
                shot.Target.Handle==0 || shot.Target.Pid<=0 || shot.Target.Born<=0 ||
                string.IsNullOrWhiteSpace(shot.Target.Name) || Excluded.Contains(shot.Target.Name) ||
                string.IsNullOrWhiteSpace(shot.Target.Title) || string.IsNullOrEmpty(shot.Surface) ||
                !Frames.TryGetValue(shot,out frame) || frame.Incomplete || frame.NoArtwork || frame.ArtworkOnly ||
                frame.Caption!=shot.Target.Title || frame.Root==null || frame.Root.Length==0 ||
                field.Id<=0 || field.Role!="field" || !field.Enabled || !field.Editable ||
                field.ValueClipped || field.Value!=expected || !DictationLine.VisibleLine(field.Name,180) ||
                field.Name.EndsWith("…",StringComparison.Ordinal) ||
                field.X<0 || field.Y<0 || field.W<=0 || field.H<=0 ||
                field.X>shot.Width-field.W || field.Y>shot.Height-field.H ||
                !frame.Anchors.TryGetValue(field.Id,out anchor) || anchor==null || anchor.Element==null ||
                anchor.RuntimeId==null || anchor.RuntimeId.Length==0 ||
                field.RuntimeKey!=string.Join(",",anchor.RuntimeId) || anchor.ValueDigest==null ||
                field.ValueHash!=Convert.ToBase64String(anchor.ValueDigest) ||
                !Digest(expected).SequenceEqual(anchor.ValueDigest))return false;
            string label=DictationLabel(field.Name);
            if(label.Length==0 || SecretLabel.IsMatch(field.Name) || DictationSecrets.IsMatch(label) ||
                DictationSecrets.IsMatch(field.Name.Normalize(NormalizationForm.FormKC).Replace('_',' ')) ||
                Rules.Restricted(new Step { Op="set" },field))return false;
            int matches=0;
            foreach(var other in shot.Nodes) {
                if(other==null)return false;
                if(other==field) { matches++;continue; }
                if(other.Id==field.Id || other.RuntimeKey==field.RuntimeKey)return false;
                // A static label beside an edit often has the same name.
                if(other.Role=="text" && !other.Editable)continue;
                if(string.Equals(label,DictationLabel(other.Name),StringComparison.OrdinalIgnoreCase))return false;
                if((other.Editable || other.Role=="field" || other.Role=="button" || other.Role=="checkbox" ||
                    other.Role=="combobox" || other.Role=="link" || other.Role=="radio") &&
                    field.X<other.X+other.W && field.X+field.W>other.X &&
                    field.Y<other.Y+other.H && field.Y+field.H>other.Y)return false;
            }
            if(matches!=1)return false;
            if(shot.Target.Name!="msedge") {
                return !shot.Sensitive && frame.Panes.Count==0 && frame.SelectedBrowserTab==0 &&
                    !shot.Nodes.Any(n=>n.Role=="document" && !n.Editable);
            }
            if(!frame.DocumentControls.Contains(field.Id) || frame.SelectedBrowserTab<=0 ||
                (shot.Sensitive?(shot.Jpeg!=null || frame.Panes.Count!=1):frame.Panes.Count!=0))return false;
            var docs=shot.Nodes.Where(n=>n.Role=="document").ToArray();
            if(docs.Length!=1 || docs[0].Editable || docs[0].ValueClipped || docs[0].ValueHash==null ||
                DriveOrigin(docs[0].Value)==null || !frame.Pages.Contains("doc:"+docs[0].RuntimeKey) ||
                docs[0].ValueHash!=Convert.ToBase64String(Digest(docs[0].Value)) ||
                !frame.Pages.Contains("address:"+docs[0].ValueHash))return false;
            return shot.Nodes.Count(n=>n.Id==frame.SelectedBrowserTab && n.Role=="tabitem" &&
                frame.Pages.Contains("tab:"+n.RuntimeKey))==1;
        }

        static InvalidOperationException DictationStopped()
        {
            return new InvalidOperationException("无法核实听写字段或原文，已停止。 Dictation stopped. Check the field and its text.");
        }

        // The caller owns the session deadline and supplies its cancellation
        // token to every call. Initializing this delegate performs no edit.
        // Null is reserved for a draft withdrawn before the provider call.
        internal delegate Receipt DictationWriter(string text,CancellationToken stop,Func<bool> draftCurrent=null,
            Func<bool> authorized=null);
        static partial void OnDictationBoundary(string stage);
        internal static DictationWriter Dictation(Shot approved,Node field,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            try {
                if(!DictationCandidate(approved,field))throw DictationStopped();
                using(new PhysicalPixels()) {
                    var session=new DictationSession(approved,field);
                    session.VerifyEmpty(stop);
                    return session.Replace;
                }
            }
            catch(OperationCanceledException) { throw; }
            catch(Exception) { stop.ThrowIfCancellationRequested(); throw DictationStopped(); }
        }

        // Only immutable identity and geometry cross reads. The same proof
        // protects a single approved edit and successive dictation drafts.
        abstract class FieldBinding
        {
            protected readonly Target target;
            readonly string surface,key,name,windowClass;
            readonly int[] root;
            readonly bool sensitive;
            readonly NativeRect window,box;
            readonly Tuple<int,long> pane;
            protected FieldBinding(Shot scene,Node field)
            {
                var t=scene.Target;
                target=new Target { Pid=t.Pid,Handle=t.Handle,Born=t.Born,Name=t.Name,Title=t.Title };
                surface=scene.Surface; key=field.RuntimeKey; name=field.Name; sensitive=scene.Sensitive;
                window=new NativeRect { Left=scene.Left,Top=scene.Top,
                    Right=checked(scene.Left+scene.Width),Bottom=checked(scene.Top+scene.Height) };
                int left=checked(window.Left+field.X),top=checked(window.Top+field.Y);
                box=new NativeRect { Left=left,Top=top,Right=checked(left+field.W),Bottom=checked(top+field.H) };
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame))throw DictationStopped();
                root=(int[])frame.Root.Clone();
                windowClass=frame.Class;
                pane=frame.Panes.SingleOrDefault();
            }

            internal Node Bound(Shot scene,string expected)
            {
                Frame frame;
                var t=scene.Target;
                if(t.Handle!=target.Handle || t.Pid!=target.Pid || t.Born!=target.Born ||
                    t.Name!=target.Name || t.Title!=target.Title || scene.Surface!=surface ||
                    scene.Sensitive!=sensitive || scene.Left!=window.Left || scene.Top!=window.Top ||
                    scene.Width!=window.Right-window.Left || scene.Height!=window.Bottom-window.Top ||
                    !Frames.TryGetValue(scene,out frame) || frame.Class!=windowClass || frame.Root==null ||
                    !frame.Root.SequenceEqual(root) || !object.Equals(frame.Panes.SingleOrDefault(),pane))
                    throw DictationStopped();
                var n=scene.Nodes.SingleOrDefault(x=>x.RuntimeKey==key);
                if(!ExactField(scene,n,expected) || n.Name!=name || n.X!=box.Left-window.Left ||
                    n.Y!=box.Top-window.Top || n.W!=box.Right-box.Left || n.H!=box.Bottom-box.Top)
                    throw DictationStopped();
                return n;
            }

            protected abstract bool CheckSurface(Shot scene,Node n,NativeRect bounds,CancellationToken stop);
            protected abstract bool CheckLocation(Shot scene,NativeRect bounds,IntPtr pane,CancellationToken stop);

            // Recheck the page, live edit and current text after binding
            // the provider and again on the independent read after a write.
            internal void Confirm(Shot scene,Node n,string expected,CancellationToken stop)
            {
                if(!DriveScope(scene,n.Id) || !CheckSurface(scene,n,box,stop))throw DictationStopped();
                var element=Reference(scene,n.Id).Element;
                var pattern=Pattern<ValuePattern>(element,ValuePattern.Pattern);
                var c=element.Current;
                if(pattern==null || c.IsPassword || c.IsOffscreen || !c.IsEnabled || c.ControlType!=ControlType.Edit ||
                    !GuideBox(element,box) || string.Join(",",element.GetRuntimeId())!=key ||
                    (c.Name??"").Trim()!=name || pattern.Current.IsReadOnly)
                    throw DictationStopped();
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame))throw DictationStopped();
                if(frame.SelectedBrowserTab>0) {
                    var tab=Reference(scene,frame.SelectedBrowserTab).Element;
                    var selection=Pattern<SelectionItemPattern>(tab,SelectionItemPattern.Pattern);
                    if(selection==null || !selection.Current.IsSelected)throw DictationStopped();
                }
                Guard(scene,stop);
                if(!CheckLocation(scene,box,pane==null?IntPtr.Zero:new IntPtr(pane.Item2),stop) ||
                    element.Current.IsPassword || pattern.Current.Value!=expected)
                    throw DictationStopped();
                stop.ThrowIfCancellationRequested();
            }

            internal void Verify(string expected,CancellationToken stop,bool opening=false)
            {
                var now=ReadTree(target,stop,null,true);
                var field=Bound(now,expected);
                Confirm(now,field,expected,stop);
                // Refuse an unsupported renderer before starting audio. Do
                // not keep this provider or share it across worker threads.
                if(opening && now.Target.Name=="msedge" && now.Sensitive) {
                    EdgeProvider.BindValue(now,field.Id,Reference(now,field.Id).Element,expected,stop);
                    stop.ThrowIfCancellationRequested();
                }
            }

        }

        sealed class DictationSession : FieldBinding
        {
            string previous="";
            int state; // 0 ready, 1 checking or writing, 2 revoked

            internal DictationSession(Shot scene,Node field) : base(scene,field) {}
            protected override bool CheckSurface(Shot scene,Node n,NativeRect box,CancellationToken stop)
            {
                return GuideVisible(scene,n.Id,stop);
            }
            protected override bool CheckLocation(Shot scene,NativeRect box,IntPtr pane,CancellationToken stop)
            {
                var center=new PointPx(box.Left+(box.Right-box.Left)/2,box.Top+(box.Bottom-box.Top)/2);
                var monitor=MonitorFromPoint(new PointPx(box.Left,box.Top),0);
                return monitor!=IntPtr.Zero && MonitorFromPoint(new PointPx(box.Right-1,box.Bottom-1),0)==monitor &&
                    GuideClear(scene,box,center,pane,stop);
            }
            internal void VerifyEmpty(CancellationToken stop) { Verify("",stop,true); }

            sealed class SupersededDraft : Exception {}

            internal Receipt Replace(string text,CancellationToken stop,Func<bool> draftCurrent,Func<bool> authorized)
            {
                if(Interlocked.CompareExchange(ref state,1,0)!=0) {
                    Interlocked.Exchange(ref state,2);
                    throw DictationStopped();
                }
                bool sent=false,verified=false;
                try {
                    stop.ThrowIfCancellationRequested();
                    // The snapshot must retain every UTF-16 unit for the next comparison.
                    if(!DictationLine.VisibleLine(text,512))throw DictationStopped();
                    using(new PhysicalPixels()) {
                        // Execute takes a second, independent snapshot. A new
                        // sibling or duplicate can invalidate the first read
                        // even if the provider still reports the same field.
                        OnDictationBoundary("checking");
                        var first=ReadTree(target,stop,null,true);
                        var field=Bound(first,previous);
                        if(text==previous) {
                            Confirm(first,field,previous,stop);
                        } else {
                            var step=new Step { Op="set",Id=field.Id,Text=text };
                            Shot current=null;
                            Node edit=null;
                            var receipt=Execute(first,step,false,stop,now=>{
                                edit=Bound(now,previous);
                                current=now;
                                return edit.Id==step.Id;
                            },null,delegate {
                                if(sent || current==null)throw DictationStopped();
                                Confirm(current,edit,previous,stop);
                                OnDictationBoundary("ready");
                                bool withdrawn=draftCurrent!=null && !draftCurrent();
                                if(authorized!=null && !authorized())throw DictationStopped();
                                stop.ThrowIfCancellationRequested();
                                if(Volatile.Read(ref state)!=1)throw DictationStopped();
                                if(withdrawn)throw new SupersededDraft();
                                sent=true;
                            },requireValuePattern:true);
                            if(!sent || !receipt.Verified)throw DictationStopped();
                            OnDictationBoundary("sent");
                            Verify(text,stop);
                            OnDictationBoundary("verified");
                        }
                    }
                    stop.ThrowIfCancellationRequested();
                    if(Volatile.Read(ref state)!=1)throw DictationStopped();
                    previous=text;
                    verified=true;
                    return Result(true,"Text verified");
                }
                catch(SupersededDraft) {
                    // No provider call occurred. The final must still match
                    // the last independently verified value, not this draft.
                    stop.ThrowIfCancellationRequested();
                    if(sent || Volatile.Read(ref state)!=1)throw DictationStopped();
                    verified=true;
                    return null;
                }
                catch(OperationCanceledException) { throw; }
                catch(Exception) {
                    stop.ThrowIfCancellationRequested();
                    if(sent)return Result(false,"Text may have changed. Check the field before dictating again.");
                    throw DictationStopped();
                }
                finally {
                    if(!verified || Interlocked.CompareExchange(ref state,0,1)!=1) {
                        Interlocked.Exchange(ref state,2);
                        previous=null;
                    }
                }
            }
        }
    }
}
