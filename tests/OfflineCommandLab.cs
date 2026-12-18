// The private fixture supplies only PCM. All transcripts come from the
// offline worker selected in the panel, including any short-pause rechecks.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Fixed task 11 using the actual press/release handlers and the
        // separate transcript review. No physical button or microphone.
        async Task OfflineHoldLab(Shot first)
        {
            Require(offlineCase==2111 && OfflineActionLab && FixtureDesktop.PrivateWorker && Preferences.Isolated &&
                demo && shortcuts==null && SameFixture(first) && !initialPin && mode=="guide" &&
                job==null && decision==null && !takeover.Armed && input.Text=="" && !heldMic &&
                !labTimer.IsRunning && !LiveInputActive && Desktop.FieldEditProbe==null,
                "Expected an isolated one-shot fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            CheckOfflineCommandWorker(false);
            var original=offlineVoice;
            string prompt=L("高亮备注","Highlight Notes");
            byte[] pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,prompt));
            var edits=new ConcurrentQueue<string>();
            int finals=0,stopped=0,partials=0;
            long delivered=-1;
            string raw=null,error=null;
            Action<string> final=t=>{ finals++;raw=t;delivered=labTimer.ElapsedMilliseconds; };
            Action ended=()=>stopped++;
            Action<string> hint=t=>partials++;
            Action<string> failed=t=>error=t;
            voice.Final+=final;voice.Stopped+=ended;voice.Partial+=hint;voice.Error+=failed;
            Desktop.FieldEditProbe=edits.Enqueue;
            try {
                int generation=voiceGeneration,sequence=dispatchSequence;
                labSpeech.ArmHold();
                labTimer.Start();
                HoldBegin();
                await GuideWait(()=>error!=null || !voice.CaptureReleased,"Single capture did not start.");
                Require(error==null && recording && heldMic && !live && commandRoute==null &&
                    voiceGeneration==generation+1 && !voice.CommandSession() && voice.PortableTranscribe!=null &&
                    voice.PortableTranscribe.Target==original && voice.Language==(Ui.Chinese?"zh-CN":"en-US") &&
                    voice.Model=="sensevoice" && string.IsNullOrEmpty(voice.Endpoint) && string.IsNullOrEmpty(voice.Key) &&
                    string.IsNullOrEmpty(voice.HintEndpoint) && !voice.WhisperPartials && !voice.LocalDictationPreviews,
                    "Single recording used a different source or a continuous route.");
                long start=labTimer.ElapsedMilliseconds;
                // Keep the full second of trailing silence. A continuous
                // recognizer would have closed this utterance before release.
                labSpeech.Say(pcm);
                long end=start+labSpeech.SpeechEnd;
                int frames=(pcm.Length+1599)/1600;
                await GuideWait(()=>error!=null || labSpeech.HoldFrames>=frames,"Incomplete held clip.",12000);
                Require(error==null && labSpeech.HoldFrames==frames && heldMic && recording && !live && finals==0 &&
                    stopped==0 && partials==0 && input.Text=="" && job==null && decision==null && overlay==null &&
                    edits.IsEmpty && approvals==0 && !takeover.Armed && !voice.CaptureReleased &&
                    dispatchSequence==sequence,"A held clip released or ran before release.");
                long released=labTimer.ElapsedMilliseconds;
                HoldEnd();
                await GuideWait(()=>error!=null || (!recording && voice.CaptureReleased && stopped==1),
                    "Single capture did not stop.",15000);
                Console.WriteLine("Offline hold lang={0} speech_end_ms={1} released_vs_end_ms={2} final_vs_end_ms={3} raw=[{4}]",
                    L("zh","en"),end,released-end,delivered-end,raw);
                Require(error==null && released>=end && delivered>=released && finals==1 && partials==0 &&
                    Words(raw)==Words(prompt) && input.Text==raw && !heldMic && !live && job==null &&
                    decision==null && overlay==null && approvals==0 && edits.IsEmpty && previous==null,
                    "Expected one correct unsent transcript.");
                await InspectLab("","","");
                Require(input.Text==raw && dispatchSequence==sequence && job==null && decision==null &&
                    overlay==null && edits.IsEmpty && approvals==0,"The transcript ran during review.");
                CheckListeningButton(send);
                long reviewed=labTimer.ElapsedMilliseconds;
                SwitchClick(send);
                await WaitLab();
                await CheckHighlight(first,One(first,"field",L("备注","Notes")));
                long drawn=labTimer.ElapsedMilliseconds;
                Require(NotesDrawn(first) && dispatchSequence==sequence+1 && voiceGeneration==generation+1 && !recording && !heldMic &&
                    offlineVoice==original && original.Available && job==null && decision==null && !takeover.Armed,
                    "One-shot guide did not paint the expected Notes field.");
                firstVerifiedMark=elapsed=drawn-end;
                await Task.Delay(5000);
                await InspectLab("","","");
                Require(error==null && stopped==1 && finals==1 && partials==0 && edits.IsEmpty && approvals==0 &&
                    !live && !recording && voice.CaptureReleased && job==null && decision==null && dispatchSequence==sequence+1,
                    "Late speech result or unexpected edit after one-shot review.");
                Require(CurrentGuide()!=null && NotesDrawn(first),"The verified guide disappeared while the target stayed open.");
                Stop();
                Require(CurrentGuide()==null && overlay==null && job==null && !recording && edits.IsEmpty,
                    "The guide remained attached after stopping.");
                Console.WriteLine("Offline hold guide lang={0} submit_vs_end_ms={1} checked_vs_end_ms={2} "+
                    "verified_after_submit_ms={3} finals=1 writes=0 observed_ms=5000",L("zh","en"),reviewed-end,drawn-end,drawn-reviewed);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.Final-=final;voice.Stopped-=ended;voice.Partial-=hint;voice.Error-=failed;
                if(heldMic || recording || job!=null || tracking!=null)Stop();
            }
        }

        async Task OfflineCommandLab(Shot initial,int id)
        {
            bool cn=Ui.Chinese,redirect=id==1833 || id==1836 || id==1838,joined=id>=1834;
            int gap=id>=1837?100:id>=1835?350:650;
            bool merged=gap<650;
            int expected=id==1831 || merged?1:2;
            var browser=target;
            Require(id>=1831 && id<=1838 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && voice.CaptureReleased &&
                !recording && !live && job==null && decision==null && approvals==0 && !takeover.Armed &&
                !LiveInputActive && Desktop.FieldEditProbe==null,"Expected an idle private offline fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            await EnableLabOffline();
            var worker=offlineVoice;
            Require(worker!=null && offlineChinese==cn && target.Handle==browser.Handle && target.Pid==browser.Pid &&
                voice.CaptureReleased && !live && !recording && job==null && decision==null,"Offline setup changed the session.");
            browser=target;
            await InspectLab("","","");
            SelectMode("preview");
            var notes=One(initial,"field",L("备注","Notes"));
            var field=redirect?One(initial,"field",L("标题","Title")):notes;
            string value=redirect || id==1831?"Green":"Gold";
            var prompts=new[]{NotePrompt("Green"),redirect?L("改填标题","Use Title instead"):L("改成 Gold","Change to Gold")};
            var clips=await Task.Run(()=>prompts.Take(id==1831?1:2).Select(s=>SpokenDesktop.Synthesize(cn,s)).ToArray());
            int split=0;
            if(joined) {
                split=QuickEdge(clips[0],false);
                int cut=QuickEdge(clips[1],true);
                var audio=new byte[split+gap*32+clips[1].Length-cut];
                Buffer.BlockCopy(clips[0],0,audio,0,split);
                Buffer.BlockCopy(clips[1],cut,audio,split+gap*32,clips[1].Length-cut);
                clips[0]=audio;
            }

            var stages=new ConcurrentQueue<string>();
            var ends=new long[expected];
            var onsets=new long[expected];
            var boundaries=new long[expected];
            int starts=0,closures=0,finals=0;
            string error=null;
            string raw=null;
            VoiceInput.Parts evidence=null;
            Action<int> began=n=>{
                if(++starts!=n || n>expected || decision!=null || approvals!=0 || !stages.IsEmpty)
                    error="Unexpected offline onset or action.";
                else onsets[n-1]=labTimer.ElapsedMilliseconds;
            };
            Action<int> closed=n=>{
                if(++closures!=n || n>expected || starts!=n)error="Unexpected offline segment boundary.";
                else boundaries[n-1]=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> final=(n,text)=>{
                if(++finals!=n || n>expected) { error="Unexpected offline final.";return; }
                long at=labTimer.ElapsedMilliseconds,end=ends[n-1];
                Console.WriteLine("Offline phrase case={0} lang={1} phrase={2} onset_ms={3} end_ms={4} closed_vs_end_ms={5} "+
                    "final_vs_end_ms={6} transcript=[{7}]",id,L("zh","en"),n,onsets[n-1],end,boundaries[n-1]-end,at-end,
                    new string((text??"").Where(c=>!char.IsControl(c)).Take(120).ToArray()));
                var parts=voice.PausedWords;
                string wanted=merged?prompts[0]+" "+prompts[1]:prompts[n-1];
                bool recognized=parts==null?Words(text)==Words(wanted):merged &&
                    Words(parts.First)==Words(prompts[0]) && Words(parts.Next)==Words(prompts[1]);
                if(merged) {
                    raw=text;evidence=parts;
                    Console.WriteLine("Offline pause case={0} gap_ms={1} rechecked={2} recognized={3}",id,gap,parts!=null,recognized);
                }
                if(closures<n || boundaries[n-1]<end || at<boundaries[n-1] || !recognized)
                    error="Unexpected offline transcript or timing.";
            };
            Action<int> missed=n=>error="Missed offline phrase "+n;
            Action<string> failed=s=>error="Offline recognition failed.";
            voice.PhraseStarted+=began;voice.CommandSegmentClosed+=closed;voice.PhraseReady+=final;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                labTimer.Start();
                int prior=voiceGeneration;
                CheckListeningButton(handsFree);
                SwitchClick(handsFree);
                await GuideWait(()=>error!=null || (voice.CommandSession() && !voice.CaptureReleased),"No offline command session.");
                var route=commandRoute;
                var decoder=voice.PortableTranscribe;
                int gen=voiceGeneration,sound=voice.OnsetVersion;
                Require(error==null && gen==prior+1 && recording && live && !heldMic && route!=null && !LiveInputActive &&
                    decoder!=null && decoder.Target==worker && voice.Language==(cn?"zh-CN":"en-US") && voice.Model=="sensevoice" &&
                    string.IsNullOrEmpty(voice.Endpoint) && string.IsNullOrEmpty(voice.HintEndpoint) && string.IsNullOrEmpty(voice.Key) &&
                    voice.WhisperPartials && voice.LocalDictationPreviews,"Wrong offline command route.");
                ListeningButtons();
                Button entry=null;
                for(int i=0;i<(joined?1:expected);i++) {
                    int count=joined?expected:i+1;
                    long start=labTimer.ElapsedMilliseconds;
                    labSpeech.Say(clips[i],true);
                    if(joined && !merged)ends[0]=start+split/32;
                    ends[count-1]=start+labSpeech.SpeechEnd;
                    await GuideWait(()=>error!=null || finals==count,"Missing offline transcript.",25000);
                    // Keep a recognition miss red even if the panel safely
                    // returned the raw words for editing. Never approve it.
                    if(merged && finals==1 && transcriptEdit!=null) {
                        var edit=await WaitTranscriptButton(false);
                        Require(stages.IsEmpty && approvals==0 && decision==null && job==null && previous==null &&
                            recoverField==null && spokenPreview==null && resolvingFill==null && offeredValue==null,
                            "Unverified transcript retained an action.");
                        SwitchClick(edit);
                        await GuideWait(()=>input.Text==raw && TranscriptLabButton()==null,
                            "Failed to restore the raw offline transcript.");
                        await InspectLab("","","");
                        Require(!voice.CommandSession(count) && stages.IsEmpty && decision==null && approvals==0 &&
                            !takeover.Armed,"Editing the failed transcript dispatched an action.");
                        Console.WriteLine("Offline recovery case={0} edit=verbatim writes=0 approvals=0",id);
                        if(error==null)error="Independent pause check did not confirm the correction.";
                    }
                    Require(error==null && starts==count && closures==count && finals==count && voice.CommandSession(count) &&
                        voice.OnsetVersion==sound+count && previous==null && stages.IsEmpty && approvals==0 && decision==null,
                        "Unexpected offline command / "+error);
                    var old=entry;
                    string shown=count==expected?value:"Green";
                    entry=await RevisionPreviewCard(initial,count==expected?field:notes,"set",shown);
                    if(merged && (cn || redirect || evidence!=null)) {
                        var parts=evidence??SpokenCommand.InlineField(raw);
                        var notices=LabNotices();
                        Require(parts!=null && notices.Contains(raw) && notices.Contains(parts.First+" → "+parts.Next) &&
                            voice.PausedWords==null,"Missing original or independent evidence on the offline preview.");
                    }
                    Console.WriteLine("Offline preview case={0} phrase={1} joined={2} preview_vs_end_ms={3}",
                        id,count,joined,labTimer.ElapsedMilliseconds-ends[count-1]);
                    if(old!=null)SwitchClick(old);
                    Require(entry!=old && mode=="preview" && ValueControl<Button>("ReviewSpokenPreview")==entry &&
                        spokenPreview!=null && spokenPreview.Phrase==count && spokenPreview.Edit!=null &&
                        spokenPreview.Edit.Field.Text==shown && decision==null && !takeover.Armed && approvals==0 &&
                        stages.IsEmpty,"Unexpected offline preview or stale approval.");
                    await InspectLab("","","");
                }
                long click=labTimer.ElapsedMilliseconds;
                SwitchClick(entry);SwitchClick(entry);
                await GuideWait(()=>decision!=null,"Missing fresh offline review.");
                firstReview=labTimer.ElapsedMilliseconds-click;
                var accept=await FreshPreviewApproval(field,"set",value,click,entry);
                await InspectLab("","","");
                long pressed=labTimer.ElapsedMilliseconds;
                await Review("set",field.Name,value);
                firstVerifiedMark=labTimer.ElapsedMilliseconds;
                elapsed=firstVerifiedMark.Value-pressed;
                SwitchClick(entry);SwitchClick(accept);
                await Task.Delay(350);
                await InspectLab(redirect?value:"",redirect?"":value,redirect?" subject":" notes");
                Require(error==null && starts==expected && closures==expected && finals==expected && previous!=null &&
                    previous.RuntimeKey==field.RuntimeKey && previous.Text==value && voiceGeneration==gen && voice.CommandSession(expected) &&
                    voice.OnsetVersion==sound+expected && commandRoute==route && voice.PortableTranscribe==decoder && offlineVoice==worker &&
                    job==null && decision==null && target==browser && live && recording && !PendingSpeech && !takeover.Armed &&
                    heardViews.Count==0 && approvals==1 && cancellations==0 && string.Join(" ",stages)==DirectEditStages,
                    "Wrong offline handoff or unexpected writes / "+error);
                Console.WriteLine("Offline result case={0} starts={1} closed={2} finals={3} review_after_click_ms={4} "+
                    "approve_to_verified_ms={5} stages=[{6}] events=[{7}]",id,starts,closures,finals,firstReview,elapsed,
                    string.Join(" ",stages),events);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseStarted-=began;voice.CommandSegmentClosed-=closed;voice.PhraseReady-=final;
                voice.PhraseMissed-=missed;voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Offline capture did not close.");
        }
    }
}
