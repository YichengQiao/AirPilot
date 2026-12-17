// #1211. Play both commands through one continuous synthetic source, without
// waiting for a transcript, a UIA read or a marker between the two phrases.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Use the same full 50 ms frames and energy threshold as SpeechSegments.
        // The synthesizer pads its output, so concatenating both arrays as-is
        // would leave more than a second between requests.
        static byte[] HandoffAudio(byte[] first,byte[] second)
        {
            const int frame=1600,gap=14*frame;
            Func<byte[],int,bool> voiced=(audio,offset)=>{
                long energy=0;
                for(int i=offset;i<offset+frame;i+=2) {
                    int sample=BitConverter.ToInt16(audio,i);
                    energy+=sample*sample;
                }
                return energy/800>=180*180;
            };
            int end=first.Length/frame*frame,start=0;
            while(end>0 && !voiced(first,end-frame))end-=frame;
            while(start+frame<=second.Length && !voiced(second,start))start+=frame;
            Require(end>0 && start+frame<=second.Length,"Silent handoff fixture.");
            var pcm=new byte[end+gap+second.Length-start];
            Buffer.BlockCopy(first,0,pcm,0,end);
            Buffer.BlockCopy(second,start,pcm,end+gap,second.Length-start);
            Console.WriteLine("PCM first end {0} ms, second start {1} ms, silence {2} ms",
                end/32,(end+gap)/32,gap/32);
            return pcm;
        }

        static byte[] HandoffSample(bool chinese)
        {
            return HandoffAudio(SpokenDesktop.Synthesize(chinese,chinese?"高亮备注":"Highlight Notes"),
                SpokenDesktop.Synthesize(chinese,chinese?"在这里填入周五":"Type blue here"));
        }

        // A separate acoustic check for a busy or unavailable desktop.
        // No WPF host, Edge, input hooks, selection, document or microphone.
        internal static void CheckHandoffAudio(bool chinese)
        {
            var audio=new SpokenDesktop { KeepAlive=true };
            var pcm=HandoffSample(chinese);
            using(var fifo=new BlockingCollection<Action>())
            using(var input=new VoiceInput(audio.Capture) {
                Language=chinese?"zh-CN":"en-US",Model=chinese?"sensevoice":"whisper-1",
                Endpoint=chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl,
                HintEndpoint=chinese?null:Preferences.MixedVoiceUrl,WhisperPartials=true,Post=fifo.Add }) {
                int starts=0,finals=0;
                long first=0;
                string label=SpokenField.Stamp(chinese?"备注":"Notes");
                string expected=chinese?"周五":"blue";
                input.PhraseStarted+=id=>{
                    Require(id==++starts && id<=2 && input.DetectedAt>first,"Missing or reordered onsets.");
                    first=input.DetectedAt;
                };
                input.PhrasePartial+=(id,text)=>{ if(id==1 && SpokenField.Names(text,label))
                    Console.WriteLine("Exact field preview at {0} ms",audio.elapsed.ElapsedMilliseconds); };
                input.PhraseMissed+=id=>{ throw new Exception("Unrecognized phrase "+id); };
                input.Error+=s=>{ throw new Exception(s); };
                input.PhraseReady+=(id,text)=>{
                    Require(id==++finals && id<=starts && id<=2,"Missing or reordered final.");
                    var value=SpokenCommand.Review(text);
                    Step reply;
                    if(id==1)Require(SpokenField.Names(value,label),"Wrong field name.");
                    else Require(GuideReply.TryParse(value,out reply) && reply!=null && reply.Op=="set" &&
                        string.Equals(reply.Text,expected,StringComparison.OrdinalIgnoreCase),"Wrong field edit.");
                    Console.WriteLine("Verified phrase {0} at {1} ms",id,audio.elapsed.ElapsedMilliseconds);
                };
                input.Start(true);
                audio.Say(pcm);
                while(finals<2 && audio.elapsed.ElapsedMilliseconds<30000) {
                    Action next;
                    if(fifo.TryTake(out next,100))next();
                }
                Require(starts==2 && finals==2 && input.OnsetVersion==2,"Expected two complete phrases.");
                Console.WriteLine("PASS {0} acoustic handoff only, no desktop action",input.Language);
            }
        }

        internal async Task SpokenHandoffLab(Shot initial)
        {
            Require(Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) &&
                prefs.Provider=="local" && prefs.Bilingual && !prefs.PreferWindowsSpeech &&
                prefs.SpeechKey=="" && prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(Ui.Chinese?"sensevoice":"whisper-1") && mode=="background" &&
                labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning && tracking==null && overlay==null,
                "Expected a fresh isolated background fixture with -Bilingual.");
            string name=L("备注","Notes"),expected=L("周五","blue");
            var notes=One(initial,"field",name);
            bool chinese=Ui.Chinese;
            var pcm=await Task.Run(()=>HandoffSample(chinese));
            int starts=0,finals=0;
            long epoch=0,firstFinalAt=0;
            long[] began={-1,-1},finished={-1,-1};
            var texts=new string[2];
            string failure=null;
            bool beforeFirstFinal=false,marked=false,early=false;
            Action<int> onset=id=>{
                if(id!=starts+1 || id>2) { failure="Unexpected onset "+id;return; }
                long detected=voice.DetectedAt;
                began[starts++]=(detected-epoch)*1000/Stopwatch.Frequency;
                if(id==2) {
                    // The audio worker may detect speech before the dispatcher
                    // shows a new guide. Use the binding at detection time.
                    beforeFirstFinal=firstFinalAt==0 || detected<firstFinalAt;
                    marked=spokenTurn!=null && spokenTurn.Guide!=null;
                    early=spokenTurn!=null && spokenTurn.Early!=null;
                    if(marked && !firstVerifiedMark.HasValue && NotesDrawn(initial))
                        firstVerifiedMark=labTimer.ElapsedMilliseconds;
                }
                Console.WriteLine("Onset {0} detected {1} ms, dispatched {2} ms, finals delivered {3}",
                    id,began[id-1],labTimer.ElapsedMilliseconds,finals);
            };
            Action<int,string> ready=(id,text)=>{
                if(id!=finals+1 || id>starts) { failure="Unexpected final "+id;return; }
                if(id==1)firstFinalAt=Stopwatch.GetTimestamp();
                texts[finals]=text;
                finished[finals++]=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Raw final {0} at {1} ms [{2}]",id,finished[id-1],text);
            };
            Action<int> missed=id=>failure="Rejected phrase "+id;
            Action<int,string> preview=(id,text)=>{
                if(id==1)Console.WriteLine("First phrase partial at {0} ms, exact field={1}",
                    labTimer.ElapsedMilliseconds,SpokenField.Names(text,SpokenField.Stamp(name)));
            };
            Action<string> error=text=>failure=text;
            voice.PhraseStarted+=onset;
            voice.PhrasePartial+=preview;
            voice.PhraseReady+=ready;
            voice.PhraseMissed+=missed;
            voice.Error+=error;
            try {
                await OpenLabSpeech();
                int generation=voiceGeneration,version=voice.OnsetVersion;
                epoch=Stopwatch.GetTimestamp();
                labTimer.Start();
                labSpeech.Say(pcm);
                long end=labSpeech.SpeechEnd;
                bool observedHint=false;
                while(finals<2 && failure==null && labTimer.ElapsedMilliseconds<30000) {
                    Require(decision==null && !takeover.Armed,"An approval preceded the second final.");
                    if(!observedHint && fieldHint!=null && overlay!=null && overlay.HintPaintedAt>0) {
                        observedHint=true;
                        Console.WriteLine("First field outline at {0} ms",
                            (overlay.HintPaintedAt-epoch)*1000/Stopwatch.Frequency);
                    }
                    if(!firstVerifiedMark.HasValue && CurrentGuide()!=null && NotesDrawn(initial))
                        firstVerifiedMark=labTimer.ElapsedMilliseconds;
                    await Task.Delay(15);
                }
                Require(failure==null && starts==2 && finals==2 && voice.OnsetVersion==version+2 &&
                    began[0]<began[1] && finished[0]>=began[0] && finished[1]>=began[1],
                    "Expected exactly two paired local phrases / "+failure);
                var highlight=Local.Parse(initial,SpokenCommand.Review(texts[0]),null);
                Step reply;
                Require(highlight!=null && highlight.Op=="highlight" && Rules.Bound(initial,highlight)==notes &&
                    GuideReply.TryParse(texts[1],out reply) && reply!=null && reply.Op=="set" &&
                    string.Equals(reply.Text,expected,StringComparison.OrdinalIgnoreCase),
                    "The raw transcripts did not identify the Notes highlight and the expected reply.");
                await GuideWait(()=>decision!=null || failure!=null,"Missing independent Notes review.",12000);
                firstReview=labTimer.ElapsedMilliseconds-end;
                feed.UpdateLayout();
                Require(failure==null && proposal!=null && proposalAnchor!=null && SameFixture(reviewing) &&
                    Rules.SameControl(notes,Rules.Bound(reviewing,proposal)) && GroupButton()==null &&
                    string.Equals(proposal.Text,expected,StringComparison.OrdinalIgnoreCase) &&
                    approvals==0 && !takeover.Armed,"Expected a single approval bound to the original Notes field.");
                string value=proposal.Text;
                // This checks that the form is still untouched before pressing
                // Run once, then verifies the receipt and the sole Notes event.
                await ApproveLabText(name,value,"","","");
                elapsed=labTimer.ElapsedMilliseconds-end;
                Console.WriteLine("Second speech end {0} ms, end to approval {1} ms, end to result {2} ms",
                    end,firstReview,elapsed);
                await Task.Delay(5000);
                await InspectLab("",value," notes");
                Require(failure==null && starts==2 && finals==2 && voice.OnsetVersion==version+2 &&
                    approvals==1 && cancellations==0 && job==null && decision==null && !takeover.Armed &&
                    previous!=null && previous.RuntimeKey==notes.RuntimeKey && previous.Text==value &&
                    recording && live && voiceGeneration==generation && heardViews.Count==0 && sampling==null,
                    "Unexpected late action, speech or approval / "+failure);
            } finally {
                string order=starts<2?"incomplete":beforeFirstFinal?"onset-before-first-final":
                    marked?"ordinary-following":"first-final-before-onset-without-marker";
                Console.WriteLine("Handoff timing {0}, marked at second onset={1}, early candidate={2}, " +
                    "onsets={3}/{4} ms, finals={5}/{6} ms",order,marked,early,began[0],began[1],finished[0],finished[1]);
                voice.PhraseStarted-=onset;
                voice.PhrasePartial-=preview;
                voice.PhraseReady-=ready;
                voice.PhraseMissed-=missed;
                voice.Error-=error;
                Stop();
            }
        }
    }
}
