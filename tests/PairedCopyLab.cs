// The picker and the two listening sessions belong to WindowPairLab. No
// destination picker is allowed after that single, explicit choice.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task PairedCopyLab(Process app,Target browser,Target note,VoiceRoute route,int gen,int id)
        {
            FixtureDesktop.CheckSwitchDesktop();
            Require(id>=1901 && id<=1911 && demo && Preferences.Isolated && FixtureDesktop.PrivateWorker &&
                (id!=1909 || !OfflineActionLab || (offlineCase==3909 && !Ui.Chinese)) &&
                shortcuts==null && labSpeech.KeepAlive && Desktop.CopyLabRead==null && approvals==0 && cancellations==0,
                "Expected an isolated paired copy.");
            CheckPairIdle(note,route,gen);
            await TypePairReturn(browser,route,gen);
            var here=target;
            var pair=windowPair;
            Require(SameWindowChoice(pair.Here,browser) && SameWindowChoice(pair.There,note) && pair.Field==null,
                "The selected pair did not return to the source.");
            if(id==1905) {
                SwitchClick(Elements(feed).OfType<Button>().Single(b=>L("解除配对","Unpair windows").Equals(b.Content)));
                CheckPairIdle(browser,route,gen,false);
            }
            if(id==1903)CheckCopyExit(app,CopyPractice.Draft);

            // A same-caption note is deliberately present but never offered
            // to the picker. In 1903 it is the only surviving note.
            using(var other=FixtureDesktop.StartPractice(Ui.Chinese,true)) {
                try {
                    var spare=await WaitForPractice(other);
                    Require(spare.Title==note.Title && spare.Born!=note.Born && spare.Pid!=note.Pid,
                        "Expected a separate note with the same title.");
                    await ExercisePairedCopy(app,here,note,spare,route,gen,id);
                    CheckCopyExit(other,CopyPractice.Draft);
                } finally { FinishPractice(other); }
            }
        }

        async Task ExercisePairedCopy(Process app,Target here,Target note,Target spare,VoiceRoute route,int gen,int id)
        {
            bool spoken=id==1901 || id==1908,recovery=id==1909;
            bool redirect=spoken || id==1906 || recovery,success=redirect || id==1910;
            const string into="Copy Code into Notes in the paired window";
            string copy=L("把代号复制到配对窗口的备注",id==1908?into:"Copy Code to Notes in the paired window");
            string rejected=L("把代号配对窗口的备注","Copy code denotees in the paired window.");
            string raw=null,outcome=null;
            var run=new SpokenRun();
            var pair=windowPair;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            bool keep=prefs.KeepHistory;
            prefs.KeepHistory=true;
            int source=0,destination=0,foreign=0,sound=voice.OnsetVersion;
            Action<Target> read=t=>{
                if(SameWindowChoice(t,here))Interlocked.Increment(ref source);
                else if(SameWindowChoice(t,note))Interlocked.Increment(ref destination);
                else Interlocked.Increment(ref foreign);
            };
            Action<int> start=n=>{
                run.Onset=labTimer.ElapsedMilliseconds;
                if(++run.Starts!=n || n!=run.Finals+1 || n>2)run.Error="Unexpected paired copy onset.";
            };
            Action<int,string> ready=(n,text)=>{
                run.Final=labTimer.ElapsedMilliseconds;
                raw=text;
                Console.WriteLine("Paired copy phrase={0} final_ms={1} transcript=[{2}]",n,run.Final,text);
                if(++run.Finals!=n || n!=run.Starts || (recovery?
                    n!=1 || Words(text).Length==0 || (!OfflineActionLab && text!=rejected):
                    Words(text)!=Words(n==1?copy:CopyTitleReply())))
                    run.Error="Unexpected paired copy transcript.";
            };
            Action<int> missed=n=>run.Error="Missing paired copy phrase.";
            Action<string> error=e=>run.Error=e;
            voice.PhraseStarted+=start;voice.PhraseReady+=ready;voice.PhraseMissed+=missed;voice.Error+=error;
            try {
                Desktop.CopyLabRead=read;
                if(spoken || (recovery && OfflineActionLab)) {
                    if(OfflineActionLab)CheckOfflineCommandWorker(true);
                    var audio=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,copy));
                    long began=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(audio,true);
                    run.Zero=began+labSpeech.SpeechEnd;
                    await GuideWait(()=>run.Error!=null || run.Finals==1,"No paired copy transcript.",25000);
                    Require(run.Error==null && run.Starts==1 && run.Onset>=began && run.Onset<run.Zero &&
                        run.Final>=run.Zero && voice.OnsetVersion==sound+1 && voice.CommandSession(1),
                        "Unexpected paired copy audio / "+run.Error);
                    Console.WriteLine("Paired copy onset_ms={0} end_ms={1} final_vs_end_ms={2}",
                        run.Onset,run.Zero,run.Final-run.Zero);
                } else if(recovery) {
                    await HintLabOnset(1);
                    run.Zero=labTimer.ElapsedMilliseconds;
                    voice.HintLabResult(1,rejected,true);
                    await GuideWait(()=>run.Error!=null || run.Finals==1,"No controlled paired copy transcript.");
                    Require(run.Error==null && run.Starts==1 && voice.OnsetVersion==sound+1 &&
                        voice.CommandSession(1),"The rejected phrase did not belong to this capture.");
                } else {
                    run.Zero=labTimer.ElapsedMilliseconds;
                    TypeListeningCommand(copy);
                }
                if(recovery) {
                    // An alternate decoder may have heard the complete request.
                    // Never count an accurate initial transcript as a recovery.
                    if(OfflineActionLab && (Words(raw)==Words(copy) || Words(raw)==Words(into))) {
                        outcome="direct_correct_not_reproduced";
                        Require(TranscriptLabButton()==null,"An accurate transcript also offered a recovery draft.");
                    } else {
                        var edit=await WaitTranscriptButton(false);
                        CheckPairIdle(here,route,gen);
                        int reads=Volatile.Read(ref source);
                        Require(windowPair==pair && approvals==0 && copyOffer==null && CopyWindowRows().Length==0 &&
                            Volatile.Read(ref destination)==0 && Volatile.Read(ref foreign)==0 &&
                            !Elements(feed).OfType<Button>().Any(b=>L("确认执行","Run once").Equals(b.Content)),
                            "An unrecognized copy reached a destination, picker or approval.");
                        SwitchClick(edit);
                        await GuideWait(()=>input.Text==raw && TranscriptLabButton()==null,"The exact paired transcript was not restored.");
                        SwitchClick(edit);
                        await Task.Delay(350);
                        CheckPairIdle(here,route,gen,true,raw);
                        CheckListeningButton(send);
                        Require(!edit.IsEnabled && !voice.CommandSession(1) && windowPair==pair && approvals==0 &&
                            copyOffer==null && recoverField==null && CopyWindowRows().Length==0 &&
                            Volatile.Read(ref source)==reads && Volatile.Read(ref destination)==0 &&
                            Volatile.Read(ref foreign)==0 && recent.SequenceEqual(history) && prefs.History.SequenceEqual(saved),
                            "Restoring a transcript dispatched the request or read the destination.");
                        outcome="recovered_after_edit";
                        source=0;
                        run.Zero=labTimer.ElapsedMilliseconds;
                        TypeListeningCommand(copy);
                    }
                }
                if(id==1903 || id==1905) {
                    string warning=id==1903?L("窗口已变化，配对已解除","A window changed. Pairing ended"):
                        L("请先配对两个窗口","Pair two windows first");
                    await GuideWait(()=>decision!=null || CopyWindowRows().Length!=0 ||
                        (job==null && (LabNotices().Contains(warning) || status.Text.Contains(warning))),
                        "Missing refusal for an unavailable pair.",8500);
                    CheckPairIdle(here,route,gen,false);
                    Require(Volatile.Read(ref destination)==0 && Volatile.Read(ref foreign)==0,
                        "An unavailable pair opened a different note.");
                } else {
                    await GuideWait(()=>decision!=null || CopyWindowRows().Length!=0,
                        "Missing review for the paired note.",10000);
                    await CheckCopyReview(here,spare,note,run.Zero);
                    var offer=copyOffer;
                    var old=decision;
                    var button=SteeringApproval();
                    Require(pair==windowPair && offer!=null && SameWindowChoice(offer.From,here) &&
                        SameWindowChoice(offer.To,note) && Volatile.Read(ref source)>0 && Volatile.Read(ref destination)>0 &&
                        Volatile.Read(ref foreign)==0 && !picker && windowSwitch==null,"Wrong paired copy bindings.");
                    Desktop.CopyLabRead=null;
                    var original=await InspectLab("","","");
                    await InspectPractice(note,"","");
                    if(id==1907) {
                        await ChangeCopyCode(original);
                        Require(decision==old && !old.Task.IsCompleted && copyOffer==offer && offer.Current &&
                            button.IsEnabled && !job.IsCancellationRequested,"The review ended before the source changed.");
                    }
                    source=destination=0;
                    Desktop.CopyLabRead=read;
                    if(redirect) {
                        long end;
                        if(spoken)end=await SpeakCopyRevision(run,button);
                        else {
                            var token=job.Token;
                            end=labTimer.ElapsedMilliseconds;
                            TypeListeningCommand(CopyTitleReply());
                            Require(old.Task.IsCompleted && !old.Task.Result && token.IsCancellationRequested,
                                "Typing the new field did not immediately revoke the Notes approval.");
                            SwitchClick(button);
                        }
                        cancellations++;
                        await GuideWait(()=>decision!=null && decision!=old || CopyWindowRows().Length!=0,
                            "Missing independent Title review.",10000);
                        await CheckCopyReview(here,spare,note,end,true);
                        Require((!spoken || run.Final>=end) && old.Task.IsCompleted && !old.Task.Result && decision!=old &&
                            offer!=copyOffer && copyOffer!=null && copyOffer.Expires==offer.Expires &&
                            SameWindowChoice(copyOffer.From,here) && SameWindowChoice(copyOffer.To,note) &&
                            windowPair==pair && Volatile.Read(ref source)>0 && Volatile.Read(ref destination)>0,
                            "Changing the field changed the pair, renewed permission or skipped a fresh read.");
                        if(OfflineActionLab)CheckOfflineCommandWorker(true);
                        SwitchClick(button);
                        Desktop.CopyLabRead=null;
                        await InspectLab("","","");
                        await InspectPractice(note,"","");
                        source=destination=0;
                        Desktop.CopyLabRead=read;
                    }
                    var consent=decision;
                    var approve=SteeringApproval();
                    Require(!consent.Task.IsCompleted && approve.IsEnabled && approvals==0 && !takeover.Armed &&
                        (!redirect || approve!=button),"A stale review approved the operation.");
                    if(id==1911) {
                        input.Text="New draft";input.Clear();
                        SwitchClick(approve);cancellations++;
                    } else if(id==1902) {
                        SwitchClick(Elements(feed).OfType<Button>().Single(b=>L("取消","Cancel").Equals(b.Content)));
                        cancellations++;
                    } else {
                        if(id==1904)FixtureDesktop.ChangePracticeCaption(app,note);
                        SwitchClick(approve);approvals++;
                    }
                    await WaitLab(consent);
                    SwitchClick(button);SwitchClick(approve);
                    Require(consent.Task.IsCompleted && consent.Task.Result==(id!=1902 && id!=1911) &&
                        (success?Volatile.Read(ref source)>0 && Volatile.Read(ref destination)>0:
                            Volatile.Read(ref destination)==0),"Unexpected decision or missing independent readback.");
                    if(id==1904)Require(LabNotices().Contains(L("窗口已变化，配对已解除","A window changed. Pairing ended")),
                        "A changed note was not explicitly rejected.");
                    if(id==1907)Require(Volatile.Read(ref source)>0 &&
                        LabNotices().Contains(L("来源已变化，未复制。","Source changed. Nothing copied.")),
                        "The changed source was not independently rechecked and rejected.");
                }
                await Task.Delay(500);
                bool keepPair=success || id==1902 || id==1907 || id==1911;
                CheckPairIdle(here,route,gen,keepPair);
                Require(target==here && windowPair==(keepPair?pair:null) && copyOffer==null &&
                    CopyWindowRows().Length==0 && Volatile.Read(ref foreign)==0 && (success || Volatile.Read(ref destination)==0) &&
                    LabNotices().Contains(L("已写入并读回核对。","Copied and verified."))==success &&
                    run.Error==null && run.Starts==(spoken?2:recovery?1:0) && run.Finals==run.Starts && voice.OnsetVersion==sound+run.Starts &&
                    recent.SequenceEqual(history) && prefs.History.SequenceEqual(saved) && lastTyped=="",
                    "Unexpected paired copy result, persistent history, picker, read or recording / "+LabNotices());
                Desktop.CopyLabRead=null;
                await InspectLab("","",id==1907?" timer":"");
                if(id!=1903 && id!=1904)await InspectPractice(note,redirect?"K7":"",id==1910?"K7":"");
                if(success) {
                    await TypePairReturn(note,route,gen);
                    await InspectPractice(note,redirect?"K7":"",id==1910?"K7":"");
                    await TypePairReturn(here,route,gen);
                }
                Console.WriteLine("Paired copy case={0} lang={1} speech={2} title_copies={3} notes_copies={5} saves=0 foreign_reads={4}",
                    id,L("zh","en"),run.Finals,redirect?1:0,foreign,id==1910?1:0);
                if(recovery)Console.WriteLine("Paired copy transcript case={0} source={1} outcome={2} revision=typed",
                    OfflineActionLab?offlineCase:id,OfflineActionLab?"offline":"controlled",outcome);
            } finally {
                Desktop.CopyLabRead=null; prefs.KeepHistory=keep;
                voice.PhraseStarted-=start;voice.PhraseReady-=ready;voice.PhraseMissed-=missed;voice.Error-=error;
            }
        }
    }
}
