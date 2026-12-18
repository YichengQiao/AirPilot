// One continuous capture, no UI waits between the two synthesized phrases.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static int QuickEdge(byte[] audio,bool first)
        {
            const int frame=1600;
            var sample=new byte[frame];
            int end=0;
            for(int i=0;i+frame<=audio.Length;i+=frame) {
                Buffer.BlockCopy(audio,i,sample,0,frame);
                if(SpeechAudio.MeanSquare(sample)<180*180)continue;
                if(first)return i;
                end=i+frame;
            }
            if(end==0)throw new Exception("Silent quick correction.");
            return end;
        }

        async Task QuickAudioLab(Shot initial,int id)
        {
            bool cn=Ui.Chinese,redirect=id%2==1;
            int gap=id>=1815?850:id>=1813?100:id>=1811?350:650;
            int expected=gap<650?1:2;
            var browser=target;
            Require(FixtureDesktop.PrivateWorker && (id==1801 || id==1802 || (id>=1811 && id<=1816)) && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                voice.CaptureReleased && !recording && !live && job==null && decision==null && !takeover.Armed &&
                !LiveInputActive && Desktop.FieldEditProbe==null && prefs.Bilingual && !prefs.PreferWindowsSpeech &&
                prefs.Locale==(cn?"zh-CN":"en-US") && prefs.SpeechModel==(cn?"sensevoice":"whisper-1") &&
                prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl),"Expected private bilingual session.");
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            SelectMode("preview");
            string first=NotePrompt("Green");
            string next=redirect?L("改填标题","Use Title instead"):L("改成 Gold","Change to Gold");
            string value=redirect?"Green":"Gold";
            var field=One(initial,"field",redirect?L("标题","Title"):L("备注","Notes"));
            var clips=await Task.Run(()=>new[]{SpokenDesktop.Synthesize(cn,first),SpokenDesktop.Synthesize(cn,next)});
            int split=QuickEdge(clips[0],false),cut=QuickEdge(clips[1],true);
            var audio=new byte[split+gap*32+clips[1].Length-cut];
            Buffer.BlockCopy(clips[0],0,audio,0,split);
            Buffer.BlockCopy(clips[1],cut,audio,split+gap*32,clips[1].Length-cut);
            int starts=0,closures=0,finals=0;
            long start=0,end=0,firstEnd=0,secondDetected=0,secondNotice=0,firstFinal=0,lastFinal=0;
            string error=null;
            string raw=null;
            VoiceInput.Parts evidence=null;
            var stages=new ConcurrentQueue<string>();
            Action<int> began=n=>{
                if(++starts!=n || n>2 || decision!=null || approvals!=0 || !stages.IsEmpty)error="Unexpected onset or action.";
                if(n==2) {
                    secondNotice=labTimer.ElapsedMilliseconds;
                    secondDetected=secondNotice-(Stopwatch.GetTimestamp()-voice.DetectedAt)*1000/Stopwatch.Frequency;
                }
            };
            Action<int> closed=n=>{if(++closures!=n || starts!=n)error="Unexpected audio boundary.";};
            Action<int,string> final=(n,text)=>{
                long at=labTimer.ElapsedMilliseconds;
                if(n==1)firstFinal=at;
                if(n==expected)lastFinal=at;
                Console.WriteLine("Quick phrase case={0} lang={1} phrase={2} final_vs_end_ms={3} transcript=[{4}]",
                    id,L("zh","en"),n,at-(n==expected?end:firstEnd),text);
                string wanted=expected==1?first+" "+next:n==1?first:next;
                var splitWords=voice.PausedWords;
                if(expected==1) { raw=text;evidence=splitWords; }
                if(splitWords!=null)Console.WriteLine("Quick recheck case={0} first=[{1}] next=[{2}]",id,splitWords.First,splitWords.Next);
                bool recognized=splitWords==null?Words(text)==Words(wanted):expected==1 &&
                    Words(splitWords.First)==Words(first) && Words(splitWords.Next)==Words(next);
                if(++finals!=n || n>expected || !recognized)error="Unexpected transcript.";
            };
            Action<int> missed=n=>error="Missed phrase "+n;
            Action<string> failed=s=>error=s;
            voice.PhraseStarted+=began;voice.CommandSegmentClosed+=closed;voice.PhraseReady+=final;
            voice.PhraseMissed+=missed;voice.Error+=failed;
            Desktop.FieldEditProbe=stages.Enqueue;
            try {
                labTimer.Start();
                await BeginHandsFree();
                var route=commandRoute;
                int gen=voiceGeneration,sound=voice.OnsetVersion;
                start=labTimer.ElapsedMilliseconds;
                firstEnd=start+split/32;
                labSpeech.Say(audio,true);
                end=start+labSpeech.SpeechEnd;
                await GuideWait(()=>error!=null || finals==expected,"Missing complete transcript.",25000);
                Console.WriteLine("Quick timing case={0} gap_ms={1} first_end_ms={2} second_end_ms={3} detected_vs_first_end_ms={4} "+
                    "first_final_vs_detected_ms={5} first_final_vs_onset_ui_ms={6} starts={7} closed={8} finals={9}",
                    id,gap,firstEnd-start,end-start,DictationOffset(secondDetected==0?-1:secondDetected,firstEnd),
                    secondDetected==0?"NA":(firstFinal-secondDetected).ToString(),
                    secondNotice==0?"NA":(firstFinal-secondNotice).ToString(),starts,closures,finals);
                Require(error==null && starts==expected && closures==expected && finals==expected && firstFinal>=firstEnd && lastFinal>=end &&
                    (expected==1 || (secondDetected>=firstEnd && secondDetected<end && secondNotice<end)) && voice.CommandSession(expected) &&
                    previous==null && stages.IsEmpty && approvals==0 && decision==null,
                    "Unexpected rapid request, timing or input / "+error);
                var entry=await RevisionPreviewCard(initial,field,"set",value);
                long painted=labTimer.ElapsedMilliseconds;
                if(expected==1 && (cn || redirect)) {
                    var parts=evidence??SpokenCommand.InlineField(raw);
                    var notices=LabNotices();
                    Require(parts!=null && notices.Contains(raw) && notices.Contains(parts.First+" → "+parts.Next) &&
                        voice.PausedWords==null,"Missing original or independent evidence on the preview.");
                }
                Require(spokenPreview!=null && spokenPreview.Phrase==expected && spokenPreview.Edit!=null &&
                    spokenPreview.Edit.Field.Text==value && !takeover.Armed && approvals==0 && stages.IsEmpty &&
                    !recent.Any(r=>Words(r)==Words(next)) && !prefs.History.Any(r=>Words(r)==Words(next)),
                    "Wrong approval, history or preview.");
                await InspectLab("","","");
                long click=labTimer.ElapsedMilliseconds;
                SwitchClick(entry);SwitchClick(entry);
                await GuideWait(()=>decision!=null,"Missing fresh review.");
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
                Require(previous!=null && previous.RuntimeKey==field.RuntimeKey && previous.Text==value &&
                    voiceGeneration==gen && voice.OnsetVersion==sound+expected && voice.CommandSession(expected) && commandRoute==route &&
                    job==null && decision==null && target==browser && live && recording && !PendingSpeech &&
                    !takeover.Armed && heardViews.Count==0 && approvals==1 && cancellations==0 &&
                    string.Join(" ",stages)==DirectEditStages,"Wrong rapid handoff or unexpected writes.");
                Console.WriteLine("Quick result case={0} preview_vs_end_ms={1} review_after_click_ms={2} "+
                    "approve_to_verified_ms={3} stages=[{4}] events=[{5}]",id,painted-end,firstReview,elapsed,
                    string.Join(" ",stages),events);
            } finally {
                Desktop.FieldEditProbe=null;
                voice.PhraseStarted-=began;voice.CommandSegmentClosed-=closed;voice.PhraseReady-=final;
                voice.PhraseMissed-=missed;voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Capture did not close.");
        }
    }
}
