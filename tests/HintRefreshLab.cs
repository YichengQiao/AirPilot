// A silent lab session supplies the actual recording lifetime. Inject only
// recognizer boundaries and results, with no microphone or model requests.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        internal void HintLabResult(int phrase,string words=null,bool final=false)
        {
            Session source;
            lock(gate) {
                if(!CommandCurrent(words==null?0:phrase) || (words==null && active.LatestPhrase!=phrase-1))
                    throw new InvalidOperationException("Unexpected lab recognition session.");
                source=active;
            }
            if(words==null)Onset(source,phrase,Stopwatch.GetTimestamp());
            else if(!final)Preview(source,phrase,words,()=>CommandSession(phrase));
            else if(words.Length==0)Unclear(source,phrase);
            else Transcript(source,phrase,words);
        }

        internal void HintLabLateFinal(int phrase,string words)
        {
            Session source;
            lock(gate) {
                if(!CommandCurrent(phrase+1) || active.Retired(phrase))
                    throw new InvalidOperationException("The two lab phrases did not overlap.");
                source=active;
            }
            Transcript(source,phrase,words);
        }
    }

    internal sealed partial class Cockpit
    {
        sealed class HintBarrier
        {
            internal readonly ConcurrentQueue<string> Checks=new ConcurrentQueue<string>();
            internal readonly TaskCompletionSource<bool> Release=new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Calls,Errors,Resumed;
        }
        volatile HintBarrier hintBarrier;

        partial void BeforeHintVisibility(int phrase,string words,CancellationToken stop)
        {
            var hold=hintBarrier;
            if(hold==null)return;
            int call=Interlocked.Increment(ref hold.Calls);
            if(Dispatcher.CheckAccess() || stop.IsCancellationRequested ||
                (call>1 && !hold.Release.Task.IsCompleted)) {
                Interlocked.Increment(ref hold.Errors);
                return;
            }
            hold.Checks.Enqueue(phrase+" "+words);
            // A native call can still be outstanding after cancellation.
            // Only the first provisional check is parked, never a final.
            if(call==1) {
                if(!hold.Release.Task.Wait(10000))Interlocked.Increment(ref hold.Errors);
                Interlocked.Increment(ref hold.Resumed);
            }
        }

        async Task HintLabOnset(int phrase)
        {
            voice.HintLabResult(phrase);
            await GuideWait(()=>PendingSpeech && spokenTurn.Phrase==phrase && heardViews.ContainsKey(phrase) &&
                heardViews[phrase].IsCompleted,"No speech baseline for hint "+phrase);
            Require(await heardViews[phrase]!=null && voice.CommandSession(phrase),"Wrong hint session or baseline.");
        }

        async Task HintRefreshLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && FixtureDesktop.IsHintRefreshCase(id) && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                !recording && !live && job==null && decision==null && !takeover.Armed && !LiveInputActive &&
                voice.CaptureReleased && !readingHint && overlay==null && tracking==null,"Expected idle private form.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            prefs.Bilingual=true;
            prefs.SelectLocalVoice(Ui.Chinese);
            if(FixtureDesktop.IsTemporaryPointerCase(id)) { await TemporaryPointerLab(initial,id);return; }
            if(id>=1512) { await FieldPrefixLab(initial,id);return; }
            bool stop=id==1507,final=id==1508,next=id==1509,repeat=id==1510;
            int phrase=next?2:1;
            string title=L("高亮标题","Highlight Title"),notes=L("高亮备注","Highlight Notes");
            string first=id==1511?PinCommand(true):title;
            string last=repeat?first:notes;
            var expected=One(initial,"field",repeat || final?L("标题","Title"):L("备注","Notes"));
            var barrier=new HintBarrier();
            var delivered=new List<string>();
            // Window.Show can render synchronously, before ShowLayer returns
            // and its caller assigns fieldHint. Check every rendered layer
            // against the one whose field and actual bounds we verify below.
            var painted=new HashSet<Overlay>();
            Overlay verifiedLayer=null;
            Action<int,string> partial=(n,text)=>delivered.Add(n+" "+text);
            EventHandler paint=delegate {
                if(overlay!=null && overlay.SpeechHint && overlay.Painted)painted.Add(overlay);
            };
            voice.PhrasePartial+=partial;
            CompositionTarget.Rendering+=paint;
            hintBarrier=barrier;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int version=voice.OnsetVersion,generation=voiceGeneration;
                await HintLabOnset(1);
                voice.HintLabResult(1,first);
                await GuideWait(()=>!barrier.Checks.IsEmpty || barrier.Errors!=0,"Missing first hint check.");
                Require(barrier.Errors==0 && readingHint && delivered.SequenceEqual(new[]{"1 "+first}) &&
                    barrier.Checks.SequenceEqual(delivered) && overlay==null,"First hint was not parked before drawing.");
                if(next) {
                    voice.HintLabResult(1,"",true);
                    await GuideWait(()=>!PendingSpeech && heardViews.Count==0,"First rejection did not retire.");
                    await HintLabOnset(2);
                }
                // While Title is being checked, skip a superseded checkbox
                // candidate entirely. The last callback must not need a third vote.
                if(id==1506)voice.HintLabResult(1,PinCommand(true));
                voice.HintLabResult(phrase,last);
                await GuideWait(()=>delivered.Count==(id==1506?3:2),"Latest preview was not delivered.");
                Require(delivered.Last()==phrase+" "+last && readingHint && barrier.Calls==1 && overlay==null &&
                    !takeover.Armed && job==null && decision==null,"Another read or action ran over the blocked hint.");
                if(stop) {
                    SwitchClick(handsFree);
                    await GuideWait(()=>!live && !recording && voice.CaptureReleased,"Stop waited for the parked provider.");
                } else if(final) {
                    voice.HintLabResult(1,title,true);
                    // The marker can paint before the task publishing it has retired.
                    await GuideWait(()=>job==null && CurrentGuide()!=null,"Final did not establish its own guide.");
                    Require(overlay!=null && !overlay.ShowActivated && !overlay.IsHitTestVisible &&
                        decision==null && tracking.Anchor.Resolve(initial)==expected,
                        "Unexpected final guide / active="+(overlay!=null && overlay.ShowActivated)+
                        " hits="+(overlay!=null && overlay.IsHitTestVisible)+" decision="+(decision!=null)+
                        " same="+(tracking!=null && tracking.Anchor.Resolve(initial)==expected));
                    await VerifyGuide(initial,expected);
                }
                var official=tracking;
                long released=labTimer.ElapsedMilliseconds;
                barrier.Release.TrySetResult(true);
                await GuideWait(()=>barrier.Resumed==1 && !readingHint,"Provisional visibility did not retire.");
                if(!stop && !final) {
                    await GuideWait(()=>fieldHint!=null && overlay!=null && overlay.Painted && overlay.HintPaintedAt>0 &&
                        overlay.SpeechHint && overlay.InPlace,"The last provisional hint was lost.");
                    verifiedLayer=overlay;
                    await CheckHighlight(initial,expected);
                    firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    Require(overlay==verifiedLayer && fieldHint!=null && !fieldHint.Confirmed && fieldHint.Phrase==phrase &&
                        fieldHint.Matches(initial,expected) && overlay.HintSerial==fieldHint.Serial &&
                        tracking==null && voice.CommandSession(phrase),"The wrong phrase or marker acquired a field hint.");
                    voice.HintLabResult(phrase,"",true);
                    await GuideWait(()=>!PendingSpeech && overlay==null && fieldHint==null,"Miss left a provisional marker.");
                }
                await Task.Delay(150);
                var checks=new List<string>{"1 "+first};
                if(!stop && !final && !repeat)checks.Add(phrase+" "+last);
                Require(verifiedLayer==null?painted.Count==0:painted.Count==1 && painted.Contains(verifiedLayer),
                    "Wrong provisional layer / expected serial="+(verifiedLayer==null?"none":verifiedLayer.HintSerial.ToString())+
                    " actual="+string.Join(",",painted.Select(layer=>layer.HintSerial)));
                Require(barrier.Errors==0 && barrier.Checks.SequenceEqual(checks),
                    "Hint checks / errors="+barrier.Errors+" actual="+string.Join(" | ",barrier.Checks));
                Require(!readingHint && fieldHint==null && (final?official!=null && CurrentGuide()==official:
                    tracking==null && overlay==null),"Stale outline / busy="+readingHint+" hint="+(fieldHint!=null)+
                    " guide="+(tracking!=null)+" overlay="+(overlay!=null));
                Require(!PendingSpeech && heardViews.Count==0 && target==browser && voice.OnsetVersion==version+phrase &&
                    (stop?!recording && !live:recording && live && voiceGeneration==generation && voice.CommandSession(phrase)),
                    "Wrong speech lifetime / pending="+PendingSpeech+" views="+heardViews.Count+" same="+(target==browser)+
                    " onsets="+(voice.OnsetVersion-version)+" recording="+recording+" live="+live+
                    " restarts="+(voiceGeneration-generation)+" current="+voice.CommandSession(phrase));
                Require(job==null && decision==null && approvals==0 && !takeover.Armed && previous==null,
                    "Unexpected work / job="+(job!=null)+" decision="+(decision!=null)+" approvals="+approvals+
                    " armed="+takeover.Armed+" previous="+(previous!=null));
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Controlled hint {0} lang={1} partials={2} checks={3} released_ms={4} events=[{5}]",
                    id,L("zh","en"),delivered.Count,barrier.Calls,released,events);
            } finally {
                barrier.Release.TrySetResult(true);
                hintBarrier=null;
                voice.PhrasePartial-=partial;
                CompositionTarget.Rendering-=paint;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Hint fixture did not close.");
        }

        // Keep the browser's own surface unchanged. Only a separate, inactive
        // window on the private desktop covers the target's physical bounds.
        static Window CoverHintTarget(Shot scene,Node node)
        {
            var cover=new Window { Width=120,Height=60,WindowStyle=WindowStyle.None,
                ShowActivated=false,Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray };
            try {
                var handle=new WindowInteropHelper(cover);
                cover.Show();
                Require(PlaceGuideLab(handle.Handle,new IntPtr(-1),scene.Left+node.X,scene.Top+node.Y,
                    node.W,node.H,0x10),"Could not cover the temporary target.");
                return cover;
            } catch { cover.Close();throw; }
        }

        async Task TemporaryPointerLab(Shot initial,int id)
        {
            bool coveredFirst=id==1552,retarget=id==1553,stop=id==1554,next=id==1555,box=id==1556;
            bool coverAfter=id==1551 || box;
            int phrase=next?2:1;
            var browser=target;
            var first=box?One(initial,"checkbox",L("置顶","Pin")):One(initial,"button",L("保存","Save"));
            var expected=retarget?One(initial,"field",L("备注","Notes")):first;
            string start=box?PinCommand(true):L("点击保存","Click Save"),notes=L("在备注","Fill Notes");
            var barrier=new HintBarrier();
            var delivered=new List<string>();
            var layers=new HashSet<Overlay>();
            bool unexpected=false,retired=false;
            long removal=-1;
            Overlay shown=null;
            Window cover=null;
            Action<int,string> partial=(n,text)=>delivered.Add(n+" "+text);
            EventHandler observe=delegate {
                if(overlay!=null) {
                    if(retired || (layers.Add(overlay) && !overlay.IsValueHint(initial,expected)))unexpected=true;
                }
                if(job!=null || decision!=null || fieldHint!=null || tracking!=null || takeover.Armed ||
                    LiveInputActive || previous!=null)unexpected=true;
            };
            Require(Desktop.CopyLabRead==null && hintBarrier==null &&
                await Task.Run(()=>Desktop.GuideVisible(initial,first.Id,CancellationToken.None)),
                "The initial pointer target was not unobstructed.");
            hintBarrier=barrier;
            voice.PhrasePartial+=partial;
            CompositionTarget.Rendering+=observe;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int version=voice.OnsetVersion,generation=voiceGeneration;
                await HintLabOnset(1);
                if(coveredFirst) {
                    cover=CoverHintTarget(initial,first);
                    Require(!await Task.Run(()=>Desktop.GuideVisible(initial,first.Id,CancellationToken.None)),
                        "The initial cover missed its target.");
                }
                voice.HintLabResult(1,start);
                await GuideWait(()=>!barrier.Checks.IsEmpty || barrier.Errors!=0,"Missing pointer visibility check.");
                Require(barrier.Errors==0 && readingHint && delivered.SequenceEqual(new[]{"1 "+start}) &&
                    barrier.Checks.SequenceEqual(delivered) && overlay==null,"Pointer drew before visibility was checked.");
                if(retarget) {
                    voice.HintLabResult(1,notes);
                    await GuideWait(()=>delivered.Count==2,"The corrected target was not delivered.");
                    Require(delivered[1]=="1 "+notes,"Wrong corrected pointer request.");
                } else if(stop) {
                    SwitchClick(handsFree);
                    await GuideWait(()=>!recording && !live && voice.CaptureReleased,"Stop waited for the visibility check.");
                } else if(next) {
                    await HintLabOnset(2);
                    Require(spokenTurn.Early==null && spokenTurn.Guide==null && heardViews.ContainsKey(1),
                        "The next phrase inherited an unfinished pointer.");
                }
                Require(readingHint && barrier.Calls==1 && overlay==null && job==null && decision==null,
                    "Another check or task ran while visibility was blocked.");
                long released=labTimer.ElapsedMilliseconds;
                barrier.Release.TrySetResult(true);
                await GuideWait(()=>barrier.Resumed==1 && !readingHint,"Pointer visibility check did not retire.");
                if(coverAfter || retarget) {
                    await GuideWait(()=>overlay!=null && overlay.SpeechHint && overlay.Painted && overlay.InPlace,
                        "Temporary pointer was never painted.");
                    shown=overlay;
                    await CheckHighlight(initial,expected);
                    firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    Require(shown==overlay && shown.IsValueHint(initial,expected) && shown.StillPointsTo(initial) &&
                        fieldHint==null && tracking==null && PendingSpeech && voice.CommandSession(1),
                        "Wrong geometry, authority or lifetime for a temporary pointer.");
                    if(coverAfter) {
                        cover=CoverHintTarget(initial,first);
                        long covered=labTimer.ElapsedMilliseconds;
                        Require(!await Task.Run(()=>Desktop.GuideVisible(initial,first.Id,CancellationToken.None)),
                            "Independent hit test still saw the covered target.");
                        await GuideWait(()=>overlay==null && !shown.IsVisible,"A silent covered target stayed marked.",2200);
                        removal=labTimer.ElapsedMilliseconds-covered;
                        // The normal lifetime is 2600 ms, starting strictly
                        // after release. Natural expiry cannot satisfy this.
                        Require(labTimer.ElapsedMilliseconds-released<2500 && delivered.Count==1 &&
                            barrier.Calls==1 && PendingSpeech && voice.CommandSession(1),
                            "Pointer expired or received new speech instead of reacting to obstruction.");
                    }
                } else Require(overlay==null && layers.Count==0,"A rejected pointer escaped its check.");
                if(cover!=null) {
                    retired=true;
                    cover.Close();cover=null;
                    var clear=await InspectLab("","","");
                    var node=One(clear,first.Role,first.Name);
                    Require(SameLabNode(first,node) && clear.Surface==initial.Surface &&
                        await Task.Run(()=>Desktop.GuideVisible(clear,node.Id,CancellationToken.None)),
                        "Removing the cover did not restore the same visible target.");
                }
                if(next) {
                    voice.HintLabLateFinal(1,start);
                    await GuideWait(()=>!heardViews.ContainsKey(1),"The late first final was not processed.");
                }
                if(!stop && !retarget) {
                    // No recognizer callbacks or fixture reads in this interval.
                    // Wait for real periodic samples, not just a dispatcher turn.
                    int reads=0;
                    Desktop.CopyLabRead=t=>{ if(t.Handle==browser.Handle)Interlocked.Increment(ref reads); };
                    try {
                        await GuideWait(()=>Volatile.Read(ref reads)>=2 && speechRead==null,
                            "Periodic observation stopped before revival could be excluded.");
                    } finally { Desktop.CopyLabRead=null; }
                    Require(PendingSpeech && spokenTurn.Phrase==phrase && voice.CommandSession(phrase) &&
                        overlay==null && job==null && decision==null,"A retired pointer or its action revived.");
                }
                if(!stop) {
                    voice.HintLabResult(phrase,"",true);
                    await GuideWait(()=>!PendingSpeech && heardViews.Count==0 && overlay==null,"Rejection kept a pointer.");
                }
                await Task.Delay(150);
                Require(!unexpected && (shown==null?layers.Count==0:layers.Count==1 && layers.Contains(shown) &&
                    !shown.IsVisible) && barrier.Errors==0 && barrier.Checks.SequenceEqual(delivered) &&
                    delivered.Count==(retarget?2:1),"Unexpected pointer, duplicate check or action.");
                Require(target==browser && voice.OnsetVersion==version+phrase &&
                    (stop?!recording && !live:recording && live && voiceGeneration==generation && voice.CommandSession(phrase)) &&
                    !readingHint && !PendingSpeech && heardViews.Count==0 && overlay==null && tracking==null &&
                    fieldHint==null && job==null && decision==null && previous==null && approvals==0 && cancellations==0 &&
                    !LiveInputActive && !takeover.Armed,"Unexpected speech lifetime, authorization or pending command.");
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Controlled pointer {0} lang={1} checks={2} layers={3} removal_ms={4} events=[{5}]",
                    id,L("zh","en"),barrier.Calls,layers.Count,removal,events);
            } finally {
                barrier.Release.TrySetResult(true);
                if(cover!=null)cover.Close();
                hintBarrier=null;
                voice.PhrasePartial-=partial;
                CompositionTarget.Rendering-=observe;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession() && !live && !recording &&
                overlay==null && job==null && decision==null,"Temporary pointer fixture did not close.");
        }

        async Task UpdateFieldHint(Shot initial,Node field,Overlay original,string text,int checks,bool covered)
        {
            var parsed=Local.Parse(initial,text,null);
            Require(parsed!=null && parsed.Op=="set" && Rules.Bound(initial,parsed)==field &&
                SpokenField.EditPrefix(initial,text)==null,"Expected a complete local field edit, not a prefix.");
            Require(overlay==original && original.InPlace,"The marker vanished before the next hypothesis.");
            voice.HintLabResult(1,text);
            await GuideWait(()=>hintBarrier.Checks.Count==checks && !readingHint,
                "The full edit did not finish its visibility check.");
            Require(hintBarrier.Checks.Last()=="1 "+text && fieldHint==null && tracking==null &&
                job==null && decision==null && !takeover.Armed && PendingSpeech && voice.CommandSession(1),
                "The full hypothesis bypassed visibility checks or acquired authority.");
            if(covered) {
                Require(overlay==null && !original.IsVisible,"A hidden field retained a speech outline.");
                return;
            }
            Require(overlay==original && original.InPlace && original.SpeechHint && !original.Following &&
                original.HintSerial==0,"A growing edit replaced the original outline or made it referable.");
            await CheckHighlight(initial,field);
        }

        async Task CoverFieldHint(Shot initial,Node field,Overlay original,string text)
        {
            // An owned popup invalidates the browser surface itself. Keep
            // the page valid so the live hit test must detect the occlusion.
            var cover=new Window { Width=120,Height=60,WindowStyle=WindowStyle.None,
                ShowActivated=false,Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray };
            try {
                var handle=new WindowInteropHelper(cover);
                cover.Show();
                Require(PlaceGuideLab(handle.Handle,new IntPtr(-1),initial.Left+field.X,initial.Top+field.Y,
                    field.W,field.H,0x10),"Could not cover the test field.");
                Require(!await Task.Run(()=>Desktop.GuideVisible(initial,field.Id,CancellationToken.None)),
                    "Independent hit test still saw the covered field.");
                await UpdateFieldHint(initial,field,original,text,2,true);
            } finally { cover.Close(); }
        }

        // A visible target while the user is still supplying the value is
        // never a guide, an approval, or an anchor for a later pronoun.
        async Task FieldPrefixLab(Shot initial,int id)
        {
            bool retarget=id==1513,overlap=id==1514 || id==1517,stop=id==1515;
            string start=L("在备注",id==1514?"Fill Notes with":"Fill Notes");
            string title=L("在标题","Fill Title"),full=NotePrompt("Green");
            var expected=One(initial,"field",retarget?L("标题","Title"):L("备注","Notes"));
            var barrier=new HintBarrier();
            var delivered=new List<string>();
            var finals=new List<string>();
            var painted=new HashSet<Overlay>();
            Overlay verified=null;
            bool anchored=false;
            Action<int,string> partial=(n,text)=>delivered.Add(n+" "+text);
            Action<int,string> ready=(n,text)=>finals.Add(n+" "+text);
            EventHandler paint=delegate {
                if(overlay!=null && overlay.SpeechHint && overlay.Painted)painted.Add(overlay);
                if(fieldHint!=null || tracking!=null)anchored=true;
            };
            voice.PhrasePartial+=partial;
            voice.PhraseReady+=ready;
            CompositionTarget.Rendering+=paint;
            hintBarrier=barrier;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int version=voice.OnsetVersion,generation=voiceGeneration;
                await HintLabOnset(1);
                voice.HintLabResult(1,start);
                await GuideWait(()=>!barrier.Checks.IsEmpty || barrier.Errors!=0,"Missing field prefix check.");
                Require(barrier.Errors==0 && readingHint && barrier.Checks.SequenceEqual(new[]{"1 "+start}) &&
                    delivered.SequenceEqual(barrier.Checks) && overlay==null,"Invalid initial prefix check.");
                if(retarget) {
                    voice.HintLabResult(1,title);
                    await GuideWait(()=>delivered.Count==2,"No corrected field prefix.");
                    Require(delivered[1]=="1 "+title && barrier.Calls==1 && overlay==null && readingHint,
                        "A second check ran before the first one retired.");
                } else if(stop) {
                    SwitchClick(handsFree);
                    await GuideWait(()=>!live && !recording && voice.CaptureReleased,"Stop waited on a prefix check.");
                }
                barrier.Release.TrySetResult(true);
                await GuideWait(()=>barrier.Resumed==1 && !readingHint,"Field prefix check did not retire.");
                if(!stop) {
                    await GuideWait(()=>overlay!=null && overlay.SpeechHint && overlay.Painted && overlay.InPlace,
                        "No painted field prefix.");
                    verified=overlay;
                    await CheckHighlight(initial,expected);
                    firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    Require(overlay==verified && !verified.ShowActivated && !verified.IsHitTestVisible &&
                        !verified.Following && verified.HintSerial==0 && fieldHint==null && tracking==null &&
                        job==null && decision==null && !takeover.Armed && voice.CommandSession(1),
                        "Incomplete field command gained authority or changed its marker.");
                    await InspectLab("","","");
                    if(id==1516)await CoverFieldHint(initial,expected,verified,full);
                    if(id==1517) {
                        bool hidden=false;
                        DependencyPropertyChangedEventHandler visibility=(sender,e)=>{ if(!(bool)e.NewValue)hidden=true; };
                        verified.IsVisibleChanged+=visibility;
                        try {
                            int checks=1;
                            foreach(string value in new[]{"Green","Green Tea","Green Tea 42"}) {
                                full=NotePrompt(value);
                                await UpdateFieldHint(initial,expected,verified,full,++checks,false);
                            }
                            Require(!hidden && overlay==verified,"A field update flashed or replaced its outline.");
                        } finally { verified.IsVisibleChanged-=visibility; }
                    }
                    if(id==1512) {
                        voice.HintLabResult(1,full,true);
                        await GuideWait(()=>decision!=null && finals.Count==1,"Missing complete field request.");
                        firstReview=labTimer.ElapsedMilliseconds;
                        CheckValueCard(expected,"set","Green",false);
                        Require(finals[0]=="1 "+full && proposalAnchor==null && fieldHint==null && !verified.IsVisible,
                            "Final request inherited the provisional marker.");
                        await Review("set",expected.Name,"Green",true);
                    } else if(retarget || id==1516) {
                        voice.HintLabResult(1,"",true);
                        await GuideWait(()=>!PendingSpeech && overlay==null,"Rejection kept the field marker.");
                    } else {
                        await HintLabOnset(2);
                        Require(!verified.IsVisible && overlay==null && spokenTurn.Guide==null && spokenTurn.Early==null,
                            "The second phrase inherited a provisional field.");
                        // The first complete edit arrives after the next onset.
                        // It must neither run independently nor confirm a guide.
                        voice.HintLabLateFinal(1,full);
                        await GuideWait(()=>finals.Count==1 && !heardViews.ContainsKey(1),"Old final was not delivered.");
                        Require(finals[0]=="1 "+full && PendingSpeech && spokenTurn.Phrase==2 &&
                            job==null && decision==null && overlay==null,"Delayed field edit was revived.");
                        string reply=L("在这里填入周五","Type Friday here");
                        voice.HintLabResult(2,reply,true);
                        await GuideWait(()=>finals.Count==2 && !PendingSpeech &&
                            LabNotices().Contains(L("请先高亮一个明确的控件","Highlight one control first")),
                            "No explicit refusal for the unanchored pronoun.");
                        Require(finals[1]=="2 "+reply,"Wrong follow-up result.");
                    }
                }
                await Task.Delay(150);
                int expectedChecks=id==1517?4:retarget || id==1516?2:1;
                Require(!anchored && (stop?painted.Count==0:painted.Count==1 && painted.Contains(verified)) &&
                    barrier.Errors==0 && barrier.Checks.SequenceEqual(delivered) && delivered.Count==expectedChecks,
                    "Wrong prefix layers or checks / painted="+painted.Count+" anchored="+anchored+
                    " checks="+string.Join(" | ",barrier.Checks));
                int count=overlap?2:1;
                Require(voice.OnsetVersion==version+count && (stop?!recording && !live:
                    voiceGeneration==generation && recording && live && voice.CommandSession(count)) &&
                    !readingHint && !PendingSpeech && heardViews.Count==0 && overlay==null && tracking==null &&
                    fieldHint==null && job==null && decision==null && previous==null && approvals==0 &&
                    cancellations==(id==1512?1:0) && !takeover.Armed,"Stale prefix, unexpected approval or restart.");
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Controlled field prefix {0} lang={1} checks={2} layers={3} finals={4} events=[{5}]",
                    id,L("zh","en"),barrier.Calls,painted.Count,finals.Count,events);
            } finally {
                barrier.Release.TrySetResult(true);
                hintBarrier=null;
                voice.PhrasePartial-=partial;
                voice.PhraseReady-=ready;
                CompositionTarget.Rendering-=paint;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Field prefix fixture did not close.");
        }
    }
}
