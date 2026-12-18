// Only the isolated, silent command source is active. The callbacks below
// exercise real utterance and recording lifetimes without an ASR request.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        // Exercise the production event subscription as well as the UI
        // handler. The input source remains silent, so no decoder is invoked.
        internal void CaptionLabClosed(int phrase)
        {
            var ended=CommandSegmentClosed;
            if(ended==null || !CommandSession(phrase))
                throw new InvalidOperationException("No active command boundary.");
            ended(phrase);
        }
    }

    internal sealed partial class Cockpit
    {
        void CaptionIdle(string draft="")
        {
            frame.UpdateLayout();
            Require(!speechStrip.IsVisible && !speechMeter.IsEnabled && speechBars.All(b=>b.Height==3) &&
                captionTurn==null && captionLine=="" && speechPhase.Text=="" && speechCaption.Text=="" && input.Text==draft,
                "Stale transcript or overwritten draft.");
        }

        Rect CaptionBounds(FrameworkElement item)
        {
            var r=new Rect(item.TranslatePoint(new Point(),frame),item.RenderSize);
            Require(item.IsVisible && r.Width>0 && r.Height>0 && r.Left>=-1 && r.Top>=-1 &&
                r.Right<=frame.ActualWidth+1 && r.Bottom<=frame.ActualHeight+1,
                "The listening strip or its controls are clipped.");
            return r;
        }

        void CheckCaption(string expected,bool finishing=false,bool tail=false)
        {
            frame.UpdateLayout();
            string text=speechCaption.Text;
            string phase=finishing?L("正在转写","Transcribing"):L("正在听","Listening");
            Require(speechPhase.Text==phase && voice.CommandSession() && PendingSpeech &&
                recording && live && input.Text=="" && decision==null && job==null && !takeover.Armed &&
                (tail?text.StartsWith("…",StringComparison.Ordinal) && text.EndsWith(expected,StringComparison.Ordinal):
                    text==expected),"Incorrect transcript, phase or command state.");
            var strip=CaptionBounds(speechStrip);
            var label=CaptionBounds(speechPhase);
            CaptionBounds(stopLabel);
            CaptionBounds(status);
            var caption=CaptionBounds(speechCaption);
            var overlap=Rect.Intersect(strip,CaptionBounds(input));
            var textOverlap=Rect.Intersect(label,caption);
            Require((overlap.IsEmpty || overlap.Width<=1 || overlap.Height<=1) &&
                (textOverlap.IsEmpty || textOverlap.Width<=1 || textOverlap.Height<=1) &&
                caption.Left>=strip.Left-1 && caption.Right<=strip.Right+1 && caption.Bottom<=strip.Bottom+1,
                "The transcript overlaps the phase or the command composer.");
            var face=new Typeface(speechCaption.FontFamily,speechCaption.FontStyle,
                speechCaption.FontWeight,speechCaption.FontStretch);
            var measured=new FormattedText(text,CultureInfo.CurrentUICulture,speechCaption.FlowDirection,
                face,speechCaption.FontSize,Brushes.White,VisualTreeHelper.GetDpi(speechCaption).PixelsPerDip);
            Require(measured.WidthIncludingTrailingWhitespace<=caption.Width+2 &&
                measured.Height<=caption.Height+2,"The displayed tail overflows the caption.");
            ListeningButtons();
        }

        // Hold the real delivery closure, including the VoiceInput generation
        // check. Calling CommandPartial directly would bypass this protection.
        Action QueuedCaption(int phrase,string text,bool final=false)
        {
            var post=voice.Post;
            Action queued=null;
            try {
                voice.Post=action=>{
                    if(Dispatcher.CheckAccess() && queued==null)queued=action;
                    else post(action);
                };
                voice.HintLabResult(phrase,text,final);
            } finally { voice.Post=post; }
            Require(queued!=null,"Missing recognition callback.");
            return queued;
        }

        async Task CaptionMiss(int phrase,string draft="")
        {
            voice.HintLabResult(phrase,"",true);
            await GuideWait(()=>!PendingSpeech && heardViews.Count==0,"A rejected phrase stayed current.");
            CaptionIdle(draft);
        }

        async Task CaptionDuringRead()
        {
            var hold=new HintBarrier();
            hintBarrier=hold;
            try {
                string first=L("高亮标题","Highlight Title"),next=L("我想整理一下周末的计划","My plans for the weekend");
                long sent=labTimer.ElapsedMilliseconds;
                voice.HintLabResult(1,first);
                await GuideWait(()=>hold.Calls==1 && speechCaption.Text==first,"No caption during the UIA check.");
                Require(readingHint && !hold.Release.Task.IsCompleted && overlay==null && hold.Errors==0,
                    "The first transcript waited for a completed pointer.");
                CheckCaption(first);
                long changed=labTimer.ElapsedMilliseconds;
                voice.HintLabResult(1,next);
                await GuideWait(()=>speechCaption.Text==next,"New caption blocked by the old UIA read.");
                CheckCaption(next);
                firstVerifiedMark=labTimer.ElapsedMilliseconds;
                Require(hold.Calls==1 && hold.Resumed==0 && hold.Errors==0 && readingHint,
                    "Another UIA read ran over the parked hint.");
                Console.WriteLine("Caption refresh lang={0} first_ms={1} next_ms={2} pending_reads={3}",
                    L("zh","en"),changed-sent,firstVerifiedMark.Value-changed,hold.Calls);
                ListeningSnapshot("hearing");
                voice.CaptionLabClosed(1);
                CheckCaption(next,true);
                ListeningSnapshot("transcribing");
                await CaptionMiss(1);
            } finally {
                hold.Release.TrySetResult(true);
                hintBarrier=null;
            }
            await GuideWait(()=>hold.Resumed==1 && !readingHint,"The stale pointer did not retire.");
            Require(hold.Errors==0 && overlay==null,"An expired partial created an outline.");
        }

        async Task CaptionReordered(string next)
        {
            var old=QueuedCaption(1,"Old partial");
            var missed=QueuedCaption(1,"",true);
            await HintLabOnset(2);
            Require(string.IsNullOrEmpty(speechCaption.Text),"A new onset retained the previous transcript.");
            QueuedCaption(2,next)();
            CheckCaption(next);
            old();
            CommandPartial(1,"Old partial");
            CommandTranscribing(1);
            CheckCaption(next);
            voice.HintLabLateFinal(1,PinCommand(true));
            await GuideWait(()=>!heardViews.ContainsKey(1),"The late first final was not delivered.");
            missed();
            CheckCaption(next);
            voice.CaptionLabClosed(2);
            CheckCaption(next,true);
            await CaptionMiss(2);
            CommandPartial(2,"Rejected");
            CommandTranscribing(2);
            CaptionIdle();

            await HintLabOnset(3);
            QueuedCaption(3,next)();
            voice.CaptionLabClosed(3);
            CheckCaption(next,true);
            SelectMode("guide");
            CaptionIdle();
            SelectMode("preview");
            QueuedCaption(3,"After mode change")();
            QueuedCaption(3,PinCommand(true),true)();
            CaptionIdle();
            Require(!PendingSpeech && heardViews.Count==0 && job==null,"Changing mode revived an old transcript.");
        }

        async Task CaptionRestart(bool all,string next)
        {
            int generation=voiceGeneration;
            var route=commandRoute;
            var queued=QueuedCaption(1,"Retired transcript");
            var final=QueuedCaption(1,PinCommand(true),true);
            SwitchClick(all?handsFree:stopTask);
            CaptionIdle();
            if(all) {
                await GuideWait(()=>!recording && !live && voice.CaptureReleased,"Listening stayed on.");
                // Recreate the panel as a settings change would. No preferences
                // are persisted and the same voice source remains bound.
                Build();
                frame.UpdateLayout();
                await BeginHandsFree();
                Require(voiceGeneration>generation,"The recording was not replaced.");
            } else Require(voiceGeneration==generation && commandRoute==route && voice.CommandSession() &&
                !voice.CommandSession(1) && recording && live,"Task stop lost the session or kept the old phrase.");
            CaptionIdle();
            // Restarted recordings reuse phrase 1. A phrase number alone is
            // insufficient to distinguish the old callback from this one.
            int current=all?1:2;
            await HintLabOnset(current);
            QueuedCaption(current,next)();
            queued();
            final();
            CheckCaption(next);
            if(all) {
                bool? once=null;
                speechBars[1].Height=12;
                EventHandler observe=delegate { if(!once.HasValue)once=speechBars[0].Height==12; };
                speechMeter.Tick+=observe;
                try { await GuideWait(()=>once.HasValue,"The rebuilt meter did not tick."); }
                finally { speechMeter.Tick-=observe; }
                Require(once==true,"The rebuilt meter advanced more than once per tick.");
            }
            await CaptionMiss(current);
        }

        async Task CaptionDraft()
        {
            string draft=L("草稿 42","Draft 42");
            var delayed=QueuedCaption(1,"Delayed recognition");
            input.Text=draft;
            CaptionIdle(draft);
            QueuedCaption(1,"While typing")();
            CaptionIdle(draft);
            input.Clear();
            delayed();
            CommandTranscribing(1);
            CaptionIdle();
            // Even a perfectly recognized command may not reclaim the turn
            // after the user erases a draft.
            QueuedCaption(1,PinCommand(true),true)();
            await GuideWait(()=>!PendingSpeech && heardViews.Count==0,"Typed-over phrase stayed current.");
            Require(job==null && ValueControl<Button>("ReviewSpokenPreview")==null && overlay==null,"The erased draft revived its old command.");
            CaptionIdle();
            input.Text=draft;
            voice.HintLabResult(2);
            await Task.Delay(100);
            Require(voice.CommandSession(2),"No onset during the draft.");
            QueuedCaption(2,"Another phrase")();
            CaptionIdle(draft);
            input.Clear();
            QueuedCaption(2,"After clearing")();
            CaptionIdle();
            await CaptionMiss(2);
            var onset=QueuedCaption(3,null);
            input.Text=draft;
            input.Clear();
            onset();
            QueuedCaption(3,"Delayed onset")();
            CaptionIdle();
            QueuedCaption(3,PinCommand(true),true)();
            Require(!PendingSpeech && job==null && heardViews.Count==0,"A delayed onset outlived a typed draft.");
            await HintLabOnset(4);
            QueuedCaption(4,"Fresh")();
            CheckCaption("Fresh");
            await CaptionMiss(4);
        }

        async Task CaptionLayout(bool small)
        {
            if(small) {
                SwitchClick(mini);
                await GuideWait(()=>compact && !page.IsVisible,"Could not open compact mode.");
            } else {
                QueuedCaption(1,"A\u202eB\u2069C\nD\tE\u200fF\u2028G")();
                CheckCaption("A B C D E F G");
                QueuedCaption(1,"A\u200dB\udc00C\ud800D")();
                CheckCaption("A B C D");
                QueuedCaption(1,"👩\u200d💻 Cafe\u0301")();
                CheckCaption("👩\u200d💻 Cafe\u0301");
            }
            string suffix=L("终点 42","End 42");
            string body=string.Concat(Enumerable.Repeat(small?"周末的旅行计划 · Weekend itinerary ":"🌲🚲",32));
            QueuedCaption(1,body+suffix)();
            CheckCaption(suffix,false,true);
            string text=speechCaption.Text;
            Require(text.Length<body.Length && (body+suffix).EndsWith(text.Substring(1),StringComparison.Ordinal) &&
                DictationLine.VisibleLine(text,512),"The caption cut a surrogate or introduced an invisible character.");
            if(small) {
                ListeningSnapshot("compact");
                SwitchClick(mini);
                await GuideWait(()=>!compact && page.IsVisible,"Could not expand the panel.");
                CheckCaption(suffix,false,true);
            }
            await CaptionMiss(1);
        }

        async Task CaptionWindowPicker()
        {
            var previousSource=availableWindows;
            var browser=target;
            var delayed=QueuedCaption(1,"Old window");
            try {
                availableWindows=()=>new List<Target>{browser};
                SwitchClick(targetButton);
                CaptionIdle();
                var row=await WaitForWindowRow(browser);
                delayed();
                CaptionIdle();
                SwitchClick(Elements(pop).OfType<Button>().Single(b=>b.ToolTip as string==L("返回","Back")));
                SwitchClick(row);
                Require(!picker && windowSwitch==null && !recording && !live && voice.CaptureReleased &&
                    target==browser && !voice.CommandSession(),"Back or a stale picker row restarted listening.");
                CaptionIdle();
            } finally { availableWindows=previousSource; }
        }

        async Task LiveCaptionLab(Shot initial,int id)
        {
            Require(id>=1540 && id<=1547 && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && SameFixture(initial) && !initialPin && mode=="preview" && prefs.Provider=="local" &&
                prefs.SpeechKey=="" && !prefs.Speak && labSpeech!=null && labSpeech.KeepAlive && !labTimer.IsRunning &&
                !recording && !live && voice.CaptureReleased && !readingHint && hintBarrier==null &&
                !LiveInputActive && !takeover.Armed && job==null && decision==null && overlay==null,
                "Expected a private silent Preview fixture.");
            var browser=target;
            FixtureDesktop.CheckWindow(new IntPtr(browser.Handle),browser.Pid);
            prefs.Bilingual=true;
            prefs.SelectLocalVoice(Ui.Chinese);
            prefs.KeepHistory=true;
            var history=recent.ToArray();
            var saved=prefs.History.ToArray();
            string error=null;
            Action<string> failed=s=>error=s;
            voice.Error+=failed;
            try {
                labTimer.Start();
                CaptionIdle();
                await BeginHandsFree();
                CaptionIdle();
                int generation=voiceGeneration;
                await HintLabOnset(1);
                frame.UpdateLayout();
                Require(string.IsNullOrEmpty(speechCaption.Text) && speechStrip.IsVisible &&
                    speechPhase.Text==L("正在听","Listening"),"Unexpected initial caption or phase.");
                if(id==1540)await CaptionDuringRead();
                else {
                    string first=L("周末出发","This weekend"),next=L("周一回来","Back on Monday");
                    QueuedCaption(1,first)();
                    CheckCaption(first);
                    if(id==1541)await CaptionReordered(next);
                    else if(id==1542 || id==1543)await CaptionRestart(id==1543,next);
                    else if(id==1544)await CaptionDraft();
                    else if(id==1545 || id==1546)await CaptionLayout(id==1545);
                    else await CaptionWindowPicker();
                }
                await GuideWait(()=>!readingHint && !PendingSpeech && heardViews.Count==0,"A retired caption remained active.");
                await Task.Delay(150);
                CaptionIdle();
                await InspectLab("","","");
                elapsed=labTimer.ElapsedMilliseconds;
                Require(error==null && history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) &&
                    job==null && decision==null && approvals==0 && cancellations==0 && previous==null &&
                    !takeover.Armed && !LiveInputActive && overlay==null && tracking==null && proposal==null &&
                    target==browser && mode=="preview" && ValueControl<Button>("ReviewSpokenPreview")==null &&
                    (id==1547?!recording && !live:recording && live && voice.CommandSession() &&
                        !voice.CaptureReleased && (id==1543 || voiceGeneration==generation)),
                    "A caption submitted a command, kept permissions or changed the recording / "+error);
                Console.WriteLine("Caption case={0} lang={1} recording={2} approvals={3} events=[{4}]",
                    id,L("zh","en"),recording,approvals,events);
            } finally {
                voice.Error-=failed;
                Stop();
            }
            await GuideWait(()=>voice.CaptureReleased && !voice.CommandSession(),"Caption fixture stayed active.");
            CaptionIdle();
        }
    }
}
