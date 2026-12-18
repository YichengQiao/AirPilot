// A disposable Edge profile on the private desktop. SpokenDesktop supplies
// original-rate synthetic PCM or silence. There is no physical input here.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        volatile Action<Session,string,int,int> toggleTransport;
        // Bind to this specific recording. A late decoder from another case
        // must not contribute even when its byte offsets happen to match.
        internal bool WatchQuickToggle(Action<string,int,int> observe)
        {
            lock(gate) {
                if(observe==null) { toggleTransport=null;return true; }
                var watched=active;
                if(watched==null || !watched.QuickToggle)return false;
                toggleTransport=(source,stage,voiced,bytes)=>{
                    if(source==watched && voiced>0)observe(stage,voiced,bytes);
                };
                return true;
            }
        }
        // Share the transport hook, never the toggle evidence or its timing.
        // Both native languages use a single serial preview/final decoder.
        internal bool WatchScrollTransport(Action<string,int,int> observe)
        {
            lock(gate) {
                if(observe==null) { toggleTransport=null;return true; }
                var watched=active;
                if(watched==null || watched.Freeze==null || watched.ToggleEvidence!=null ||
                    PortableTranscribe==null || watched.LatestPhrase!=0)return false;
                toggleTransport=(source,stage,voiced,bytes)=>{
                    if(source==watched && Volatile.Read(ref source.LatestPhrase)==1 && voiced>0)
                        observe(stage,voiced,bytes);
                };
                return true;
            }
        }
        partial void OnToggleTransport(Session source,string stage,int voiced,int bytes)
        {
            var observe=toggleTransport;
            if(observe!=null)observe(source,stage,voiced,bytes);
        }
    }

    public static partial class Desktop
    {
        internal static volatile Action<string> ToggleTiming;
        static partial void OnToggleTiming(string stage)
        {
            var measure=ToggleTiming;
            if(measure!=null)measure(stage);
        }
        static partial void OnToggleSurfaceTiming(string stage)
        {
            OnToggleTiming(stage);
        }
        static partial void OnToggleGuideTiming(bool toggle,string stage)
        {
            if(toggle)OnToggleTiming(stage);
        }
        internal static volatile Action<string> ToggleProbe;
        static partial void OnToggleStage(string stage)
        {
            var probe=ToggleProbe;
            if(probe!=null)probe(stage);
        }

        // This difference check never supplies a snapshot to the worker.
        // Removing only the new row must suffice to restore uniqueness.
        internal static bool LabRowDifference(Shot scene,Node pin,Node row,bool overlap)
        {
            var other=new Shot();
            other.Nodes.AddRange(scene.Nodes.Where(n=>n!=row));
            return ToggleUnique(other,pin) && ToggleUnique(scene,pin)==!overlap &&
                ToggleCandidate(scene,pin)==!overlap;
        }
    }

    internal sealed partial class Cockpit
    {
        sealed class ToggleObservation
        {
            internal int Phrase,Voiced;
            internal long At;
            internal bool Final;
            internal string Text;
        }

        sealed class PrefixMark
        {
            internal string Stage;
            internal int Voiced,Bytes;
            internal long Tick;
        }
        sealed class PrefixTimes
        {
            internal PrefixMark Queued;
            internal long Begin=-1,Returned=-1,Host=-1;
            internal bool Failed;
        }

        sealed class ToggleTrace
        {
            internal readonly ToggleReviewTrace Review=new ToggleReviewTrace();
            internal readonly List<ToggleObservation> Heard=new List<ToggleObservation>();
            internal readonly List<string> Stages=new List<string>();
            internal readonly ConcurrentQueue<Tuple<string,long>> Timing=new ConcurrentQueue<Tuple<string,long>>();
            internal readonly ConcurrentQueue<PrefixMark> Audio=new ConcurrentQueue<PrefixMark>();
            internal bool Quick;
            internal int HeardAtBound=-1;
            internal long BoundAt=-1;
            internal long Claim=-1,Provider=-1,Readback=-1,Verified=-1;
            internal long Wpf=-1,CheckingWpf=-1;
            internal TextBlock ReceiptLabel;
            internal bool NoticeReceipt,Checking;
            internal int DispatchNotices;
            internal int HeardAtClaim=-1,Checks,Claims,Calls,Readbacks,Receipts,Errors,Lost;
            internal Action Block,Bound;
        }
        volatile ToggleTrace toggleTrace;

        // Keep only the last checkpoint. A snapshot or preflight that throws
        // never reaches selection or outline. No extra UIA read or retry.
        sealed class ToggleReviewTrace
        {
            internal string Stage="dispatch";
            internal bool Background;
            internal CancellationToken Stop;
            volatile string native="none";
            bool checkbox,matched,unique,surface,sensitive;

            internal void Start(CancellationToken stop,bool background)
            {
                Stop=stop;Background=background;Stage="mode";native="none";
            }
            internal void Reject(Shot scene,string name,bool selected)
            {
                Stage=selected?"onset":"target";
                checkbox=scene.Nodes.Any(n=>n.Role=="checkbox");
                int count=scene.Nodes.Count(n=>n.Role=="checkbox" &&
                    string.Equals(n.Name,name,StringComparison.OrdinalIgnoreCase));
                matched=count!=0;unique=count==1;
                surface=!string.IsNullOrEmpty(scene.Surface);sensitive=scene.Sensitive;
            }
            internal void Native(string stage)
            {
                // Only the primary, sequential checkpoints are meaningful
                // here. Parallel surface checks must not overwrite them.
                switch(stage) {
                    case "preflight":case "tree":case "request":case "cached":case "attributes":
                    case "surface":case "names":case "visible":case "state":case "bound":
                        native=stage;break;
                }
            }
            internal string Summary()
            {
                string result="stage="+Stage+" background="+Background+" canceled="+Stop.IsCancellationRequested;
                if(Stage=="preflight")result+=" native="+native;
                if(Stage=="target" || Stage=="onset")result+=" checkbox="+checkbox+" matched="+matched+
                    " unique="+unique+" surface="+surface+" sensitive="+sensitive;
                return result;
            }
        }
        partial void OnToggleReviewStart(CancellationToken stop,bool background)
        {
            var trace=toggleTrace;
            if(trace!=null)trace.Review.Start(stop,background);
        }
        partial void OnToggleReviewStage(string stage)
        {
            var trace=toggleTrace;
            if(trace!=null)trace.Review.Stage=stage;
        }
        partial void OnToggleReviewRejected(Shot scene,string name,bool selected)
        {
            var trace=toggleTrace;
            if(trace!=null)trace.Review.Reject(scene,name,selected);
        }
        void ReportToggleReview(ToggleReviewTrace review,string permission)
        {
            var buttons=Elements(feed).OfType<Button>().Where(b=>permission.Equals(b.Content)).Take(2).ToArray();
            Console.WriteLine("Toggle approval "+review.Summary()+" backgroundUI="+(mode=="background")+
                " job="+(job!=null)+" decision="+(decision!=null)+" pending="+(decision!=null && !decision.Task.IsCompleted)+
                " button="+(buttons.Length!=0)+" uniqueButton="+(buttons.Length==1)+
                " visible="+buttons.Any(b=>b.IsVisible)+" enabled="+buttons.Any(b=>b.IsEnabled)+
                " recording="+recording+" armed="+takeover.Armed+" session="+(toggling!=null));
        }
        static void CheckToggleReviewTrace()
        {
            const string sample="private-canary";
            var probe=new ToggleReviewTrace();
            probe.Start(new CancellationToken(true),true);
            probe.Stage="snapshot";
            Require(probe.Summary()=="stage=snapshot background=True canceled=True","Missing snapshot diagnostic.");
            var scene=new Shot { Surface=sample,Sensitive=true };
            probe.Reject(scene,sample,false);
            Require(probe.Summary().Contains("stage=target") && probe.Summary().Contains("checkbox=False matched=False"),
                "Missing absent checkbox diagnostic.");
            scene.Nodes.Add(new Node { Role="checkbox",Name=sample });
            probe.Reject(scene,sample,false);
            Require(probe.Summary().Contains("matched=True unique=True surface=True sensitive=True") &&
                !probe.Summary().Contains(sample),"Rejected checkbox diagnostic exposed content or lost the match.");
            probe.Start(CancellationToken.None,true);
            probe.Stage="preflight";probe.Native("names");probe.Native(sample);
            Require(probe.Summary()=="stage=preflight background=True canceled=False native=names",
                "Incorrect preflight diagnostic.");
        }

        // The real recognizer updates the intent before posting UI work.
        // Controlled tests drive the same two entry points without a decoder.
        void ToggleWords(int phrase,string text,bool final,int voiced)
        {
            var s=toggling;
            if(s==null || !recording)return;
            ObserveToggle(s,phrase,text,final,voiced);
            ShowToggleWords(phrase,text,final);
        }

        // This callback can run under the recording lock. Just record the
        // sample and its order. Score the actual hypotheses after capture.
        partial void OnToggleHeard(int phrase,string text,bool final,int voiced)
        {
            var trace=toggleTrace;
            if(trace==null)return;
            lock(trace)trace.Heard.Add(new ToggleObservation { Phrase=phrase,Text=text,Final=final,
                Voiced=voiced,At=labTimer.ElapsedMilliseconds });
        }
        partial void BeforeToggleClaim()
        {
            var trace=toggleTrace;
            if(trace==null)return;
            if(Dispatcher.CheckAccess())throw new InvalidOperationException("Native toggle on dispatcher.");
            Interlocked.Increment(ref trace.Checks);
            var block=trace.Block;
            if(block!=null)block();
        }
        partial void OnToggleSent()
        {
            var trace=toggleTrace;
            if(trace==null)return;
            lock(trace) {
                if(++trace.Claims==1) {
                    trace.Claim=labTimer.ElapsedMilliseconds;
                    trace.HeardAtClaim=trace.Heard.Count;
                }
            }
        }
        partial void OnToggleVerified()
        {
            var trace=toggleTrace;
            if(trace==null)return;
            if(!Dispatcher.CheckAccess())Interlocked.Increment(ref trace.Errors);
            if(Interlocked.Increment(ref trace.Receipts)==1) {
                trace.Verified=labTimer.ElapsedMilliseconds;
                firstVerifiedMark=trace.Verified;
            }
        }

        // A final can remove the listening card before WPF renders it. In
        // that case observe the replacement notice, never the detached card.
        partial void OnToggleVisual(UIElement visual,bool checking)
        {
            var trace=toggleTrace;
            if(trace==null)return;
            if(checking) {
                if(++trace.DispatchNotices!=1 || trace.Verified>=0 || trace.Calls!=1 ||
                    !Dispatcher.CheckAccess())Interlocked.Increment(ref trace.Errors);
            } else if(trace.Verified<0 || trace.Wpf>=0)return;
            var line=visual as DockPanel;
            var label=line==null?visual as TextBlock:line.Children.OfType<TextBlock>().LastOrDefault();
            if(label==null)return;
            if(trace.ReceiptLabel==null) {
                CompositionTarget.Rendering+=ToggleReceiptFrame;
                Closed+=EndToggleReceiptFrames;
            }
            trace.ReceiptLabel=label;
            trace.Checking=checking;
            trace.NoticeReceipt=line!=null;
        }

        void EndToggleReceiptFrames(object sender,EventArgs args)
        {
            CompositionTarget.Rendering-=ToggleReceiptFrame;
            Closed-=EndToggleReceiptFrames;
            var trace=toggleTrace;
            if(trace!=null)trace.ReceiptLabel=null;
        }

        void ToggleReceiptFrame(object sender,EventArgs args)
        {
            var trace=toggleTrace;
            if(trace==null || trace.ReceiptLabel==null) { EndToggleReceiptFrames(sender,args);return; }
            long frameAt=labTimer.ElapsedMilliseconds;
            var label=trace.ReceiptLabel;
            // Rendering can precede a visual update. Require the actual new
            // glyphs in the viewport, not just a changed Text property. This
            // measures WPF drawing, not compositor or display presentation.
            if(!CaptionInFrame(label) || !scroller.IsAncestorOf(label))return;
            var p=label.TranslatePoint(new Point(),scroller);
            if(p.X< -1 || p.Y< -1 || p.X+label.ActualWidth>scroller.ActualWidth+1 ||
                p.Y+label.ActualHeight>scroller.ActualHeight+1)return;
            var drawing=VisualTreeHelper.GetDrawing(label);
            if(drawing==null)return;
            string prefix=trace.Checking?L("点击已发出","Click"):L("已核实","Ver");
            int offset=0;
            foreach(var run in ChoiceGlyphs(drawing)) {
                foreach(var glyph in run.GlyphIndices) {
                    ushort expected;
                    if(!run.GlyphTypeface.CharacterToGlyphMap.TryGetValue(prefix[offset],out expected) ||
                        expected==0 || glyph!=expected)return;
                    if(++offset==prefix.Length) {
                        if(trace.Checking)trace.CheckingWpf=frameAt;
                        else trace.Wpf=frameAt;
                        EndToggleReceiptFrames(sender,args);
                        return;
                    }
                }
            }
        }

        async Task<Shot> CheckPin(string key,bool expected,bool changed,bool editedNote=false)
        {
            var scene=await InspectLab("",editedNote?"Gold":"",editedNote?" notes":changed?" pin":"");
            var field=One(scene,"checkbox",L("置顶","Pin"));
            Require(field.RuntimeKey==key && field.Enabled && field.Value==(expected?"On":"Off"),
                "The approved Pin checkbox or its checked state changed unexpectedly.");
            return scene;
        }

        async Task BeginToggleReview(int id,Node pin,ToggleTrace trace)
        {
            int generation=voiceGeneration;
            if(id==1416) {
                // TransferChoice does not open a decision until a row is
                // selected. Identify it by the visible label and checked state.
                input.Text=L("语音开关","Voice toggle");
                labTimer.Start();
                send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Func<Button[]> choices=()=>{
                    feed.UpdateLayout();
                    return Elements(feed).OfType<Button>().Where(b=>(AutomationProperties.GetAutomationId(b)??"")
                        .StartsWith("Voice toggle ",StringComparison.Ordinal)).ToArray();
                };
                await GuideWait(()=>job==null || decision!=null || choices().Length!=0,"Missing checkbox list.");
                var rows=choices();
                string text=pin.Name+L(" · 未勾选"," · Unchecked");
                Require(rows.Length==1 && rows[0].IsEnabled && rows[0].IsVisible &&
                    Elements(rows[0]).OfType<TextBlock>().Any(t=>t.Text==text) &&
                    AutomationProperties.GetHelpText(rows[0])==text && job!=null && decision==null &&
                    overlay==null && !recording && !takeover.Armed && toggling==null && voice.CaptureReleased,
                    "Choosing a checkbox bypassed review, opened capture or showed an ambiguous row.");
                await CheckPin(pin.RuntimeKey,false,false);
                rows[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();
            } else {
                if(id==1415)SelectMode("preview");
                await SendLab(L("语音开关 置顶","Voice toggle Pin"));
                if(id!=1415)return;
                await GuideWait(()=>overlay!=null && overlay.InPlace && overlay.Painted,"No preview of Pin.");
                var scene=await CheckPin(pin.RuntimeKey,false,false);
                await CheckHighlight(scene,One(scene,"checkbox",pin.Name));
                Require(mode=="preview" && job==null && decision==null && !recording && !takeover.Armed &&
                    voice.CaptureReleased && toggling==null && voiceGeneration==generation && trace.Claims==0,
                    "Preview permitted capture or a checkbox change.");
                var review=Elements(feed).OfType<Button>().Single(b=>L("切换到后台并核对","Review in Background").Equals(b.Content));
                review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();
            }
            Require(mode=="background" && decision!=null && voiceGeneration==generation &&
                voice.CaptureReleased && trace.Stages.Count==0 && trace.Checks==0,
                "Preview or selection must lead to a separate background approval.");
        }

        static Node CheckToggleRow(int id,Shot before,Shot after,Node original)
        {
            var pin=One(after,"checkbox",original.Name);
            var row=One(after,id==1434?"treeitem":"listitem","Lab row");
            int width=pin.X+pin.W-row.X;
            int height=Math.Min(pin.Y+pin.H,row.Y+row.H)-Math.Max(pin.Y,row.Y);
            Require(before.Surface==after.Surface && before.Sensitive==after.Sensitive &&
                Rules.SameControl(original,pin) && !string.IsNullOrEmpty(row.RuntimeKey) && row.Enabled &&
                !before.Nodes.Any(n=>n.Name=="Lab row" || n.RuntimeKey==row.RuntimeKey) &&
                row.W>width && height>0 && (id==1433?width==0:width>0 && width*2<pin.W) &&
                Desktop.LabRowDifference(after,pin,row,id!=1433),
                "The new selectable row did not isolate the expected checkbox intersection.");
            Console.WriteLine("Toggle row case={0} role={1} overlap_px={2} shared_height_px={3}",id,row.Role,width,height);
            return row;
        }

        async Task ChangeBoundToggle(int id,VoiceToggleSession session,string word,ToggleTrace trace)
        {
            bool rowCase=id>=1432 && id<=1434;
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner=job;
            var lease=owner.Token;
            var doc=One(session.Scene,"document","AirPilot Lab "+labRun);
            int resumed=0;
            trace.Bound=()=>{
                if(Dispatcher.CheckAccess() || !entered.TrySetResult(true) || !release.Task.Wait(4000))
                    throw new TimeoutException("Checkbox binding repeated or not released.");
                Interlocked.Increment(ref resumed);
            };
            try {
                ToggleWords(1,word,false,19200);
                await GuideWait(()=>entered.Task.IsCompleted || job==null,"No native checkbox binding.");
                var work=liveInputFlight;
                Func<bool> pending=()=>entered.Task.IsCompleted && owner==job && takeover.Owns(owner) &&
                    !lease.IsCancellationRequested && session==toggling && session.Intent.Ready &&
                    !session.Intent.Claimed && work!=null && liveInputFlight==work && !work.IsCompleted &&
                    trace.Stages.SequenceEqual(new[]{"bound"}) && trace.Checks==0 && trace.Calls==0 &&
                    Volatile.Read(ref resumed)==0;
                Require(pending() && !string.IsNullOrEmpty(doc.RuntimeKey) && doc.Value==labUrl,
                    "Checkbox not parked between binding and revalidation.");
                var scene=await CheckPin(session.Field.RuntimeKey,false,false);
                if(rowCase)Require(labUrl.EndsWith("&toggleVoice="+id,StringComparison.Ordinal) &&
                    !scene.Nodes.Any(n=>n.Name=="Lab row") && Desktop.ToggleCandidate(scene,One(scene,"checkbox",session.Field.Name)),
                    "Wrong checkbox row fixture or ineligible initial checkbox.");
                var operation=id==1419?new Step { Op="toggle",Id=One(scene,"checkbox",session.Field.Name).Id }:
                    new Step { Op="click",Id=One(scene,"button",rowCase?"Add lab row":"Change lab address").Id };
                Require(pending(),"The bound worker retired before the external change.");
                var receipt=await Task.Run(()=>Desktop.Execute(scene,operation,false,lease));
                if(id==1419)Require(receipt.Verified,"Could not arrange the independent checked-state change.");
                else if(id==1420)labUrl+="#changed";
                // Invoke can return before the browser updates the accessibility tree.
                Shot changed=null;
                for(int attempt=0;attempt<10 && pending();attempt++) {
                    await Task.Delay(50);
                    var observed=await Snapshot(target,false,lease);
                    string eventsExpected=id==1419?" pin":"";
                    if(SameFixture(observed) && observed.Nodes.Any(n=>n.Role=="text" && n.Name=="Events"+eventsExpected) &&
                        (!rowCase || observed.Nodes.Any(n=>n.Name=="Lab row"))) {
                        changed=InspectSnapshot(observed,"","",eventsExpected);
                        break;
                    }
                }
                Require(changed!=null && pending() && One(changed,"document",doc.Name).RuntimeKey==doc.RuntimeKey &&
                    One(changed,"checkbox",session.Field.Name).RuntimeKey==session.Field.RuntimeKey,
                    "The original document, field or binding was lost during the external change.");
                var row=rowCase?CheckToggleRow(id,scene,changed,session.Field):null;
                if(rowCase)Desktop.ToggleTiming=stage=>trace.Timing.Enqueue(Tuple.Create(stage,labTimer.ElapsedTicks));
                release.TrySetResult(true);
                if(id==1433) {
                    await GuideWait(()=>trace.Receipts!=0 || job==null,"No verified change beside the adjacent row.",7000);
                    Require(Volatile.Read(ref resumed)==1 && takeover.Owns(owner) && session==toggling &&
                        !lease.IsCancellationRequested && session.Intent.Claimed && session.Verified &&
                        trace.Stages.SequenceEqual(new[]{"bound","sent","verified"}) && trace.Checks==1 &&
                        trace.Claims==1 && trace.Calls==1 && trace.Readbacks==1 && trace.Receipts==1,
                        "A touching row prevented the single verified checkbox action.");
                    var after=await CheckPin(session.Field.RuntimeKey,true,true);
                    Require(Rules.SameControl(row,CheckToggleRow(id,scene,after,session.Field)),
                        "The adjacent row changed during checkbox dispatch.");
                    ToggleWords(1,word,true,0);
                    return;
                }
                await GuideWait(()=>job==null && liveInputFlight==null,"Checkbox revalidation did not finish.",7000);
                Require(Volatile.Read(ref resumed)==1 && !lease.IsCancellationRequested && work.IsFaulted &&
                    work.Exception.InnerException is InvalidOperationException && !session.Intent.Claimed &&
                    trace.Stages.SequenceEqual(new[]{"bound"}) && trace.Checks==0 && trace.Calls==0,
                    "Expected the original revalidation to fail before claim, without timeout, cancellation or retry.");
                if(rowCase)Require(trace.Timing.Select(t=>t.Item1).SequenceEqual(new[]{"tree","request","cached","attributes"}),
                    "The worker failed before reading the tree or got beyond candidate validation.");
            } finally { release.TrySetResult(true);trace.Bound=null;if(rowCase)Desktop.ToggleTiming=null; }
        }

        async Task TypeDuringToggle(int id,VoiceToggleSession session,ToggleTrace trace,
            TaskCompletionSource<bool> release)
        {
            bool revise=id==1440;
            var work=liveInputFlight;
            var lease=job.Token;
            var stages=new ConcurrentQueue<string>();
            string command=NotePrompt("Gold");
            Require(work!=null && !work.IsCompleted && !voice.CaptureReleased && input.Text=="" &&
                approvals==1 && Desktop.FieldEditProbe==null,"Missing the approved checkbox or silent source.");
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                input.Text=command.Substring(0,1);
                int generation=voiceGeneration;
                Require(lease.IsCancellationRequested && !takeover.Armed && !recording && !live &&
                    liveSubmit==null && decision==null && input.Text==command.Substring(0,1),
                    "The first character did not revoke the checkbox before submission.");
                input.AppendText(command.Substring(1));
                Require(input.Text==command && voiceGeneration==generation && liveSubmit==null &&
                    !work.IsCompleted && trace.Claims==0,"Further typing submitted or canceled the task again.");
                if(revise) {
                    CheckListeningButton(send);
                    SwitchClick(send);
                } else {
                    // Raise only the input box's routed event on the private
                    // desktop. No keyboard input is sent to any window.
                    var enter=new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(input),0,Key.Enter) {
                        RoutedEvent=Keyboard.PreviewKeyDownEvent
                    };
                    input.RaiseEvent(enter);
                    Require(enter.Handled,"The command box did not handle Enter.");
                }
                Require(liveSubmit!=null && !liveSubmit.IsCancellationRequested && !work.IsCompleted &&
                    decision==null && stages.IsEmpty && input.Text==command,"The explicit handoff did not wait.");
                if(revise) {
                    var pending=liveSubmit.Token;
                    input.AppendText("X");
                    input.Text=command;
                    Require(pending.IsCancellationRequested && liveSubmit==null && input.Text==command,
                        "Changing the draft back restored a withdrawn submission.");
                }
                release.TrySetResult(true);
                await GuideWait(()=>work.IsCompleted && liveInputFlight==null && voice.CaptureReleased &&
                    toggling==null && liveSubmit==null && (revise?job==null:decision!=null),
                    "The old checkbox or deferred command did not settle.",8000);
                Require(session.Intent.Ended && !session.Intent.Claimed && trace.Claims==0 && trace.Calls==0 &&
                    !takeover.Armed && approvals==1 && stages.IsEmpty,"The checkbox or new field ran without authority.");
                if(!revise) {
                    string name=L("备注","Notes");
                    await CheckLabReview(name,"Gold","","","");
                    var accept=SteeringApproval();
                    Require(GroupButton()==null && !LiveInputActive && !recording && !live && input.Text=="",
                        "Expected a fresh, single-field approval after capture ended.");
                    await GuideWait(()=>accept.IsEnabled,"New command approval stayed disabled.");
                    CheckListeningButton(accept);
                    await Review("set",name,"Gold");
                    SwitchClick(accept);
                }
                Require(job==null && decision==null && input.Text==(revise?command:"") &&
                    string.Join(" ",stages)==(revise?"":DirectEditStages),"A late command, duplicate write or lost draft.");
            } finally { Desktop.FieldEditProbe=null; }
        }

        // Gate the native worker after the field has been located but before
        // it consumes the paired evidence. Do not manufacture a provider reply.
        async Task InvalidateToggle(int id,VoiceToggleSession session,string word,ToggleTrace trace)
        {
            var entered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var owner=job;
            var lease=owner.Token;
            string other=L("勾选这个项目","Check this spot");
            Action cancel=null;
            int resumed=0;
            trace.Block=()=>{
                if(!entered.TrySetResult(true) || !release.Task.Wait(4000))
                    throw new TimeoutException("Toggle claim was repeated or not released.");
                Interlocked.Increment(ref resumed);
            };
            try {
                ToggleWords(1,word,false,id==1424?20800:19200);
                await GuideWait(()=>entered.Task.IsCompleted || job==null,"No toggle claim following two votes.");
                Require(entered.Task.IsCompleted && owner==job && takeover.Owns(owner) && toggling==session &&
                    session.Intent.Ready && !session.Intent.Claimed && !lease.IsCancellationRequested &&
                    trace.Checks==1 && trace.Claims==0 && trace.Calls==0 && trace.Receipts==0,
                    "The pending toggle was not held before the claim.");
                if(id==1439 || id==1440) {
                    await TypeDuringToggle(id,session,trace,release);
                    return;
                }
                if(id==1403) {
                    CancellationTokenSource detached;
                    cancel=takeover.Revoke(out detached);
                    Require(cancel!=null && detached==owner && !takeover.Armed && !lease.IsCancellationRequested,
                        "Could not detach precisely the current lease.");
                } else if(id==1405) {
                    ObserveToggle(session,1,L("取消勾选置顶","Uncheck Pin"),false,22400);
                    Require(session.Intent.Ended && takeover.Owns(owner) && !lease.IsCancellationRequested,
                        "A contradictory direction needed UI cancellation to retire the intent.");
                } else if(id==1406 || id==1421) {
                    ObserveToggle(session,1,"",false,22400);
                    Require(!session.Intent.Ready,"An empty recognition retained the pair.");
                    if(id==1406) {
                        ObserveToggle(session,1,word,false,25600);
                        Require(!session.Intent.Ready,"One fresh vote reused a vote preceding the gap.");
                    }
                } else if(id==1424) {
                    // This is a different target, not a stop or a new turn.
                    // Its partial must invalidate the pair before UI delivery.
                    ObserveToggle(session,1,other,false,22400);
                    Require(!session.Intent.Ready && !session.Intent.Ended && takeover.Owns(owner) &&
                        !lease.IsCancellationRequested && ToggleSpeech.Control(other,session.Field.Name,true)==null,
                        "A similar-sounding target retained the approved direction or ended the turn.");
                    ShowToggleWords(1,other,false);
                } else {
                    Require(id==1408,"Unknown toggle interruption.");
                    // Audio onset precedes the posted UI notification. Hold
                    // the latter until the worker has had a chance to claim.
                    session.Intent.Freeze(2);
                    Require(session.Intent.Ended && takeover.Owns(owner) && !lease.IsCancellationRequested,
                        "A second onset needed dispatcher cancellation to seal the intent.");
                }
                release.TrySetResult(true);
                await GuideWait(()=>Volatile.Read(ref resumed)==1 && liveInputFlight==null,
                    "The held native toggle did not settle.",6500);
                Require(trace.Checks==1 && trace.Claims==0 && trace.Calls==0 && !session.Intent.Claimed,
                    "A revoked vote or lease reached the provider.");
                if(id==1421 || id==1424) {
                    // Settle the first worker completely. A later matching
                    // final may wake a new check, never the parked claim.
                    trace.Block=null;
                    await CheckPin(session.Field.RuntimeKey,false,false);
                    Require(owner==job && takeover.Owns(owner) && toggling==session && recording &&
                        !lease.IsCancellationRequested && !session.Intent.Ready && !session.Intent.Ended &&
                        !session.Final && trace.Checks==1 && trace.Claims==0 && trace.Calls==0 &&
                        trace.Readbacks==0 && trace.Receipts==0 && liveInputFlight==null,
                        "The superseded pair did not leave the original phrase open and unchanged.");
                    ToggleWords(1,id==1421?word:other,true,0);
                    return;
                }
                if(id==1408 && toggling==session)ToggleHearing(2);
                if(toggling==session && id!=1403)ToggleWords(1,L("查看备注","Read Notes"),true,0);
                if(id==1403) {
                    await GuideWait(()=>job==null,"Detached permission needed an explicit cancellation.");
                    Require(!lease.IsCancellationRequested,"Detached permission relied on token cancellation.");
                }
            } finally {
                release.TrySetResult(true);
                trace.Block=null;
                if(cancel!=null)cancel();
            }
        }

        async Task ControlledToggle(int id,VoiceToggleSession session,ToggleTrace trace)
        {
            string word=id==1424 || id==1428 || id==1429?L("勾选这个选项","Check this box"):
                session.DesiredOn?L("勾选置顶","Check Pin"):L("取消勾选置顶","Uncheck Pin");
            session.Intent.Freeze(1);
            ToggleHearing(1);
            ToggleWords(1,word,false,16000);
            Require(!session.Intent.Ready && !session.Intent.Claimed && trace.Claims==0 && trace.Calls==0,
                "A single hypothesis authorized a checkbox change.");
            if(id==1428 || id==1429) {
                // Both partials are complete, separated by more than the
                // English ending guard. Let the dispatcher run before final.
                ToggleWords(1,word,false,22400);
                await Task.Delay(500);
                await CheckPin(session.Field.RuntimeKey,false,false);
                Require(trace.Heard.Count==2 && trace.Heard.All(h=>h.Phrase==1 && !h.Final &&
                    ToggleSpeech.Control(h.Text,session.Field.Name,true)=="on") &&
                    trace.Heard[1].Voiced-trace.Heard[0].Voiced>=125*32 &&
                    session==toggling && !session.Final && recording && takeover.Owns(job) &&
                    !session.Intent.Claimed && !session.Intent.Ended && trace.Stages.Count==0 && trace.Checks==0 &&
                    trace.Claims==0 && trace.Calls==0 && liveInputFlight==null,
                    "Two complete partials should leave final-only approval waiting without any native request.");
                ToggleWords(1,id==1428?word:L("勾选这个选项卡","Check this box office"),true,0);
                return;
            }
            if(id==1419 || id==1420 || (id>=1432 && id<=1434)) {
                await ChangeBoundToggle(id,session,word,trace);return;
            }
            if(id==1403 || id==1405 || id==1406 || id==1408 || id==1421 || id==1424 || id==1439 || id==1440) {
                await InvalidateToggle(id,session,word,trace);return;
            }
            if(id==1407) {
                ToggleWords(1,word,false,16000);
                ToggleWords(1,word,false,15200);
                await Task.Delay(400);
                Require(toggling==session && takeover.Armed && !session.Intent.Ready && !session.Intent.Claimed &&
                    trace.Checks==0 && trace.Claims==0 && trace.Calls==0,"Repeated or older audio counted as a vote.");
                ToggleWords(1,L("查看备注","Read Notes"),true,0);
                return;
            }
            if(id==1401 || id==1412 || id==1438) {
                // Pause only the controlled fixture before readback. A sent
                // click is visible, but cannot produce a verified receipt.
                var release=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Desktop.ToggleTiming=stage=>{
                    if(id==1438)trace.Timing.Enqueue(Tuple.Create(stage,labTimer.ElapsedTicks));
                    if(stage=="dispatched" && !release.Task.Wait(3000))
                        throw new TimeoutException("Timed out holding the first provider echo.");
                };
                try {
                    ToggleWords(1,word,false,19200);
                    await GuideWait(()=>trace.CheckingWpf>=0 || job==null,"No visible pending checkbox status.");
                    Require(toggling==session && trace.Calls==1 && trace.DispatchNotices==1 &&
                        trace.CheckingWpf>=trace.Provider && trace.Receipts==0 && trace.Readbacks==0 &&
                        trace.Wpf<0 && !session.Verified && session.Intent.Claimed &&
                        session.State.Text==L("点击已发出 · 正在核实","Click sent · Verifying"),
                        "A pending provider update was missing or presented as verified.");
                    if(id==1438) {
                        var after=await CheckPin(session.Field.RuntimeKey,true,true);
                        var moved=One(after,"checkbox",session.Field.Name);
                        Require(moved.X>session.Field.X && trace.Calls==1 && trace.Readbacks==0 && !session.Verified,
                            "The real checkbox did not move between dispatch and readback.");
                    }
                } finally { release.TrySetResult(true);if(id!=1438)Desktop.ToggleTiming=null; }
                if(id==1438) {
                    await GuideWait(()=>job==null && liveInputFlight==null,"The moved checkbox kept its worker.");
                    var marks=trace.Timing.Select(t=>t.Item1).ToArray();
                    Require(marks.Contains("echo-query") && !marks.Contains("echo-guards") &&
                        !marks.Contains("echo-state") && trace.Stages.SequenceEqual(new[]{"bound","sent"}) &&
                        !session.Verified && trace.Wpf<0 && trace.Receipts==0 &&
                        LabNotices().Contains(L("未能核实结果","Unable to verify the result")),
                        "A moved checkbox passed the echo guard or the unverified status was missing.");
                    return;
                }
            } else ToggleWords(1,word,false,19200);
            if(id==1409) {
                await GuideWait(()=>trace.Lost!=0 || job==null,"No real toggle before losing the response.");
                Require(trace.Lost==1 && session.Intent.Claimed,"A failure before dispatch masked the missing response.");
                if(toggling==session)ToggleWords(1,word,true,0);
                return;
            }
            await GuideWait(()=>trace.Receipts!=0 || job==null,"No provisional checkbox result.",7500);
            if(id==1401 || id==1412) {
                await GuideWait(()=>trace.Wpf>=0 || job==null,"No verified checkbox frame.");
                string verified=session.State.Text;
                ShowToggleDispatch(session,job);
                Require(trace.Wpf>=trace.Verified && trace.Wpf>trace.CheckingWpf && trace.DispatchNotices==1 &&
                    session.Verified && session.State.Text==verified && verified.StartsWith(L("已核实","Verified")),
                    "A late progress callback replaced a verified checkbox status.");
            }
            Require(toggling==session && session.Intent.Claimed && trace.Receipts==1 && trace.Calls==1 &&
                trace.Claims==1 && trace.Readbacks==1 && decision==null && job!=null,
                "A verified change did not wait for the utterance to finish.");
            await CheckPin(session.Field.RuntimeKey,session.DesiredOn,true);
            if(id==1413) {
                session.Intent.Freeze(2);
                ToggleHearing(2);
                if(toggling==session)ToggleWords(1,word,true,0);
            } else {
                ToggleWords(1,word,false,22400);
                ToggleWords(1,word,false,25600);
                ToggleWords(1,word,true,0);
            }
        }

        static string ToggleDelta(long at,long end)
        {
            return at<0?"NA":(at-end).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        static string PrefixMs(long at,long from)
        {
            return at<0 || from<0?"NA":((at-from)*1000.0/Stopwatch.Frequency)
                .ToString("F2",System.Globalization.CultureInfo.InvariantCulture);
        }

        // The signature worker and the raw ancestry walk overlap. Keep their
        // spans separate and report only the actual wait after the walk.
        void ReportToggleChecks(int id,ToggleTrace trace)
        {
            var marks=trace.Timing.ToArray();
            int pass=0,attempt=0;
            bool sent=false;
            for(int i=0;i<marks.Length;i++) {
                string first=marks[i].Item1;
                if(first=="sent")sent=true;
                bool echo=first=="echo-query";
                if(!echo && first!="names")continue;
                var times=new Dictionary<string,long>();
                for(int j=i;j<marks.Length;j++) {
                    string key=marks[j].Item1;
                    if(j>i && (key==first || key=="begin"))break;
                    times[key]=marks[j].Item2;
                    if(key==(echo?"echo":"visible"))break;
                }
                Func<string,string,string> ms=(from,to)=>{
                    long a,b;
                    return times.TryGetValue(from,out a) && times.TryGetValue(to,out b)?PrefixMs(b,a):"NA";
                };
                if(echo) {
                    Console.WriteLine("Toggle echo case={0} lang={1} attempt={2} query_ms={3} guards_ms={4} state_ms={5} wait_ms={6}",
                        id,L("zh","en"),++attempt,ms(first,"echo-state"),ms(first,"echo-guards"),
                        ms("echo-guards","echo-state"),ms("echo-sleep","echo-awake"));
                    continue;
                }
                Console.WriteLine("Toggle visibility case={0} lang={1} pass={2} phase={3} total_ms={4} "+
                    "setup_ms={5} dispatch_ms={6} signature_ms={7} ancestry_ms={8} tab_owner_ms={9} leaf_ms={10} "+
                    "parents_ms={11} join_ms={12} surface_ms={13} selected_url_ms={14} front_clear_ms={15} "+
                    "front_box_ms={16} name_ms={17} point_ms={18} window_ms={19} back_box_ms={20} back_clear_ms={21}",
                    id,L("zh","en"),++pass,sent?"post":"pre",ms(first,"visible"),ms(first,"proof-start"),
                    ms("proof-start","trust-start"),ms("trust-start","trust-end"),ms("ancestry-start","ancestry-end"),
                    ms("ancestry-start","tab-owned"),ms("tab-owned","leaf-owned"),ms("leaf-owned","ancestry-end"),
                    ms("ancestry-end","proof-joined"),ms("proof-joined","surface-checked"),
                    ms("surface-checked","page-checked"),ms("page-checked","front-clear"),ms("front-clear","front-box"),
                    ms("front-box","name-checked"),ms("name-checked","point-checked"),ms("point-checked","window-checked"),
                    ms("window-checked","back-box"),ms("back-box","visible"));
            }
        }

        // Join after capture. The single preview worker returns and dispatches
        // synchronously before taking another item. Distinguish quiet previews
        // with equal voiced offsets by their actual padded request lengths.
        void ReportToggleTransport(int id,ToggleTrace trace,long start)
        {
            if(!trace.Quick)return;
            var samples=new List<PrefixTimes>();
            PrefixTimes current=null;
            int last=-1;
            foreach(var mark in trace.Audio) {
                if(mark.Stage=="queue") {
                    if(samples.Count>0 && (mark.Tick<samples.Last().Queued.Tick ||
                        mark.Voiced<samples.Last().Queued.Voiced))trace.Errors++;
                    samples.Add(new PrefixTimes { Queued=mark });
                } else if(mark.Stage=="begin") {
                    int at=samples.FindLastIndex(p=>p.Queued.Voiced==mark.Voiced && p.Queued.Bytes==mark.Bytes);
                    if(at<=last || (current!=null && (current.Returned<0 || mark.Tick<current.Returned))) {
                        trace.Errors++;continue;
                    }
                    current=samples[at];last=at;
                    if(mark.Tick<current.Queued.Tick)trace.Errors++;
                    current.Begin=mark.Tick;
                } else if(current==null || current.Queued.Voiced!=mark.Voiced)trace.Errors++;
                else if(mark.Stage=="host") {
                    if(current.Host>=0 || current.Returned<0 || mark.Tick<current.Returned)trace.Errors++;
                    current.Host=mark.Tick;
                } else {
                    if(mark.Bytes!=current.Queued.Bytes || current.Returned>=0 || mark.Tick<current.Begin)trace.Errors++;
                    current.Returned=mark.Tick;
                    current.Failed=mark.Stage=="error";
                }
            }
            var delivered=samples.Where(p=>p.Host>=0).ToArray();
            var heard=trace.Heard.Where(h=>!h.Final).ToArray();
            if(!delivered.Select(p=>p.Queued.Voiced).SequenceEqual(heard.Select(h=>h.Voiced)))trace.Errors++;
            for(int i=0;i<Math.Min(delivered.Length,heard.Length);i++)
                if(delivered[i].Host*1000/Stopwatch.Frequency>heard[i].At)trace.Errors++;
            long origin=start*Stopwatch.Frequency/1000;
            for(int i=0;i<samples.Count;i++) {
                var s=samples[i];
                string status=s.Begin<0?(i<last?"superseded":"unstarted"):s.Failed?"error":
                    s.Returned<0?"inflight":s.Host<0?"undelivered":"delivered";
                Console.WriteLine("Toggle transport case={0} lang={1} seq={2} voiced_ms={3} pcm_ms={4} "+
                    "queued_ms={5} begin_ms={6} returned_ms={7} host_ms={8} wait_ms={9} decode_ms={10} handoff_ms={11} status={12}",
                    id,L("zh","en"),i+1,s.Queued.Voiced/32,s.Queued.Bytes/32,PrefixMs(s.Queued.Tick,origin),
                    PrefixMs(s.Begin,origin),PrefixMs(s.Returned,origin),PrefixMs(s.Host,origin),
                    PrefixMs(s.Begin,s.Queued.Tick),PrefixMs(s.Returned,s.Begin),PrefixMs(s.Host,s.Returned),status);
            }
        }

        static void CheckFinalToggle(int id,ToggleTrace trace,VoiceToggleSession session,bool success)
        {
            var last=trace.Heard.LastOrDefault();
            Require(last!=null && last.Final && trace.Heard.Count(h=>h.Final)==1 &&
                trace.Heard.All(h=>h.Phrase==1) && session.Final && session.Confirmed==success &&
                ToggleSpeech.Control(last.Text,session.Field.Name,false)==(success?"on":null),
                "The full phrase must be recognized once and determine the outcome.");
            Console.WriteLine("Toggle final-only case={0} lang={1} partials={2} heard_at_bound={3} "+
                "bound_vs_final_ms={4} claim_vs_final_ms={5} sent_vs_final_ms={6} verified_vs_final_ms={7}",
                id,L("zh","en"),trace.Heard.Count-1,trace.HeardAtBound,ToggleDelta(trace.BoundAt,last.At),
                ToggleDelta(trace.Claim,last.At),ToggleDelta(trace.Provider,last.At),ToggleDelta(trace.Verified,last.At));
            if(success)Require(trace.Stages.SequenceEqual(new[]{"bound","sent","verified"}) &&
                trace.HeardAtBound==trace.Heard.Count && trace.HeardAtClaim==trace.Heard.Count &&
                trace.BoundAt>=last.At && trace.Claim>=trace.BoundAt && trace.Provider>=trace.Claim &&
                trace.Readback>=trace.Provider && trace.Verified>=trace.Readback,
                "The only native check and click must follow the matching final.");
            else Require(trace.Stages.Count==0 && trace.HeardAtBound<0 && trace.Checks==0 &&
                trace.Claims==0 && trace.Calls==0 && !session.Intent.Claimed,
                "An extended or compound phrase started a native checkbox request.");
        }

        static int ToggleLead(int id) { return id==1435?18:id==1436?20:0; }

        static byte[] ToggleAudio(int id,bool chinese,string phrase)
        {
            var raw=SpokenDesktop.Synthesize(chinese,phrase);
            int lead=ToggleLead(id);
            if(lead==0)return raw;
            // The offline N4 probe used 618/620 ms. Its first 600 ms are
            // whole 25 ms idle frames, already supplied by the live source.
            int bytes=lead*SpeechAudio.BytesPerSecond/1000;
            var shifted=new byte[bytes+raw.Length];
            Buffer.BlockCopy(raw,0,shifted,bytes,raw.Length);
            return shifted;
        }

        string ToggleAudioError(int id,ToggleTrace trace,long start,long onset,int starts,int version)
        {
            ReportToggleTransport(id,trace,start);
            // These are actual decoder results in arrival order, including
            // empty recognition. The synthesis prompt never casts a vote.
            var label=L("置顶","Pin");
            string expected=FixtureDesktop.InitiallyChecked(id)?"off":"on";
            long end=start+labSpeech.SpeechEnd;
            ToggleObservation a=null,b=null,last=null,veto=null;
            int progress=0,finals=0;
            bool matchingFinal=false,needsEnding=false;
            for(int i=0;i<trace.Heard.Count;i++) {
                var sample=trace.Heard[i];
                string word=ToggleSpeech.Control(sample.Text,label,!sample.Final);
                Console.WriteLine("Toggle phrase={0} final={1} at_ms={2} voiced_ms={3} control={4} [{5}]",
                    sample.Phrase,sample.Final,sample.At-start,sample.Voiced/32,word??"-",sample.Text);
                if(sample.Phrase!=1)trace.Errors++;
                if(word=="stop" && veto==null) {
                    string words=Words(sample.Text);
                    if(words.StartsWith(L("不要勾选","don t check"),StringComparison.Ordinal) ||
                        (!Ui.Chinese && words.StartsWith("do not check",StringComparison.Ordinal)))veto=sample;
                }
                if(sample.Final) {
                    last=sample;finals++;matchingFinal=word==expected;continue;
                }
                if(i>=trace.HeardAtClaim)continue;
                if(word!=expected) { a=b=null;needsEnding=false; }
                else if(sample.Voiced>progress) {
                    if(ToggleIntent.NeedsEnding(sample.Text))needsEnding=true;
                    if(a==null)a=sample;
                    else if(b==null && (!needsEnding || sample.Voiced-a.Voiced>=125*32))b=sample;
                }
                progress=Math.Max(progress,sample.Voiced);
            }
            long final=last==null?-1:last.At;
            bool pair=a!=null && b!=null && a.At>=start && b.At>=a.At &&
                b.At<=trace.Claim && b.Voiced>a.Voiced && a.Voiced>0;
            // Keep the native timing independent of both the stage probe
            // and its blocking gates. Format only fixed labels after capture.
            var labels=new[]{"begin","tree","request","cached","attributes","surface","names","visible","state",
                "ready","withdrawn","sent","echo","verified"};
            ReportToggleChecks(id,trace);
            Console.WriteLine("Toggle timeline case={0} lang={1} vs_end_ms=[{2}]",id,L("zh","en"),
                string.Join(" ",trace.Timing.SkipWhile(t=>t.Item1!="begin").Where(t=>labels.Contains(t.Item1))
                    .Select(t=>t.Item1+"="+ToggleDelta(t.Item2*1000/Stopwatch.Frequency,end))));
            Console.WriteLine("Toggle evidence case={0} lang={1} input_ms={2} audio_ms={3} fine_ms={4} onset_ms={5} "+
                "first_voiced_ms={6} second_voiced_ms={7} vote1_vs_end_ms={8} vote2_vs_end_ms={9} pair={10} "+
                "claim_vs_end_ms={11} sent_vs_end_ms={12} readback_vs_end_ms={13} verified_vs_end_ms={14} "+
                "final_vs_end_ms={15} veto_vs_end_ms={16} starts={17} finals={18} errors={19}",
                id,L("zh","en"),start,labSpeech.SpeechEnd,labSpeech.ShortFrameEnd,ToggleDelta(onset,start),
                a==null?0:a.Voiced/32,b==null?0:b.Voiced/32,ToggleDelta(a==null?-1:a.At,end),
                ToggleDelta(b==null?-1:b.At,end),pair,ToggleDelta(trace.Claim,end),ToggleDelta(trace.Provider,end),
                ToggleDelta(trace.Readback,end),ToggleDelta(trace.Verified,end),ToggleDelta(final,end),
                ToggleDelta(veto==null?-1:veto.At,end),starts,finals,trace.Errors);
            if(starts!=1 || voice.OnsetVersion!=version+1 || onset<start-10 || onset>=end || trace.Errors!=0)
                return "Missing or unexpected real audio onset or recognition error.";
            if(id==1411) {
                if(veto==null || veto.At<onset || finals>1 || trace.Claims!=0 || trace.Calls!=0)
                    return "The spoken negation was not explicitly recognized or sent an edit.";
                return null;
            }
            if(id==1422 || id==1423 || id==1425 || ToggleLead(id)!=0) {
                bool rejected=finals==1 && final>=end && final<=elapsed && Words(last.Text).Any(char.IsLetterOrDigit) &&
                    ToggleSpeech.Control(last.Text,label,false)==null;
                if(ToggleLead(id)!=0) {
                    int lead=ToggleLead(id);
                    var hints=trace.Heard.Where(h=>!h.Final).ToArray();
                    var hits=hints.Where(h=>ToggleSpeech.Control(h.Text,label,true)==expected).Select(h=>h.Voiced/32);
                    Console.WriteLine("Toggle phase case={0} lang={1} lead_ms={2} samples={3} frame_ms=25 "+
                        "previews={4} matching_voiced_ms=[{5}] rejected_final={6} claims={7} provider_calls={8}",
                        id,L("zh","en"),lead,lead*16,hints.Length,string.Join(",",hits),rejected,trace.Claims,trace.Calls);
                    if(!trace.Quick || hints.Length==0 || !rejected || trace.Claims!=0 || trace.Calls!=0)
                        return "The shifted near-match must produce live previews and one unrelated final without a click.";
                    return null;
                }
                bool denied=veto!=null && veto.At>=onset && veto.At<=elapsed && finals<=1 && !matchingFinal;
                if(elapsed<end || (!rejected && !denied) || trace.Claims!=0 || trace.Calls!=0)
                    return "Expected a complete unrelated transcript or explicit veto without a checkbox action.";
                return null;
            }
            if(id==1426 || id==1427) {
                // A complete opposite command retires the turn immediately.
                // A partial can therefore be the last decoder callback.
                string direction=id==1426?"on":"off";
                string command=id==1426?L("勾选这个选项","check this box"):L("取消勾选这个选项","uncheck this box");
                var reverse=trace.Heard.FirstOrDefault(h=>h.Phrase==1 && h.At>=onset && h.At<=elapsed &&
                    (h.Final?h.At>=end:h.Voiced>0) && ToggleSpeech.Control(h.Text,label,!h.Final)==direction &&
                    (Words(h.Text)==command || (id==1427 && !Ui.Chinese && Words(h.Text)=="un check this box")));
                Console.WriteLine("Toggle reverse case={0} lang={1} direction={2} recognized={3} vs_end_ms={4}",
                    id,L("zh","en"),direction,reverse==null?"missing":reverse.Final?"final":"partial",
                    ToggleDelta(reverse==null?-1:reverse.At,end));
                if(reverse==null || direction==expected || finals>1 || matchingFinal || trace.Claims!=0 || trace.Calls!=0)
                    return "Expected a complete opposite checkbox command without a claim or provider call.";
                return null;
            }
            if(id==1430 || id==1431 || id==1437) {
                string text=id==1430?L("勾选这个选项并保存","check this box and save"):
                    id==1437?L("勾选这个选项卡","check this box office"):L("勾选这个选项","check this box");
                if(finals!=1 || final<end || elapsed<final || Words(last.Text)!=text || matchingFinal!=(id==1431))
                    return "Missing or incorrect complete transcript for the wait-for-final option.";
                return null;
            }
            if(finals!=1 || !matchingFinal || final<end || elapsed<final)
                return "The approved recording did not finish with a matching first transcript.";
            if(trace.Claim<onset || trace.Provider<trace.Claim || trace.Readback<trace.Provider ||
                trace.Verified<trace.Readback || (trace.Claim<final && !pair))
                return "Missing two independent voiced votes or a complete final followed by a checked-state receipt.";
            // Preserve the published 50 ms last-loud-block deadline. A native
            // send or an echo without UI verification cannot satisfy it.
            return pair && trace.Verified<end?null:"First verified checkbox change was late.";
        }

        async Task VoiceToggleLab(Shot initial,int id)
        {
            bool spoken=FixtureDesktop.IsSpokenToggle(id);
            bool waitForFinal=(id>=1428 && id<=1431) || id==1437;
            bool uncheck=FixtureDesktop.InitiallyChecked(id);
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && shortcuts==null &&
                FixtureDesktop.IsToggleCase(id) && SameFixture(initial) && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && mode=="background" && labSpeech!=null && labSpeech.KeepAlive &&
                !recording && job==null && decision==null && !takeover.Armed && voice.CaptureReleased &&
                toggling==null && toggleTrace==null && Desktop.ToggleProbe==null && Desktop.ToggleTiming==null,
                "Voice toggle requires the private Edge fixture with an isolated PCM source.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            if(id==1409)CheckToggleReviewTrace();
            var worker=OfflineActionLab?offlineVoice:null;
            string language=Ui.Chinese?"zh-CN":"en-US";
            if(OfflineActionLab) {
                Require(FixtureDesktop.ActionFixture(offlineCase)==id && worker!=null && worker.Available &&
                    worker.ProcessId>0 && offlineChinese==Ui.Chinese && voice.PortableTranscribe==null &&
                    !prefs.Bilingual && !prefs.PreferWindowsSpeech && string.IsNullOrEmpty(prefs.SpeechEndpoint),
                    "Expected the enabled offline worker before checkbox review.");
            } else {
                // Controlled cases also select the bilingual route, with a silent source.
                if(!spoken) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
                Require(prefs.Bilingual && !prefs.PreferWindowsSpeech &&
                    prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                    prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1"),"Unexpected speech profile.");
            }
            var label=L("置顶","Pin");
            var pin=One(initial,"checkbox",label);
            Require(pin.Enabled && !string.IsNullOrEmpty(pin.RuntimeKey) && pin.Value==(uncheck?"On":"Off"),
                "Unexpected initial checkbox or state.");
            string permission=uncheck?L("允许语音取消勾选","Allow voice uncheck"):L("允许语音勾选","Allow voice check");
            string phrase=id==1402?L("勾选置顶这个选项","Check the Pin checkbox, please"):
                id==1417?L("勾选这个选项，谢谢","Check this box for me, please"):
                id==1418?L("取消勾选这个选项，谢谢","Uncheck this box for me, please"):
                id==1422?L("勾选这个项目","Check this spot"):
                id==1423?L("勾选同步","Check the sync checkbox"):
                id==1425?L("勾选这个选手","Check this bot"):
                ToggleLead(id)!=0?L("勾选这个选集","Check this bot"):
                id==1427?L("取消勾选这个选项","Uncheck this box"):
                id==1430?L("勾选这个选项并保存","Check this box and save"):
                id==1437?L("勾选这个选项卡","Check this box office"):
                id==1410 || id==1426 || id==1431?L("勾选这个选项","Check this box"):L("不要勾选置顶","Don't check the Pin checkbox");
            var pcm=spoken?await Task.Run(()=>ToggleAudio(id,Ui.Chinese,phrase)):null;
            int starts=0,version=voice.OnsetVersion;
            long onset=-1,start=-1;
            var trace=new ToggleTrace();
            Action<int> began=n=>{
                if(n!=++starts)Interlocked.Increment(ref trace.Errors);
                onset=labTimer.ElapsedMilliseconds-(Stopwatch.GetTimestamp()-voice.DetectedAt)*1000/Stopwatch.Frequency;
            };
            Action<string> failed=msg=>Interlocked.Increment(ref trace.Errors);
            Action<int> missed=n=>Interlocked.Increment(ref trace.Errors);
            try {
                toggleTrace=trace;
                voice.PhraseStarted+=began;
                voice.PhraseMissed+=missed;
                voice.Error+=failed;
                Desktop.ToggleProbe=stage=>{
                    if(waitForFinal && stage=="bound") {
                        // Sequence and time both matter. A partial can arrive
                        // in the same stopwatch millisecond as the final.
                        lock(trace)if(trace.HeardAtBound<0) {
                            trace.HeardAtBound=trace.Heard.Count;
                            trace.BoundAt=labTimer.ElapsedMilliseconds;
                        }
                    }
                    trace.Stages.Add(stage);
                    if(stage=="bound" && trace.Bound!=null)trace.Bound();
                    if(stage=="sent") {
                        trace.Provider=labTimer.ElapsedMilliseconds;
                        if(Interlocked.Increment(ref trace.Calls)==1 && id==1409) {
                            Interlocked.Increment(ref trace.Lost);
                            throw new InvalidOperationException("Simulated lost checkbox receipt.");
                        }
                    }
                    if(stage=="verified") {
                        trace.Readback=labTimer.ElapsedMilliseconds;
                        Interlocked.Increment(ref trace.Readbacks);
                    }
                };
                Button allow;
                Desktop.ToggleTiming=trace.Review.Native;
                try {
                    await BeginToggleReview(id,pin,trace);
                    firstReview=labTimer.ElapsedMilliseconds;
                    Require(decision!=null && !recording && !takeover.Armed && toggling==null,
                        "Missing separate checkbox approval.");
                    feed.UpdateLayout();
                    allow=Elements(feed).OfType<Button>().Single(b=>permission.Equals(b.Content));
                } catch {
                    ReportToggleReview(trace.Review,permission);
                    throw;
                } finally { Desktop.ToggleTiming=null; }
                if(!allow.IsEnabled) {
                    allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(!decision.Task.IsCompleted && !takeover.Armed,"Checkbox approval accepted a click-through.");
                }
                await GuideWait(()=>allow.IsEnabled && overlay!=null && overlay.Painted && overlay.InPlace,
                    "Checkbox approval was not ready.");
                var reviewed=await CheckPin(pin.RuntimeKey,uncheck,false);
                string consent=LabNotices();
                if(worker!=null)Require(consent.Contains("SenseVoice · "+language+" · "+L("离线","Offline")) &&
                    voice.PortableTranscribe==null && worker.Available && offlineVoice==worker,
                    "The review must disclose the offline recognizer before opening an audio session.");
                Require(consent.Contains(label) && consent.Contains(L("20 秒","20 seconds")) &&
                    consent.Contains(L("可在说完前点击","May click before you finish")) &&
                    starts==0 && trace.Claims==0 && trace.Calls==0 &&
                    !recording && voice.CaptureReleased && !takeover.Armed && decision!=null && !decision.Task.IsCompleted,
                    "Capture, provider change or missing field before approval.");
                if(waitForFinal) {
                    var review=decision;
                    var option=Elements(feed).OfType<CheckBox>().Single(b=>b.Name=="WaitForToggleFinal");
                    string caption=L("等整句听清后再点击","Wait for the full phrase before clicking");
                    Require(option.IsEnabled && option.IsVisible && option.IsChecked==false &&
                        (caption.Equals(option.Content) || Elements(option).OfType<TextBlock>().Any(t=>t.Text==caption)),
                        "Missing, mislabeled or preselected wait-for-final option.");
                    option.IsChecked=true;
                    option.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                    await CheckPin(pin.RuntimeKey,false,false);
                    Require(option.IsChecked==true && decision==review && !review.Task.IsCompleted && job!=null &&
                        allow.IsVisible && allow.IsEnabled && !recording && !takeover.Armed && voice.CaptureReleased &&
                        toggling==null && starts==0 && trace.Heard.Count==0 && trace.Stages.Count==0 && approvals==0,
                        "Selecting wait-for-final bypassed the separate approval.");
                }
                if(id==1404) {
                    var step=new Step { Op="toggle",Id=One(reviewed,"checkbox",label).Id };
                    var receipt=await Task.Run(()=>Desktop.Execute(reviewed,step,false,CancellationToken.None));
                    Require(receipt.Verified,"Could not arrange an independent checkbox edit.");
                    await CheckPin(pin.RuntimeKey,true,true);
                    Require(decision!=null && !decision.Task.IsCompleted && !recording && !takeover.Armed,
                        "Approval was lost before the external edit.");
                }
                int generation=voiceGeneration;
                if(id==1414) {
                    await LabConsent(permission,true);
                    // A queued click on the now detached button cannot undo rejection.
                    allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                } else {
                    allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
                }
                await GuideWait(()=>job==null || (toggling!=null && recording && !voice.CaptureReleased),
                    "No authorized checkbox session.",8500);
                var session=toggling;
                if(id==1414) {
                    Require(session==null && job==null && voiceGeneration==generation && trace.Stages.Count==0 &&
                        trace.Heard.Count==0 && trace.Checks==0,"A declined review opened a session or prepared input.");
                } else if(id==1404) {
                    // Closing prior audio invalidates its generation even when
                    // silent. Starting a new recording would advance it again.
                    Require(job==null && session==null && starts==0 && voice.CaptureReleased && voiceGeneration<=generation+1,
                        "The approval followed an already changed checkbox.");
                } else {
                    Require(session!=null && SameFixture(session.Scene) && session.Field.RuntimeKey==pin.RuntimeKey &&
                        session.Field.Value==pin.Value && session.DesiredOn!=uncheck && !session.Intent.Claimed &&
                        takeover.Owns(job) && recording && live && !voice.CommandSession() && decision==null,
                        "Wrong checkbox, source, permission or direction.");
                    if(worker!=null)Require(offlineVoice==worker && worker.Available &&
                        voice.PortableTranscribe==new Func<byte[],string,CancellationToken,string>(worker.Transcribe) &&
                        voice.Model=="sensevoice" && voice.Language==language && voice.WhisperPartials &&
                        voice.LocalDictationPreviews && string.IsNullOrEmpty(voice.Endpoint) &&
                        string.IsNullOrEmpty(voice.HintEndpoint) && string.IsNullOrEmpty(voice.Key),
                        "The approved recording must use the reviewed worker for both previews and finals.");
                    if(spoken) {
                        // Pre-roll only. Queue once, unmodified, at real time.
                        await Task.Delay(350);
                        Require(toggling==session && takeover.Owns(job) && !voice.CaptureReleased && trace.Calls==0,
                            "Recording was not active before the first sound.");
                        Desktop.ToggleTiming=stage=>trace.Timing.Enqueue(Tuple.Create(stage,labTimer.ElapsedTicks));
                        trace.Quick=voice.WatchQuickToggle((stage,voiced,bytes)=>trace.Audio.Enqueue(new PrefixMark {
                            Tick=labTimer.ElapsedTicks,Stage=stage,Voiced=voiced,Bytes=bytes
                        }));
                        start=labTimer.ElapsedMilliseconds;
                        labSpeech.Say(pcm,true);
                    } else await ControlledToggle(id,session,trace);
                }
                await GuideWait(()=>job==null && voice.CaptureReleased && liveInputFlight==null,
                    "Voice toggle did not release its recording and worker.",spoken?16000:8500);
                elapsed=labTimer.ElapsedMilliseconds;
                Desktop.ToggleTiming=null;
                if(id==1413) {
                    // Retired state must remain unusable even with delayed
                    // recognition and a second onset from the same source.
                    session.Intent.Freeze(2);
                    ObserveToggle(session,1,L("勾选置顶","Check Pin"),true,0);
                    ObserveToggle(session,2,L("取消勾选置顶","Uncheck Pin"),true,0);
                    Require(session.Intent.Ended && session.Intent.Claimed,"A retired intent was rearmed.");
                }
                await Task.Delay(650);
                bool success=id==1401 || id==1402 || id==1410 || id==1412 || id==1413 || (id>=1415 && id<=1418) ||
                    id==1421 || id==1428 || id==1431 || id==1433;
                int sent=success || id==1409 || id==1438?1:0;
                bool changed=sent==1 || id==1404 || id==1419;
                Console.WriteLine("Toggle result case={0} lang={1} controls={2} checks={3} claims={4} provider_calls={5} "+
                    "readbacks={6} receipts={7} lost={8} approvals={9} stages=[{10}]",id,L("zh","en"),
                    spoken?"synthetic":"controlled",trace.Checks,trace.Claims,trace.Calls,trace.Readbacks,
                    trace.Receipts,trace.Lost,approvals,string.Join(" ",trace.Stages));
                Console.WriteLine("Toggle render case={0} lang={1} receipt_ms={2} wpf_ms={3} receipt_to_wpf_ms={4} "+
                    "wpf_vs_end_ms={5} source={6}",id,L("zh","en"),ToggleDelta(trace.Verified,0),ToggleDelta(trace.Wpf,0),
                    ToggleDelta(trace.Wpf,trace.Verified),spoken?ToggleDelta(trace.Wpf,start+labSpeech.SpeechEnd):"NA",
                    trace.Wpf<0?"none":trace.NoticeReceipt?"notice":"card");
                Console.WriteLine("Toggle progress case={0} lang={1} notices={2} wpf_ms={3} sent_to_wpf_ms={4} "+
                    "wpf_vs_end_ms={5}",id,L("zh","en"),trace.DispatchNotices,ToggleDelta(trace.CheckingWpf,0),
                    ToggleDelta(trace.CheckingWpf,trace.Provider),spoken?ToggleDelta(trace.CheckingWpf,start+labSpeech.SpeechEnd):"NA");
                // Emit timing and both recognizer results even if the actual
                // page failed to change. Check the independent fixture before
                // rejecting a run solely for missing its acoustic deadline.
                string audioError=spoken?ToggleAudioError(id,trace,start,onset,starts,version):null;
                await CheckPin(pin.RuntimeKey,uncheck!=changed,changed,id==1439);
                if(worker!=null) {
                    // Report only decoder-backed previews. Controlled takeover
                    // injects votes and rejection never opens the recorder.
                    int previews=trace.Audio.Count(m=>m.Stage=="host");
                    bool retired=session==null || (session.Intent.Ended && !session.Intent.Ready);
                    Console.WriteLine("Offline toggle case={0} lang={1} source={2} previews={3} finals={4} sent={5} "+
                        "verified={6} retired={7} released={8} worker_alive={9}",offlineCase,language,
                        spoken?"synthetic":id==1414?"declined":"controlled",previews,
                        spoken?trace.Heard.Count(h=>h.Final):0,trace.Calls,trace.Receipts,retired,
                        voice.CaptureReleased,offlineVoice==worker && worker.Available);
                    Require(offlineVoice==worker && worker.Available && offlineChinese==Ui.Chinese && retired &&
                        (id!=1414 || voice.PortableTranscribe==null),"The worker or offline toggle lease changed unexpectedly.");
                    if(spoken)Require(trace.Quick && previews>0 &&
                        trace.Audio.Any(m=>m.Stage=="return" && m.Voiced>0 && m.Bytes>0) &&
                        !trace.Audio.Any(m=>m.Stage=="error") && trace.Heard.All(h=>h.Phrase==1) &&
                        previews==trace.Heard.Count(h=>!h.Final && h.Voiced>0),
                        "Missing or failed offline preview for this recording.");
                }
                if(ToggleLead(id)!=0)Require(session.Final && !session.Confirmed && !session.Intent.Claimed &&
                    !session.Verified && trace.Stages.All(stage=>stage=="bound"),
                    "The shifted near-match authorized or dispatched a checkbox change.");
                if(waitForFinal)CheckFinalToggle(id,trace,session,success);
                if(id==1421)Require(trace.Checks==2 && trace.Claims==1 && trace.HeardAtClaim==4 &&
                    trace.Heard.Count==4 && trace.Heard[3].Final && trace.Heard[3].Phrase==1 &&
                    trace.Stages.SequenceEqual(new[]{"bound","bound","sent","verified"}),
                    "The matching final must trigger a new full check and exactly one claim.");
                if(id==1424)Require(trace.Checks==1 && trace.Claims==0 && trace.Stages.SequenceEqual(new[]{"bound"}) &&
                    trace.Heard.Count==4 && trace.Heard.All(h=>h.Phrase==1) && !trace.Heard[2].Final &&
                    trace.Heard[3].Final && trace.Heard[2].Text==trace.Heard[3].Text &&
                    session.Final && !session.Confirmed && session.Intent.Ended && !session.Intent.Ready,
                    "A different target must retire the original pending click without a new attempt.");
                if(id==1439 || id==1440)Require(trace.Checks==1 && trace.Stages.SequenceEqual(new[]{"bound"}) &&
                    liveSubmit==null && session.Intent.Ended && !session.Intent.Ready && trace.Heard.Count==2,
                    "The original toggle or the pending submission was restored.");
                Require(job==null && liveInputFlight==null && toggling==null && !recording && !live &&
                    !takeover.Armed && voice.CaptureReleased && overlay==null && decision==null &&
                    input.Text==(id==1440?NotePrompt("Gold"):"") && heardViews.Count==0 &&
                    approvals==(id==1414?0:id==1439?2:1) && cancellations==(id==1414?1:0) &&
                    trace.Errors==0 && trace.Claims==sent && trace.Calls==sent && trace.DispatchNotices<=sent &&
                    trace.Readbacks==(success?1:0) && trace.Receipts==(success?1:0) && trace.Lost==(id==1409?1:0) &&
                    (sent==0 || trace.Checks==(id==1421?2:1)) && (session==null || session.Verified==success) &&
                    (!success || id==1413 || (session.Final && session.Confirmed)) &&
                    (session==null || session.Intent.Claimed==(sent==1)) && (spoken || (starts==0 && voice.OnsetVersion==version)),
                    "Unexpected checkbox action, retry, receipt or surviving permission.");
                Require(audioError==null,audioError);
            } finally {
                EndToggleReceiptFrames(null,EventArgs.Empty);
                if(trace.Quick)voice.WatchQuickToggle(null);
                Desktop.ToggleTiming=null;
                voice.PhraseStarted-=began;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                Stop();
                Desktop.ToggleProbe=null;
                toggleTrace=null;
            }
        }
    }
}
