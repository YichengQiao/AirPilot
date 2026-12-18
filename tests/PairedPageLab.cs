// Faults affect only the initial arrival snapshot in the private Edge lab.
// The live page, later reads and approval paths keep their real provider data.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal static volatile Action<Shot> PairedPageProbe;
        static partial void OnPairedScene(Shot scene)
        {
            var probe=PairedPageProbe;
            if(probe!=null)probe(scene);
        }

        internal static bool RemovePairedEvidence(Shot scene,Node field,int id)
        {
            Frame frame;
            if(!FixtureDesktop.PrivateWorker || scene.Target.Name!="msedge" || !Frames.TryGetValue(scene,out frame) ||
                !PairedPageReady(scene) || !PairedControl(scene,field) || !frame.DocumentControls.Contains(field.Id))
                return false;
            switch(id) {
            case 1821:
            case 1825: frame.Incomplete=true;break;
            case 1822: frame.SelectedBrowserTab=0;break;
            case 1823:
                if(frame.Pages.RemoveAll(p=>p.StartsWith("address:",StringComparison.Ordinal))!=1)return false;
                break;
            case 1824:
                return frame.DocumentControls.Remove(field.Id) && PairedPageReady(scene) && !PairedControl(scene,field);
            default: return false;
            }
            return !PairedPageReady(scene);
        }
    }

    internal sealed partial class Cockpit
    {
        async Task PairedPageLab(Target browser,Target practice,VoiceRoute route,int gen,int id)
        {
            Require(id>=1821 && id<=1825 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && prefs.Provider=="local" && prefs.SpeechKey=="" && !prefs.Speak &&
                labSpeech!=null && labSpeech.KeepAlive && Desktop.PairedPageProbe==null && Desktop.CopyLabRead==null &&
                Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null && approvals==0 && cancellations==0,
                "Expected a new private paired-page fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            FixtureDesktop.CheckWindow(new IntPtr(practice.Handle),practice.Pid);
            CheckPairIdle(practice,route,gen);
            var prior=windowPair;
            Require(SameWindowChoice(prior.Here,practice) && SameWindowChoice(prior.There,browser) && prior.Field==null,
                "The pair did not start in the empty practice note.");
            string label=L("备注","Notes");
            string command=L("切回上一个窗口，然后在备注填入 Red",
                "Switch back to the previous window and fill Notes with Red");
            string page=L("无法核实页面","Could not verify the page"),field=L("没有找到唯一","No unique");
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            var stages=new ConcurrentQueue<string>();
            int calls=0,reads=0,foreign=0,sound=voice.OnsetVersion;
            bool injected=false,recover=id==1825;
            Desktop.CopyLabRead=t=>{
                if(!SameWindowChoice(t,browser))Interlocked.Increment(ref foreign);
                Interlocked.Increment(ref reads);
            };
            Desktop.PairedPageProbe=scene=>{
                if(Interlocked.Increment(ref calls)!=1 || !Dispatcher.CheckAccess() ||
                    !SameWindowChoice(target,browser) || !SameFixture(scene) || windowPair==prior ||
                    windowPair==null || windowPair.Field==null || windowPair.Field.Name!=label ||
                    decision!=null || job==null || !stages.IsEmpty)return;
                var notes=PairedCommand.FindField(scene,label);
                if(notes!=null && notes.Value=="")injected=Desktop.RemovePairedEvidence(scene,notes,id);
            };
            Desktop.FieldEditProbe=stages.Enqueue;
            Desktop.ToggleProbe=stage=>stages.Enqueue("toggle");
            try {
                TypeListeningCommand(command);
                await GuideWait(()=>decision!=null || (windowPair!=prior && SameWindowChoice(target,browser) && job==null),
                    "The paired page check did not settle.",10000);
                var arrived=windowPair;
                CheckPairIdle(browser,route,gen);
                string text=LabNotices();
                Require(injected && text.Contains(id==1824?field:page) && !text.Contains(id==1824?page:field) &&
                    SameWindowChoice(arrived.Here,browser) && SameWindowChoice(arrived.There,practice) &&
                    arrived.Generation==gen && arrived.Field==null && feed.Children.Contains(arrived.Card),
                    "The arrival did not reject exactly the missing page or field evidence.");
                // Observe a quiet interval before doing our own UIA verification.
                await Task.Delay(500);
                CheckPairIdle(browser,route,gen);
                Require(Volatile.Read(ref calls)==1 && Volatile.Read(ref reads)==1 && Volatile.Read(ref foreign)==0 &&
                    stages.IsEmpty && windowPair==arrived && arrived.Field==null && proposalPair==null &&
                    spokenReviewJob==null && spokenPreview==null && offeredValue==null && !LiveInputActive &&
                    !Elements(feed).OfType<Button>().Any(b=>L("确认执行","Run once").Equals(b.Content)) &&
                    history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) && lastTyped=="" &&
                    voice.OnsetVersion==sound && approvals==0 && cancellations==0,
                    "A rejected pair was retried or retained a reference, approval or replayable command.");
                Desktop.CopyLabRead=null;
                var fresh=await InspectLab("","","");
                Require(Desktop.PairedPageReady(fresh) && Desktop.PairedControl(fresh,One(fresh,"field",label)),
                    "The one-shot page fault leaked to a fresh read.");
                await InspectPractice(practice,"","");
                if(recover) {
                    TypeListeningCommand(NotePrompt("Blue"));
                    var accept=await ListeningReview("Blue");
                    Require(stages.IsEmpty && approvals==0 && decision!=null && !decision.Task.IsCompleted &&
                        windowPair==arrived && arrived.Field==null && proposalPair==null && SameFixture(reviewing) &&
                        Desktop.PairedPageReady(reviewing) && !LabNotices().Contains("Red"),
                        "A fresh local request inherited the rejected arrival.");
                    await AcceptNote(accept,"Blue");
                    await Task.Delay(350);
                    await InspectLab("","Blue"," notes");
                    await InspectPractice(practice,"","");
                }
                Require(Volatile.Read(ref calls)==1 && windowPair==arrived && arrived.Field==null &&
                    SameWindowChoice(target,browser) && SameWindowChoice(arrived.There,practice) &&
                    voice.OnsetVersion==sound && voiceGeneration==gen && commandRoute==route &&
                    recording && live && voice.CommandSession() && !voice.CaptureReleased && !PendingSpeech &&
                    job==null && decision==null && !takeover.Armed && !LiveInputActive && !recent.Contains(command) &&
                    approvals==(recover?1:0) && cancellations==0 &&
                    (recover?string.Join(" ",stages)==DirectEditStages:stages.IsEmpty),
                    "Unexpected paired-page retry, write or recording change.");
                Console.WriteLine("Paired page case={0} arrival_reads={1} rejected={2} recovery={3} stages=[{4}] events=[{5}]",
                    id,reads,id==1824?"field":"page",recover,string.Join(" ",stages),events);
            } finally {
                Desktop.PairedPageProbe=null;Desktop.CopyLabRead=null;
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
            }
        }
    }
}
