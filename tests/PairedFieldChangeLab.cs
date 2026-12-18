// Isolated Practice and Edge windows, real picker, callbacks and native edits.
// Only the utterances are controlled. These cases do not measure recognition.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task UnpairAfterFieldChange(ListeningPair pair)
        {
            Require(pair!=null && windowPair==pair && feed.Children.Contains(pair.Card),
                "The active pair has no visible card.");
            var button=Elements(feed).OfType<Button>().Single(b=>L("解除配对","Unpair windows").Equals(b.Content));
            button.BringIntoView();
            await Task.Delay(150);
            CheckListeningButton(button);
            SwitchClick(button);
            Require(windowPair==null && !feed.Children.Contains(pair.Card),"Unpair did not revoke the pair.");
        }

        async Task PairedFieldChangeLab(Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            CheckPairIdle(practice,route,gen);
            Require(id>=1586 && id<=1589 && Desktop.FieldEditProbe==null && approvals==0 && cancellations==0 &&
                SameWindowChoice(windowPair.Here,practice) && SameWindowChoice(windowPair.There,browser),
                "Missing the initial paired Practice window.");
            bool preview=id==1586,write=id<=1587,revoke=id==1588;
            string fill=L("切回上一个窗口，然后在备注填入 Red","Switch back to the previous window and fill Notes with Red");
            string change=L("改填标题","Use Title instead");
            string nearMiss=L("改填标提","Use Tittle instead");
            string[] phrases=id==1589?new[]{fill,nearMiss,change}:new[]{fill,change};
            prefs.KeepHistory=true;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            int sound=voice.OnsetVersion,finals=0;
            Action<int,string> heard=(n,text)=>{
                if(++finals!=n || n<1 || n>phrases.Length || text!=phrases[n-1])finals=-1;
            };
            var stages=new ConcurrentQueue<string>();
            voice.PhraseReady+=heard;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                if(preview)SelectMode("preview");
                await HintLabOnset(1);
                voice.HintLabResult(1,fill,true);
                await GuideWait(()=>SameWindowChoice(target,browser) && !PendingSpeech &&
                    (preview?job==null && ValueControl<Button>("ReviewSpokenPreview")!=null:decision!=null),
                    "The first phrase did not reach Edge Notes.",8500);
                var scene=await InspectLab("","","");
                var notes=One(scene,"field",L("备注","Notes"));
                var title=One(scene,"field",L("标题","Title"));
                var arrived=windowPair;
                var stale=preview?await RevisionPreviewCard(scene,notes,"set","Red"):
                    await PairedNoteReview(browser,"Red",null);
                var original=decision;
                var lease=job==null?CancellationToken.None:job.Token;
                Require(arrived!=null && arrived.Field!=null && SameWindowChoice(arrived.Here,browser) &&
                    SameWindowChoice(arrived.There,practice) && finals==1 && !voice.CommandSession(1) &&
                    string.Equals(arrived.Field.Name,notes.Name,StringComparison.OrdinalIgnoreCase) &&
                    (preview?spokenPreview!=null && spokenPreview.Edit!=null && spokenPreview.Edit.Pair==arrived.Field:
                        proposalPair==arrived.Field) && stages.IsEmpty,"The first offer was not paired to Notes.");
                var prior=arrived.Field;
                await InspectPractice(practice,"","");
                await HintLabOnset(2);
                await WaitLab(original);
                if(preview)Require(!stale.IsEnabled && spokenPreview==null,"The previous preview survived onset.");
                else {
                    Require(original.Task.IsCompleted && !original.Task.Result && lease.IsCancellationRequested,
                        "The Notes review remained active after onset.");
                    cancellations++;
                }
                SwitchClick(stale);
                Require(PendingSpeech && spokenTurn.Draft!=null && spokenTurn.Draft.Id==notes.Id &&
                    spokenTurn.Draft.Text=="Red" && spokenTurn.DraftPair==prior && windowPair==arrived &&
                    decision==null && job==null && approvals==0 && stages.IsEmpty,"Missing interrupted Notes draft.");
                var deliver=QueuedCaption(2,phrases[1],true);
                if(revoke) {
                    await UnpairAfterFieldChange(arrived);
                    Require(finals==1 && stages.IsEmpty,"The correction arrived before unpairing.");
                }
                long delivery=labTimer.ElapsedMilliseconds;
                deliver();
                if(write) {
                    Button entry=null;
                    if(preview) {
                        entry=await RevisionPreviewCard(scene,title,"set","Red");
                        firstVerifiedMark=labTimer.ElapsedMilliseconds-delivery;
                        SwitchClick(stale);
                        Require(entry!=stale && ValueControl<Button>("ReviewSpokenPreview")==entry &&
                            spokenPreview!=null && spokenPreview.Edit!=null && spokenPreview.Edit.Pair==arrived.Field &&
                            arrived.Field!=prior && windowPair==arrived && mode=="preview" && decision==null &&
                            job==null && stages.IsEmpty,"The old preview displaced the revised Title preview.");
                        await InspectLab("","","");
                        SwitchClick(entry);
                    }
                    await GuideWait(()=>decision!=null,"Missing fresh Title review / "+LabNotices(),8500);
                    var fresh=decision;
                    var accept=SteeringApproval();
                    CheckValueCard(title,"set","Red",false);
                    Require(finals==2 && mode=="background" && fresh!=original && accept!=stale && !accept.IsEnabled &&
                        windowPair==arrived && arrived.Field!=null && arrived.Field!=prior && proposalPair==arrived.Field &&
                        string.Equals(arrived.Field.Name,title.Name,StringComparison.OrdinalIgnoreCase) &&
                        SameWindowChoice(reviewing.Target,browser) && Desktop.CompleteControlTree(reviewing) &&
                        PairedCommand.FindField(reviewing,title.Name)==Rules.Bound(reviewing,proposal) &&
                        proposalAnchor!=null && proposalAnchor.Resolve(reviewing)==Rules.Bound(reviewing,proposal) &&
                        feed.Children.Contains(arrived.Card) && !takeover.Armed,"Wrong revised scope or inherited approval.");
                    SwitchClick(accept);
                    Require(!fresh.Task.IsCompleted,"A double click authorized Title.");
                    await GuideWait(()=>accept.IsEnabled && overlay!=null && overlay.Painted,"Title did not become actionable.");
                    CheckListeningButton(accept);
                    await CheckHighlight(scene,title);
                    SwitchClick(stale);
                    if(entry!=null)SwitchClick(entry);
                    await InspectPractice(practice,"","");
                    Require(decision==fresh && !fresh.Task.IsCompleted && approvals==0 && stages.IsEmpty,
                        "A retired Notes button approved Title.");
                    await ApproveLabText(title.Name,"Red","","","");
                    SwitchClick(accept);
                    SwitchClick(stale);
                    Require(previous!=null && previous.RuntimeKey==title.RuntimeKey && previous.Text=="Red",
                        "The verified result did not belong to Title.");
                    await UnpairAfterFieldChange(arrived);
                } else {
                    for(int phrase=2;phrase<=phrases.Length;phrase++) {
                        if(phrase==3) {
                            // The near-miss must consume the old context. A
                            // later correct label is not a new edit request.
                            await HintLabOnset(phrase);
                            voice.HintLabResult(phrase,change,true);
                        }
                        await GuideWait(()=>!PendingSpeech && heardViews.Count==0 && (job==null || decision!=null),
                            "A rejected field change did not settle.");
                        SwitchClick(stale);
                        CheckPairIdle(browser,route,gen,!revoke);
                        Require((finals==phrase || (revoke && finals==1 && !voice.CommandSession(2))) &&
                            (revoke || (windowPair==arrived && (arrived.Field==null || arrived.Field==prior))) &&
                            !Elements(feed).OfType<Button>().Any(b=>L("确认执行","Run once").Equals(b.Content)) &&
                            ValueControl<Button>("ReviewSpokenPreview")==null && approvals==0 && stages.IsEmpty,
                            "A revoked or inexact reply recreated a write.");
                        await InspectLab("","","");
                    }
                    if(!revoke)await UnpairAfterFieldChange(arrived);
                }
                await Task.Delay(350);
                await InspectLab(write?"Red":"","",write?" subject":"");
                await InspectPractice(practice,"","");
                Require(windowPair==null && SameWindowChoice(target,browser) && voiceGeneration==gen && commandRoute==route &&
                    voice.CommandSession() && voice.OnsetVersion==sound+phrases.Length && !PendingSpeech && heardViews.Count==0 &&
                    job==null && decision==null && !takeover.Armed && approvals==(write?1:0) && history.SequenceEqual(recent) &&
                    saved.SequenceEqual(prefs.History) && (write?string.Join(" ",stages)==DirectEditStages:stages.IsEmpty),
                    "Unexpected paired revision, history or native dispatch / "+string.Join(" ",stages));
                Console.WriteLine("Paired field case={0} lang={1} input=controlled finals={2} approvals={3} "+
                    "canceled={4} events=[{5}] stages=[{6}]",id,L("zh","en"),finals,approvals,cancellations,events,
                    string.Join(" ",stages));
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseReady-=heard;
            }
        }
    }
}
