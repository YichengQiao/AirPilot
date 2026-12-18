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
        static partial void OnToggleStage(string stage);
        static partial void OnToggleTiming(string stage);

        static InvalidOperationException ToggleChanged([System.Runtime.CompilerServices.CallerLineNumber] int line=0)
        {
            OnGuideCheck("Toggle check "+line);
            return new InvalidOperationException("无法核实复选框或原状态，已停止。 Cannot verify the checkbox or its state.");
        }

        static readonly Regex ToggleRisk=new Regex(
            @"同意|接受|确认|条款|协议|许可|授权|允许|权限|隐私|政策|声明|免责|已读|阅读|知悉|承诺|保证|订阅|续费|"+
            @"个人信息|共享|分享|收集|采集|上传|跟踪|追踪|定位|位置|通讯录|摄像头|麦克风|登录|记住|密码|安全|验证|扣款|付费|支付|购买|删除|发送|提交|"+
            @"consent|agree|accept|terms|condition|privacy|policy|license|licence|eula|waiver|acknowledge|confirm|certify|"+
            @"authorize|authorise|authorization|authorisation|allow|permission|grant|access|trust|subscribe|renew|tracking|cookies?|"+
            @"personaldata|personalinfo|optin|ihaveread|analytics|diagnosticdata|upload|share|collect|location|camera|microphone|"+
            @"remember|login|signin|signedin|security|password|passcode|verify|"+
            @"showpin|savepin|pincode|credentials|payment|paynow|purchase|checkout|transfer|delete|submit|send",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(75));

        static string ToggleLabel(string name)
        {
            return Regex.Replace((name??"").Normalize(NormalizationForm.FormKC),@"[^\p{L}\p{Nd}]","");
        }

        static bool ToggleName(Node field)
        {
            if(field==null || field.Role!="checkbox" || field.Editable || !field.Enabled || field.ValueClipped ||
                (field.Value!="Off" && field.Value!="On") || !DictationLine.VisibleLine(field.Name,180) ||
                field.Name.EndsWith("…",StringComparison.Ordinal) || field.Name.EndsWith("...",StringComparison.Ordinal) ||
                SecretLabel.IsMatch(field.Name) || Rules.Restricted(new Step { Op="toggle" },field))return false;
            string key=ToggleLabel(field.Name);
            // A standalone "Pin" can be a normal toolbar option. A PIN code,
            // credential display or account permission is never eligible.
            return key.Length!=0 && key!="PIN" && !ToggleRisk.IsMatch(key) &&
                (key.Equals("pin",StringComparison.OrdinalIgnoreCase) || !DictationSecrets.IsMatch(key)) &&
                !Rules.Restricted(new Step { Op="toggle" },new Node { Name=key });
        }

        // A selectable row can contain a checkbox. A sibling in the same
        // renderer can also cover it without hiding its clickable point.
        // Require an unclipped box and the exact ancestor from this tree.
        static bool ToggleRow(Shot scene,Node field,Node row)
        {
            if(row.X>field.X || row.Y>field.Y || row.X+row.W<field.X+field.W ||
                row.Y+row.H<field.Y+field.H)return false;
            var ancestor=Reference(scene,row.Id).Element;
            if(ancestor==null || ancestor.Cached.ControlType!=
                (row.Role=="listitem"?ControlType.ListItem:ControlType.TreeItem))return false;
            var current=Reference(scene,field.Id).Element;
            for(int depth=0;depth<60;depth++) {
                current=current.CachedParent;
                if(current==null)return false;
                if(object.ReferenceEquals(current,ancestor))return true;
            }
            return false;
        }

        static bool ToggleUnique(Shot scene,Node field)
        {
            string key=ToggleLabel(field.Name);
            foreach(var other in scene.Nodes) {
                if(other==field)continue;
                if(other.Id==field.Id || other.RuntimeKey==field.RuntimeKey)return false;
                if(other.Role=="text" && !other.Editable)continue;
                if(string.Equals(ToggleLabel(other.Name),key,StringComparison.OrdinalIgnoreCase))return false;
                if(other.X>=field.X+field.W || other.X+other.W<=field.X ||
                    other.Y>=field.Y+field.H || other.Y+other.H<=field.Y)continue;
                switch(other.Role) {
                    case "field":case "button":case "checkbox":case "radio":case "link":case "combobox":
                    case "menuitem":case "slider":case "spinner":case "tabitem":return false;
                    case "listitem":case "treeitem":
                        if(!ToggleRow(scene,field,other))return false;
                        break;
                }
                if(other.Editable)return false;
            }
            return true;
        }

        // Snapshot-only shortlist. A compositor is the sole possible
        // exception to Sensitive and must be verified live before dispatch.
        internal static bool ToggleCandidate(Shot scene,Node field)
        {
            try {
                Frame frame;
                if(!ToggleName(field) || !TrailCandidate(scene,field.Id) ||
                    scene.Target.Handle==0 || scene.Target.Pid<=0 || scene.Target.Born<=0 ||
                    string.IsNullOrWhiteSpace(scene.Target.Name) || string.IsNullOrWhiteSpace(scene.Target.Title) ||
                    !Frames.TryGetValue(scene,out frame) || frame.Scroll!=null ||
                    scene.Nodes.Single(n=>n.Id==field.Id)!=field || !ToggleUnique(scene,field))return false;
                if(scene.Target.Name!="msedge")return !scene.Sensitive && frame.Panes.Count==0 &&
                    frame.SelectedBrowserTab==0 && !scene.Nodes.Any(n=>n.Role=="document" && !n.Editable);
                var doc=scene.Nodes.Single(n=>n.Role=="document");
                var tab=scene.Nodes.Single(n=>n.Role=="tabitem" && n.Id==frame.SelectedBrowserTab);
                return (scene.Sensitive?frame.Panes.Count==1:frame.Panes.Count==0) &&
                    doc.ValueHash==Convert.ToBase64String(Digest(doc.Value)) && frame.Pages.Contains("tab:"+tab.RuntimeKey);
            } catch(Exception) { return false; }
        }

        // Off-screen controls are omitted from Shot.Nodes. Walk the very
        // same cached tree, reading only checkbox names on safe branches.
        static void CheckToggleNames(AutomationElement e,Shot shot,AutomationElement selected,
            string key,CancellationToken stop,ref int matches)
        {
            stop.ThrowIfCancellationRequested();
            var c=e.Cached;
            if(c.IsPassword)throw ToggleChanged();
            if(c.ProcessId!=shot.Target.Pid)return; // only the verified compositor is admitted
            if(object.ReferenceEquals(e,selected)) {
                // GuideVisible immediately checks this exact node's live
                // ancestry, password state, name, geometry and runtime ID.
                if(c.ControlType!=ControlType.CheckBox || ++matches!=1)throw ToggleChanged();
            } else if(c.ControlType==ControlType.CheckBox) {
                if(!SafeElement(e,shot.Target) || e.Current.IsPassword)throw ToggleChanged();
                if(string.Equals(key,ToggleLabel(e.Current.Name),StringComparison.OrdinalIgnoreCase))throw ToggleChanged();
            }
            var children=e.CachedChildren;
            if(children!=null)foreach(AutomationElement child in children)
                CheckToggleNames(child,shot,selected,key,stop,ref matches);
        }

        static Shot ReadToggle(Shot approved,Node field,string expected,CancellationToken stop)
        {
            OnToggleTiming("tree");
            var now=ReadTree(approved.Target,stop,null,true,toggleOnly:true);
            OnToggleTiming("attributes");
            Frame first,frame;
            if(!SameSurface(approved,now) || approved.Target.Name!=now.Target.Name ||
                approved.Target.Handle!=now.Target.Handle || approved.Target.Pid!=now.Target.Pid ||
                approved.Target.Born!=now.Target.Born || approved.Sensitive!=now.Sensitive ||
                approved.Left!=now.Left || approved.Top!=now.Top || approved.Width!=now.Width || approved.Height!=now.Height ||
                !Frames.TryGetValue(approved,out first) || !Frames.TryGetValue(now,out frame) ||
                !first.Panes.SequenceEqual(frame.Panes) || !first.Pages.SequenceEqual(frame.Pages))throw ToggleChanged();
            if(first.SelectedBrowserTab!=0 && approved.Nodes.Single(x=>x.Id==first.SelectedBrowserTab).RuntimeKey!=
                now.Nodes.Single(x=>x.Id==frame.SelectedBrowserTab).RuntimeKey)throw ToggleChanged();
            var n=now.Nodes.SingleOrDefault(x=>x.RuntimeKey==field.RuntimeKey);
            if(!Rules.SameControl(field,n))throw ToggleChanged();
            if(!ToggleCandidate(now,n))throw ToggleChanged();
            if(n.Value!=expected)throw ToggleChanged();
            if(!SameReference(Reference(approved,field.Id),Reference(now,n.Id)))throw ToggleChanged();
            if(!frame.ToggleOnly)throw ToggleChanged();
            var box=GuideRect(now,n);
            var monitor=MonitorFromPoint(new PointPx(box.Left,box.Top),0);
            if(monitor==IntPtr.Zero || monitor!=MonitorFromPoint(new PointPx(box.Right-1,box.Bottom-1),0))
                throw ToggleChanged();
            OnToggleTiming("surface");
            var element=Reference(now,n.Id).Element;
            var root=element;
            for(int depth=0;!root.GetRuntimeId().SequenceEqual(frame.Root);depth++) {
                if(depth>=60 || (root=root.CachedParent)==null)throw ToggleChanged();
            }
            int matches=0;
            CheckToggleNames(root,now,element,ToggleLabel(n.Name),stop,ref matches);
            OnToggleTiming("names");
            if(matches!=1 || !GuideVisible(now,n.Id,stop))throw ToggleChanged();
            OnToggleTiming("visible");
            var toggle=Pattern<TogglePattern>(element,TogglePattern.Pattern);
            if(toggle==null || element.Current.IsPassword || toggle.Current.ToggleState.ToString()!=expected)
                throw ToggleChanged();
            OnToggleTiming("state");
            stop.ThrowIfCancellationRequested();
            return now;
        }

        internal static ToggleBinding CheckToggle(Shot approved,Node field,CancellationToken stop)
        {
            try {
                using(new PhysicalPixels())return new ToggleBinding(approved,field,stop);
            } catch(OperationCanceledException) { throw; }
            catch(Exception) { stop.ThrowIfCancellationRequested();throw ToggleChanged(); }
        }

        internal static Receipt LiveToggle(ToggleBinding binding,CancellationToken stop,Func<bool> claim,
            Action dispatched=null)
        {
            if(binding==null)throw ToggleChanged();
            return binding.Apply(stop,claim,dispatched);
        }

        // LiveInputWork runs both calls in the process MTA. Retain the
        // verified provider and private snapshot only for this one approval.
        internal sealed class ToggleBinding
        {
            readonly Shot scene;
            readonly Node field;
            readonly AutomationElement element;
            readonly TogglePattern pattern;
            readonly ToggleState before,after;
            readonly Func<bool> ready;
            readonly Action send;
            int state; // 0 available, 1 checking, 2 permanently closed

            internal ToggleBinding(Shot approved,Node original,CancellationToken stop)
            {
                OnToggleTiming("preflight");
                stop.ThrowIfCancellationRequested();
                if(Thread.CurrentThread.GetApartmentState()!=ApartmentState.MTA ||
                    !ToggleCandidate(approved,original))throw ToggleChanged();
                scene=ReadToggle(approved,original,original.Value,stop);
                field=scene.Nodes.Single(n=>n.Id==original.Id);
                element=Reference(scene,field.Id).Element;
                before=field.Value=="On"?ToggleState.On:ToggleState.Off;
                after=before==ToggleState.On?ToggleState.Off:ToggleState.On;
                pattern=Pattern<TogglePattern>(element,TogglePattern.Pattern);
                if(pattern==null)throw ToggleChanged();
                if(scene.Target.Name=="msedge")
                    send=EdgeProvider.BindToggle(scene,element,before,stop,out ready);
                else {
                    ready=()=>!element.Current.IsPassword && element.Current.IsEnabled && !element.Current.IsOffscreen &&
                        pattern.Current.ToggleState==before;
                    send=pattern.Toggle;
                }
                if(send==null || !ready())throw ToggleChanged();
                OnToggleTiming("bound");
                stop.ThrowIfCancellationRequested();
            }

            // A successful provider return can precede the accessibility
            // update. Wait only for this exact control, never replay a write.
            void AwaitEcho(CancellationToken stop)
            {
                var elapsed=System.Diagnostics.Stopwatch.StartNew();
                var anchor=Reference(scene,field.Id);
                var box=GuideRect(scene,field);
                var fields=ToggleBoxRequest();
                for(int i=0;i<7 && elapsed.ElapsedMilliseconds<80;i++) {
                    stop.ThrowIfCancellationRequested();
                    OnToggleTiming("echo-query");
                    // Reuse only the request definition. Refresh this exact
                    // checkbox before every independent live state read.
                    if(!FreshToggleBox(scene,anchor,box,fields))throw ToggleChanged();
                    OnToggleTiming("echo-guards");
                    stop.ThrowIfCancellationRequested();
                    var value=pattern.Current.ToggleState;
                    OnToggleTiming("echo-state");
                    if(value==after)return;
                    if(value!=before)throw ToggleChanged();
                    // Allow one immediate reread before a coarse Windows wait.
                    if(i>0 && i<6 && elapsed.ElapsedMilliseconds<80) {
                        OnToggleTiming("echo-sleep");
                        if(stop.WaitHandle.WaitOne(5))stop.ThrowIfCancellationRequested();
                        OnToggleTiming("echo-awake");
                    }
                }
                throw ToggleChanged();
            }

            internal Receipt Apply(CancellationToken stop,Func<bool> claim,Action dispatched)
            {
                if(Interlocked.CompareExchange(ref state,1,0)!=0) {
                    Interlocked.Exchange(ref state,2);
                    throw ToggleChanged();
                }
                bool sent=false,withdrawn=false;
                try {
                    using(new PhysicalPixels()) {
                        stop.ThrowIfCancellationRequested();
                        if(claim==null || Thread.CurrentThread.GetApartmentState()!=ApartmentState.MTA)throw ToggleChanged();
                        OnToggleTiming("begin");
                        OnToggleStage("bound");
                        ReadToggle(scene,field,field.Value,stop);
                        if(!ready() || Volatile.Read(ref state)!=1)throw ToggleChanged();
                        OnToggleTiming("ready");
                        stop.ThrowIfCancellationRequested();
                        bool allowed=claim();
                        stop.ThrowIfCancellationRequested();
                        if(!allowed) {
                            // Only a withdrawn speech hypothesis is recoverable.
                            // A later pair must pass every live check again.
                            OnToggleTiming("withdrawn");
                            withdrawn=true;
                            return null;
                        }
                        if(Interlocked.CompareExchange(ref state,2,1)!=1)throw ToggleChanged();
                        stop.ThrowIfCancellationRequested();
                        sent=true;
                        send();
                        OnToggleTiming("sent");
                        OnToggleStage("sent");
                        // The provider returned. A progress notification is not
                        // evidence of the result and must never block readback.
                        if(dispatched!=null) {
                            try { dispatched(); }
                            catch(InvalidOperationException) { } // Dispatcher is shutting down.
                            OnToggleTiming("dispatched");
                        }
                        AwaitEcho(stop);
                        OnToggleTiming("echo");
                        ReadToggle(scene,field,after.ToString(),stop);
                        OnToggleTiming("verified");
                        OnToggleStage("verified");
                        stop.ThrowIfCancellationRequested();
                        return Result(true,"Toggle verified");
                    }
                } catch(OperationCanceledException) { withdrawn=false;throw; }
                catch(Exception) {
                    withdrawn=false;
                    stop.ThrowIfCancellationRequested();
                    if(sent)return Result(false,"Checkbox may have changed. Check its current state.");
                    throw ToggleChanged();
                } finally {
                    if(!withdrawn || stop.IsCancellationRequested || Interlocked.CompareExchange(ref state,0,1)!=1)
                        Interlocked.Exchange(ref state,2);
                }
            }
        }
    }
}
