// Real-time Windows synthesis -> the two built-in local recognition routes.
// Measure WPF composition frames separately from the recognizer callbacks.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class CaptionTrace
        {
            internal int Number,Peak,Changes,BarChanges,PreviousLevel=-1;
            internal double PreviousBars=-1;
            internal long Start,End,Onset=-1,First=-1,FirstPartial=-1,FirstText=-1,LastText=-1,LastSeen=-1;
            internal long Closed=-1,Transcribing=-1,Final=-1;
            internal string FirstWords,LastWords,Transcript,AtClose;
            internal readonly List<string> Partials=new List<string>(),Displayed=new List<string>();

            string Offset(long when,long origin) { return when<0?"NA":(when-origin).ToString(); }
            internal void Report(int id)
            {
                Console.WriteLine("Caption case={0} lang={1} phrase={2} audio_ms={3} onset_ms={4} first_frame_ms={5} "+
                    "first_text_ms={6} last_update_ms={7} closed_vs_end_ms={8} transcribing_vs_end_ms={9} "+
                    "final_vs_end_ms={10} partials={11} peak={12} level_changes={13} bar_changes={14} "+
                    "first=[{15}] last=[{16}] transcribing=[{17}] transcript=[{18}] "+
                    "first_partial_ms={19} last_visible_vs_end_ms={20} first_text_vs_end_ms={21} updates={22}",
                    id,L("zh","en"),Number,End-Start,Offset(Onset,Start),Offset(First,Start),Offset(FirstText,Start),
                    Offset(LastText,Start),Offset(Closed,End),Offset(Transcribing,End),Offset(Final,End),Partials.Count,
                    Peak,Changes,BarChanges,FirstWords,LastWords,AtClose,Transcript,Offset(FirstPartial,Start),
                    Offset(LastSeen,End),Offset(FirstText,End),Displayed.Count);
            }
        }

        bool CaptionInFrame(FrameworkElement part)
        {
            if(!part.IsVisible || part.Opacity<=0 || part.ActualWidth<=0 || part.ActualHeight<=0 ||
                !part.IsMeasureValid || !part.IsArrangeValid || !frame.IsAncestorOf(part))return false;
            var p=part.TranslatePoint(new Point(),frame);
            return p.X>=-1 && p.Y>=-1 && p.X+part.ActualWidth<=frame.ActualWidth+1 &&
                p.Y+part.ActualHeight<=frame.ActualHeight+1;
        }

        // Keep one live frame in memory. PNG encoding and disk I/O happen only
        // after recognition, never inside Rendering or a recognizer callback.
        async Task SpokenCaptionLab(Shot initial,int id)
        {
            bool cn=Ui.Chinese,pin=id==1550;
            Require(FixtureDesktop.PrivateWorker && id>=1548 && id<=1550 && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="preview" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                voice.CaptureReleased && !recording && !live && job==null && decision==null && !takeover.Armed &&
                !LiveInputActive && Desktop.FieldEditProbe==null && Desktop.ToggleProbe==null,"Expected idle private Preview form.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.Locale==(cn?"zh-CN":"en-US") &&
                prefs.SpeechEndpoint==(cn?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                prefs.SpeechModel==(cn?"sensevoice":"whisper-1"),"The caption fixture requires -Bilingual.");
            var prompts=id==1549?new[]{NotePrompt("Red"),L("改成 Gold","Change to Gold")}:
                new[]{pin?PinCommand(true):NotePrompt("Green")};
            var clips=await Task.Run(()=>prompts.Select(p=>SpokenDesktop.Synthesize(cn,p)).ToArray());
            var node=pin?One(initial,"checkbox",L("置顶","Pin")):One(initial,"field",L("备注","Notes"));
            var writes=new ConcurrentQueue<string>();
            string error=null;
            CaptionTrace t=null;
            BitmapSource picture=null;
            bool queued=false;
            Action<int> started=n=>{
                if(t==null || n!=t.Number || t.Onset>=0)error="Unexpected onset.";
                else t.Onset=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> partial=(n,text)=>{
                if(t==null || n!=t.Number || t.Onset<0 || t.Final>=0)error="Unexpected partial.";
                else {
                    if(t.FirstPartial<0)t.FirstPartial=labTimer.ElapsedMilliseconds;
                    t.Partials.Add(Words(text));
                }
            };
            Action<int> closed=n=>{
                if(t==null || n!=t.Number || t.Onset<0 || t.Closed>=0 || t.Final>=0)error="Unexpected acoustic boundary.";
                else t.Closed=labTimer.ElapsedMilliseconds;
            };
            Action<int,string> ready=(n,text)=>{
                if(t==null || n!=t.Number || t.Final>=0 || t.Closed<0)error="Unexpected final.";
                else { t.Final=labTimer.ElapsedMilliseconds;t.Transcript=text; }
            };
            Action<int> missed=n=>error="Unrecognized phrase "+n;
            Action<string> failed=s=>error=s;
            Action stopped=()=>error="Listening stopped unexpectedly.";
            EventHandler paint=delegate {
                if(!speechStrip.IsVisible)return;
                if(t==null || t.Onset<0 || t.Final>=0 || !voice.CommandSession(t.Number) || !PendingSpeech ||
                    decision!=null || takeover.Armed || !writes.IsEmpty) {
                    error="Caption outside its current unapproved speech turn.";return;
                }
                if(!CaptionInFrame(speechStrip) || !CaptionInFrame(speechPhase))return;
                long now=labTimer.ElapsedMilliseconds;
                string text=speechCaption.Text;
                if(speechPhase.Text==L("正在听","Listening")) {
                    if(t.First<0)t.First=now;
                    if(t.Transcribing>=0)error="Transcribing reverted to hearing.";
                } else if(speechPhase.Text==L("正在转写","Transcribing")) {
                    if(t.Closed<0)error="Transcribing preceded the acoustic boundary.";
                    if(t.Transcribing<0) { t.Transcribing=now;t.AtClose=text; }
                } else error="Unknown caption phase / "+speechPhase.Text;
                int level=voice.CommandLevel;
                if(level<0 || level>100)error="Invalid input level.";
                if(t.PreviousLevel>=0 && t.PreviousLevel!=level)t.Changes++;
                t.PreviousLevel=level;t.Peak=Math.Max(t.Peak,level);
                if(speechBars.All(CaptionInFrame)) {
                    double bars=speechBars.Sum(b=>b.ActualHeight);
                    if(t.PreviousBars>=0 && Math.Abs(bars-t.PreviousBars)>.25)t.BarChanges++;
                    t.PreviousBars=bars;
                }
                if(string.IsNullOrWhiteSpace(text) || !CaptionInFrame(speechCaption))return;
                t.LastSeen=now;
                if(t.FirstText<0) { t.FirstText=now;t.FirstWords=text; }
                if(text!=t.LastWords) {
                    // A nested WPF render can precede this lab's subscriber
                    // to the very partial that caused the product to render.
                    t.Displayed.Add(Words(text));
                    t.LastText=now;t.LastWords=text;
                }
                // Sample near the last voiced frame, independently of what
                // the decoder happens to have recognized by then.
                if(id==1548 && !queued && t.Closed<0 && now>=t.End-100) {
                    queued=true;
                    Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                        if(t.Closed<0 && t.Final<0 && speechStrip.IsVisible && !string.IsNullOrWhiteSpace(speechCaption.Text))
                            picture=Ui.Snapshot(frame,1.5);
                    }));
                }
            };
            Desktop.FieldEditProbe=writes.Enqueue;Desktop.ToggleProbe=writes.Enqueue;
            voice.PhraseStarted+=started;voice.PhrasePartial+=partial;voice.PhraseReady+=ready;
            voice.CommandSegmentClosed+=closed;voice.Error+=failed;voice.PhraseMissed+=missed;voice.Stopped+=stopped;
            CompositionTarget.Rendering+=paint;
            try {
                labTimer.Start();
                await BeginHandsFree();
                int version=voice.OnsetVersion,generation=voiceGeneration;
                Require(!speechStrip.IsVisible && voice.WhisperPartials,"Captions were active before speech or previews were disabled.");
                for(int i=0;i<clips.Length;i++) {
                    t=new CaptionTrace { Number=i+1,Start=labTimer.ElapsedMilliseconds };
                    labSpeech.Say(clips[i],true);
                    t.End=t.Start+labSpeech.SpeechEnd;
                    await GuideWait(()=>error!=null || t.Final>=0,"Missing local transcription.",25000);
                    t.Report(id);
                    Require(error==null && t.Onset>=t.Start && t.First>=t.Onset && t.First<t.End && t.Closed>=t.End &&
                        t.Final>=t.Closed && Words(t.Transcript)==Words(prompts[i]) && voice.OnsetVersion==version+i+1 &&
                        voice.CommandSession(i+1) && t.Peak>0 && t.Changes>0 && t.BarChanges>0 &&
                        (t.Transcribing<0 || (t.Transcribing>=t.Closed && t.Transcribing<=t.Final)) &&
                        t.Displayed.All(t.Partials.Contains) &&
                        (t.FirstText<0?pin && t.Partials.Count==0:t.FirstText>=t.First && t.LastSeen<=t.Final),
                        "Unexpected caption timeline, levels or speech / "+error+" / "+t.Transcript);
                    if(pin) {
                        await GuideWait(()=>job==null && overlay!=null && overlay.Painted && overlay.InPlace &&
                            !overlay.SpeechHint,"Missing checked-state preview.");
                        await CheckHighlight(initial,node);
                        CheckListeningButton(ValueControl<Button>("ReviewSpokenPreview"));
                        Require(LabNotices().Contains(node.Name) && LabNotices().Contains(L("未勾选 → 已勾选","Unchecked → Checked")),
                            "Wrong checkbox preview / "+LabNotices());
                    } else await RevisionPreviewCard(initial,node,"set",id==1548?"Green":i==0?"Red":"Gold");
                    await InspectLab("","","");
                    Require(!speechStrip.IsVisible && !PendingSpeech && heardViews.Count==0 && recording && live &&
                        generation==voiceGeneration && mode=="preview" && !takeover.Armed && approvals==0 && cancellations==0 &&
                        decision==null && job==null && !LiveInputActive && writes.IsEmpty && error==null,
                        "Caption stayed visible, listening restarted, or Preview acted / "+error+" / "+LabNotices());
                }
                elapsed=labTimer.ElapsedMilliseconds-t.End;
                if(id==1548) {
                    Require(picture!=null,"Missing live WPF caption screenshot.");
                    string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"listening-caption-"+L("zh","en")+".png");
                    var png=new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(picture));
                    using(var file=File.Create(path))png.Save(file);
                }
            } finally {
                CompositionTarget.Rendering-=paint;
                voice.PhraseStarted-=started;voice.PhrasePartial-=partial;voice.PhraseReady-=ready;
                voice.CommandSegmentClosed-=closed;voice.Error-=failed;voice.PhraseMissed-=missed;voice.Stopped-=stopped;
                Desktop.FieldEditProbe=null;Desktop.ToggleProbe=null;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Caption fixture did not close.");
        }
    }
}
