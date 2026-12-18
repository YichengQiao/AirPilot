using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // All variants use the same numbered form and unmodified utterance.
        // The second button stays covered in #526 and reappears in #532.
        async Task ChoiceVoiceLab(Shot initial,int id)
        {
            bool transient=id==532,covered=id==526 || transient;
            Require((id==525 || covered) && offlineCase==id+2000 && mode=="background" &&
                SameFixture(initial) && job==null && decision==null && approvals==0 && cancellations==0 &&
                !takeover.Armed && !recording && !live,"Expected a new offline choice fixture.");
            CheckOfflineCommandWorker(false);
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool cn=Ui.Chinese;
            string answer=L("选第二个","Choose the second one");
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,answer));
            var run=new SpokenRun();
            long closed=-1,blocked=-1,observed=-1,restored=-1;
            string raw=null;
            Window cover=null;
            Action<int> onset=n=>{
                if(n!=1 || ++run.Starts!=1)run.Error="Extra choice onset.";
                run.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int> boundary=n=>{
                if(n!=1 || run.Starts!=1 || closed>=0)run.Error="Wrong choice boundary.";
                closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(n!=1 || ++run.Finals!=1 || closed<0)run.Error="Unexpected choice final.";
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
            };
            Action<int> missed=n=>run.Error="Missed choice.";
            Action<string> failed=text=>run.Error=text;
            voice.PhraseStarted+=onset;
            voice.CommandSegmentClosed+=boundary;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=failed;
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration,sound=voice.OnsetVersion;
                await SendLab(L("点击检查","Click Check"));
                var proof=await CheckChoices(initial);
                var list=choicesPending;
                var layer=overlay;
                Require(layer!=null && layer.Numbered && !layer.IsHitTestVisible && !layer.ShowActivated,
                    "Missing non-interactive numbered outlines.");
                foreach(var button in proof.Options)await CheckHighlight(proof.Scene,button);
                var left=proof.Options[0];var right=proof.Options[1];
                Func<Node,bool> visible=n=>Desktop.GuideVisible(proof.Scene,n.Id,CancellationToken.None);
                Require(await Task.Run(()=>visible(left) && visible(right)) && list==choicesPending &&
                    overlay==layer && layer.Painted && run.Starts==0 && job==null && decision==null,
                    "Both choices must be visible and idle before speech.");
                await InspectLab("","","");
                var history=recent.ToArray();var saved=prefs.History.ToArray();
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.SayCommand(pcm);
                long end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>run.Starts!=0 || run.Error!=null,"No offline choice onset.");
                Require(run.Error==null && run.Starts==1 && run.Onset>=start && run.Onset<end &&
                    run.Finals==0 && choicesPending==null && choicePanel==null && !layer.IsVisible &&
                    !proof.Last.IsEnabled && decision==null && job==null && !takeover.Armed,
                    "The spoken turn did not retire the original choice buttons.");
                if(transient) {
                    // Wait for an unobstructed onset. The next observation
                    // must come from the product's ongoing speech sampling.
                    Task<Desktop.SpeechView> baseline;
                    Require(heardViews.TryGetValue(1,out baseline) && baseline!=null &&
                        await baseline!=null && !list.Obscured && run.Finals==0 && PendingSpeech,
                        "Missing a clear initial speech sample.");
                    int before=Volatile.Read(ref Desktop.PanelOcclusions);
                    cover=CoverChoice(proof.Scene,right);
                    blocked=labTimer.ElapsedMilliseconds;
                    Require(blocked>=run.Onset && blocked<end && run.Finals==0,
                        "The temporary cover missed the utterance.");
                    // No test-side visibility query until the application
                    // has seen and recorded this exact group's obstruction.
                    await GuideWait(()=>list.Obscured || run.Finals!=0 || run.Error!=null,
                        "Speech sampling missed the temporary cover.");
                    observed=labTimer.ElapsedMilliseconds;
                    int seen=Volatile.Read(ref Desktop.PanelOcclusions)-before;
                    Require(seen>0 && list.Obscured && PendingSpeech && run.Finals==0 &&
                        decision==null && !takeover.Armed,"No product observation before the final.");
                    await CheckChoiceCover(proof.Scene,proof.Options,true);
                    cover.Close();cover=null;
                    await CheckChoiceCover(proof.Scene,proof.Options,false);
                    restored=labTimer.ElapsedMilliseconds;
                    Require(run.Finals==0 && PendingSpeech && list.Obscured && decision==null,
                        "Both choices must be visible again before transcription completes.");
                    Console.WriteLine("Transient choice case={0} lang={1} blocked_ms={2} observed_ms={3} "+
                        "visible_again_ms={4} product_occlusions={5}",offlineCase,L("zh","en"),
                        blocked-start,observed-start,restored-start,seen);
                } else if(covered) {
                    cover=new Window { Width=120,Height=60,WindowStyle=WindowStyle.None,ShowActivated=false,
                        Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray };
                    var handle=new WindowInteropHelper(cover);
                    cover.Show();
                    Require(PlaceGuideLab(handle.Handle,new IntPtr(-1),proof.Scene.Left+right.X,
                        proof.Scene.Top+right.Y,right.W,right.H,0x10),"Could not place the private cover.");
                    blocked=labTimer.ElapsedMilliseconds;
                    Require(blocked>=run.Onset && blocked<end && run.Finals==0 &&
                        await Task.Run(()=>!visible(right) && visible(left)) && run.Finals==0,
                        "The second button was not uniquely covered during the utterance.");
                }
                await GuideWait(()=>run.Finals!=0 || run.Error!=null,"Missing offline choice transcript.",25000);
                int rank;
                Console.WriteLine("Offline choice case={0} lang={1} onset_ms={2} cover_ms={3} speech_ms={4} "+
                    "closed_vs_end_ms={5} final_vs_end_ms={6} raw=[{7}]",offlineCase,L("zh","en"),run.Onset-start,
                    ScrollOffset(blocked,start),end-start,ScrollOffset(closed,end),ScrollOffset(run.Final,end),raw);
                Require(run.Error==null && run.Finals==1 && closed>=end && run.Final>=closed &&
                    ControlChoices.Parse(raw,list,out rank) && rank==2 &&
                    (Words(raw)==Words(answer) || (cn && Words(raw)=="选第2个")),
                    "The recognizer did not deliver a complete second-choice answer / "+run.Error);
                CheckOfflineCommandWorker(true);
                string refusal=L("候选目标已变化","Choices changed");
                await GuideWait(()=>decision!=null || (job==null && LabNotices().Contains(refusal)),
                    "No matching review or explicit choice rejection.",8000);
                if(covered) {
                    Require(decision==null && job==null && !takeover.Armed && blocked<run.Final &&
                        LabNotices().Contains(refusal),"A covered answer escaped to an approval.");
                    var current=await InspectLab("","","");
                    if(transient) {
                        Require(Desktop.ChoiceStamp(current)==proof.Stamp && list.Obscured &&
                            blocked<=observed && observed<=restored && restored<run.Final,
                            "The restored choices did not keep their original identity or observation.");
                        await CheckChoiceCover(current,proof.Options,false);
                    } else {
                        Require(Desktop.ChoiceStamp(current)==proof.Stamp && await Task.Run(()=>!visible(right) && visible(left)),
                            "The rejection was confounded by changed choices or lost occlusion.");
                        cover.Close();cover=null;
                    }
                } else {
                    firstReview=labTimer.ElapsedMilliseconds-end;
                    await CheckSelected(proof,true);
                    var button=SteeringApproval();
                    await GuideWait(()=>button.IsEnabled,"The independent choice approval stayed disabled.");
                    CheckListeningButton(button);
                    Require(approvals==0 && GroupButton()==null && !takeover.Armed,
                        "Selecting an option authorized a click.");
                    await Review("click",right.Name);
                }
                elapsed=labTimer.ElapsedMilliseconds-end;
                await Task.Delay(1000);
                await InspectLab("","",covered?"":" right");
                CheckOfflineCommandWorker(true);
                Require(run.Error==null && run.Starts==1 && run.Finals==1 && voiceGeneration==generation &&
                    voice.OnsetVersion==sound+1 && job==null && decision==null && !takeover.Armed &&
                    choicesPending==null && choicePanel==null && heardViews.Count==0 && input.Text=="" &&
                    approvals==(covered?0:1) && cancellations==0 && history.SequenceEqual(recent) &&
                    saved.SequenceEqual(prefs.History),"Late choice, new history or unexpected voice action.");
            } finally {
                if(cover!=null)cover.Close();
                voice.PhraseStarted-=onset;
                voice.CommandSegmentClosed-=boundary;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased,"Offline choice capture survived Stop.");
            CheckOfflineCommandWorker(false);
        }
    }
}
