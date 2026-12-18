using System;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        Border speechStrip;
        TextBlock speechPhase,speechCaption;
        readonly Border[] speechBars=new Border[8];
        readonly DispatcherTimer speechMeter=new DispatcherTimer(DispatcherPriority.Background) {
            Interval=TimeSpan.FromMilliseconds(60)
        };
        SpokenTurn captionTurn;
        string captionLine="";

        Border BuildSpeechStrip()
        {
            var wave=Ui.Row();
            for(int i=0;i<speechBars.Length;i++) {
                var bar=speechBars[i]=Ui.Box(null,Ui.Mint,1.5);
                bar.Width=3;bar.Height=3;
                wave.Children.Add(bar.Margin(0,0,2,0));
            }
            speechPhase=Ui.Txt("",12,Ui.Mint,true);
            speechCaption=Ui.Txt("",14);
            speechCaption.TextTrimming=TextTrimming.None;
            speechCaption.ClipToBounds=true;
            speechCaption.SizeChanged+=delegate { FitCaption(); };
            var divider=new Border { Width=1,Height=15,Background=Ui.B("#45616B") };
            var lead=Ui.Row(wave.Margin(0,0,7,0),speechPhase,divider.Margin(10,0,10,0));
            speechStrip=Ui.Box(Ui.LineUp(lead,null,speechCaption).Margin(10,0,10,0),"#20373F",9).Margin(6,6,6,0);
            speechStrip.Height=34;
            speechStrip.IsHitTestVisible=false;
            speechStrip.Visibility=Visibility.Collapsed;
            return speechStrip;
        }

        // Pull a recent level on the UI thread. Never queue a render for
        // each PCM buffer, especially while the recognizer is busy.
        void UpdateSpeechMeter(object sender,EventArgs e)
        {
            if(captionTurn==null || !CaptionCurrent(captionTurn.Phrase)) { ClearCommandCaption();return; }
            for(int i=1;i<speechBars.Length;i++)speechBars[i-1].Height=speechBars[i].Height;
            speechBars[speechBars.Length-1].Height=3+voice.CommandLevel*.17;
        }
        bool CaptionCurrent(int phrase)
        {
            return captionTurn!=null && captionTurn==spokenTurn && PendingSpeech && captionTurn.Phrase==phrase &&
                ListeningForCommands && !quitting && !captionTurn.Typed && voice.CommandSession(phrase);
        }
        void BeginCommandCaption(SpokenTurn turn)
        {
            if(!ListeningForCommands || !voice.CommandSession(turn.Phrase))return;
            captionTurn=turn;
            speechPhase.Text=L("正在听","Listening");
            speechStrip.Visibility=Visibility.Visible;
            speechMeter.Start();
        }
        void StopSpeechMeter()
        {
            speechMeter.Stop();
            foreach(var bar in speechBars)bar.Height=3;
        }
        void CommandTranscribing(int phrase)
        {
            if(!CaptionCurrent(phrase))return;
            StopSpeechMeter();
            speechPhase.Text=L("正在转写","Transcribing");
        }
        void ClearCommandCaption()
        {
            if(captionTurn==null)return;
            captionTurn=null;
            StopSpeechMeter();
            speechStrip.Visibility=Visibility.Collapsed;
            speechPhase.Text=speechCaption.Text=captionLine="";
        }

        // This bounded, single-line copy is only for display. Recognition,
        // command parsing and confirmation always use the original words.
        void CaptionWords(int phrase,string words)
        {
            if(!CaptionCurrent(phrase))return;
            int start=Math.Max(0,words.Length-256);
            bool emojiJoiners=words.IndexOf('\u200d',start)>=0 && DictationLine.VisibleLine(words.Substring(start),256);
            var line=new StringBuilder();
            if(start>0)line.Append('…');
            bool space=false;
            for(int i=start;i<words.Length;i++) {
                var category=CharUnicodeInfo.GetUnicodeCategory(words,i);
                if(char.IsWhiteSpace(words,i) || (category==UnicodeCategory.Format && !(emojiJoiners && words[i]=='\u200d')) ||
                    category==UnicodeCategory.Control || category==UnicodeCategory.Surrogate) {
                    space=line.Length!=0;continue;
                }
                if(space)line.Append(' ');
                space=false;
                int count=char.IsSurrogatePair(words,i)?2:1;
                line.Append(words,i,count);
                i+=count-1;
            }
            string next=line.ToString();
            if(captionLine==next)return;
            captionLine=next;
            FitCaption();
        }
        void FitCaption()
        {
            double width=speechCaption.ActualWidth-2;
            if(width<=0 || captionLine.Length==0) { speechCaption.Text="";return; }
            var face=new Typeface(speechCaption.FontFamily,speechCaption.FontStyle,
                speechCaption.FontWeight,speechCaption.FontStretch);
            double scale=VisualTreeHelper.GetDpi(speechCaption).PixelsPerDip;
            Func<string,bool> fits=s=>new FormattedText(s,CultureInfo.CurrentUICulture,
                speechCaption.FlowDirection,face,speechCaption.FontSize,speechCaption.Foreground,scale)
                .WidthIncludingTrailingWhitespace<=width;
            if(fits(captionLine)) { speechCaption.Text=captionLine;return; }
            // Keep the user's latest correction in view on both panel sizes.
            var cuts=DictationText.Boundaries(captionLine);
            int lo=1,hi=captionLine.Length;
            if(!fits("…")) { speechCaption.Text="";return; }
            while(lo<hi) {
                int mid=(lo+hi)/2,cut=mid;
                while(!cuts[cut])cut++;
                if(fits("…"+captionLine.Substring(cut)))hi=mid;
                else lo=cut+1;
            }
            while(!cuts[lo])lo++;
            speechCaption.Text="…"+captionLine.Substring(lo);
        }
    }
}
