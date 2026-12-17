using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Box = System.Drawing.Rectangle;
using Pixels = System.Drawing.Size;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // A region returned by a vision model is never an action target. Keep
        // only the local appearance template, validated reader and geometry.
        const int PictureDuration=30000;
        sealed class PictureSession
        {
            internal int Id,X,Y,Started,Answered,QuestionAfter,QuestionSequence;
            internal string Question,Prompt,SurfaceStamp;
            internal Pixels Size;
            internal Box Initial,Current;
            internal Func<CancellationToken,byte[]> Capture;
            internal VisualTracker Tracker;
            internal readonly Stopwatch Time=new Stopwatch();
            internal readonly CancellationTokenSource Life=new CancellationTokenSource();
            internal DispatcherTimer Tick;
            internal Border Card;
            internal TextBlock Caption,Location,Answer;
            internal int Remaining { get { return PictureDuration-(int)Time.ElapsedMilliseconds; } }
            internal Box Read(CancellationToken stop)
            {
                stop.ThrowIfCancellationRequested();
                byte[] frame=Capture(stop);
                try {
                    Box box;
                    if(frame==null || !Tracker.Locate(frame,out box,stop) || box.Width<2 || box.Height<2 ||
                        box.Left<0 || box.Top<0 || box.Right>Size.Width || box.Bottom>Size.Height)
                        return Box.Empty;
                    stop.ThrowIfCancellationRequested();
                    return box;
                } finally { if(frame!=null)Array.Clear(frame,0,frame.Length); }
            }
        }
        PictureSession watchingPicture;
        int pictureId;
        partial void PictureTrace(string stage);

        void EndPicture()
        {
            var current=watchingPicture;
            if(current==null)return;
            watchingPicture=null;
            current.Tick.Stop();
            current.Time.Stop();
            current.Life.Cancel();
            current.Card.IsEnabled=false;
            feed.Children.Remove(current.Card);
        }

        void FinishPicture(PictureSession current,bool lost)
        {
            if(watchingPicture!=current)return;
            Unmark();
            if(quitting)return;
            Refresh();
            Notice(lost?L("无法核实唯一目标或图片已变化，已停止跟踪。请重新指定。",
                "The object is no longer unique or the picture changed. Tracking stopped."):
                L("已结束图片跟踪。","Picture tracking ended."),lost);
        }

        void PictureQuestion(VisualRequest request,string text,SpokenTurn spoken)
        {
            input.Clear(); lastTyped=""; previous=null;
            HidePicker(); Compact(false); voice.Silence();
            var current=watchingPicture;
            if(request!=null && request.Kind=="stop") {
                Unmark(); Refresh();
                Notice(L("已结束跟随。","Stopped following."));return;
            }
            if(request==null || current==null || current.Remaining<=0 ||
                (spoken!=null && spoken.PictureId!=current.Id) ||
                overlay==null || !overlay.Picture || !overlay.InPlace || !overlay.Painted) {
                Unmark(); BeginFeed(text); Refresh();
                Notice(L("请先指定一个图片目标，例如「跟随绿色三角形」。",
                    "Name one picture object first. Try “Track the green triangle”."),true);
                return;
            }
            // Do not answer from the last displayed rectangle, or even from a
            // capture already in progress at the time the question arrived.
            current.Question=request.Kind;
            current.Prompt=Short(text,70);
            current.QuestionSequence=dispatchSequence;
            current.QuestionAfter=current.Started;
            current.Answer.Text=L("正在核对新画面…","Checking a fresh frame…");
            Bottom();
        }

        async Task StartPicture(Shot scene,Node image,byte[] approved,Step mark,string label,CancellationToken stop)
        {
            status.Text=L("正在核对跟踪目标…","Checking the object…");
            var initial=Box.FromLTRB(mark.X,mark.Y,mark.X2+1,mark.Y2+1);
            PictureSession session=null;
            try {
                session=await ReadPicture(token=>{
                    var tracker=VisualTracker.Create(approved,initial,token);
                    if(tracker==null) { PictureTrace("Ambiguous reference");return null; }
                    PictureTrace("Template ready");
                    var capture=Desktop.ArtworkWatch(scene,image,token);
                    PictureTrace("Reader ready");
                    var state=new PictureSession { Tracker=tracker,Capture=capture,Initial=initial,
                        X=image.X,Y=image.Y,Size=new Pixels(image.W,image.H) };
                    state.Current=state.Read(token);
                    PictureTrace(state.Current.IsEmpty?"First match missing":"First match ready");
                    return state;
                },stop);
            } catch(InvalidOperationException) { stop.ThrowIfCancellationRequested(); }
            stop.ThrowIfCancellationRequested();
            if(session==null || session.Current.IsEmpty) {
                Notice(L("目标不够清晰、重复或图片已变化，未开始跟踪。",
                    "The target is unclear, repeated or changed. Tracking did not start."),true);
                return;
            }
            BeginPicture(session,scene,label);
        }

        void BeginPicture(PictureSession current,Shot scene,string label)
        {
            Unmark();
            current.Id=++pictureId;
            current.SurfaceStamp=Desktop.SpeechView.SurfaceStamp(scene);
            var group=new StackPanel();
            current.Caption=Ui.Txt("",13,Ui.Mint,true);
            var stop=Ui.Btn(L("停止跟踪","Stop tracking"),()=>FinishPicture(current,false),Ui.Line,Ui.Ink,29,11);
            group.Children.Add(Ui.LineUp(null,stop,current.Caption));
            group.Children.Add(Ui.Txt(Short(label,64),14,Ui.Ink,true).Margin(0,4,0,2));
            current.Location=Ui.Wrap(VisualRequest.Describe(Ui.Chinese,false,current.Size,current.Initial,current.Current),13,Ui.Ink);
            group.Children.Add(current.Location);
            current.Answer=Ui.Wrap(L("可说或输入「它移动了吗？」。仅在本机比对，不会点击。",
                "Ask “Did it move?” Matching stays on device. No clicks."),12,Ui.Soft);
            group.Children.Add(current.Answer.Margin(0,6,0,0));
            current.Card=Ui.Box(group,Ui.Panel,12,"#385653");
            current.Card.Padding=new Thickness(13,9,13,12);
            feed.Children.Add(current.Card.Margin(0,5,0,2));
            previous=null;
            watchingPicture=current;
            current.Time.Start();
            // Bound native reads even when the UI thread cannot run the timer.
            current.Life.CancelAfter(PictureDuration);
            current.Tick=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(200) };
            current.Tick.Tick+=delegate { PictureTick(current); };
            current.Tick.Start();
            try {
                ShowLayer(Overlay.TrackPicture(scene,current.X,current.Y,current.Current,Short(label,55),PictureDuration+1000));
                PictureTick(current);
                Bottom();
                ObservePicture(current,target);
            } catch {
                FinishPicture(current,true);
                throw;
            }
        }

        void PictureTick(PictureSession current)
        {
            if(current!=watchingPicture)return;
            if(current.Remaining<=0) { FinishPicture(current,false);return; }
            int seconds=(current.Remaining+999)/1000;
            current.Caption.Text=L("本机跟踪 · 剩余 "+seconds+" 秒","Tracking locally · "+seconds+"s left");
        }

        async void ObservePicture(PictureSession current,Target window)
        {
            var token=current.Life.Token;
            try {
                long nextRead=110;
                while(watchingPicture==current && current.Remaining>0) {
                    // Cap idle sampling at four frames per second. Do not add
                    // another fixed delay after a slow UI Automation walk.
                    await Task.Delay((int)Math.Max(15,nextRead-current.Time.ElapsedMilliseconds),token);
                    if(watchingPicture!=current || target!=window || quitting || current.Remaining<=0)break;
                    nextRead=current.Time.ElapsedMilliseconds+250;
                    int frame=++current.Started;
                    var next=await ReadPicture(current.Read,token,3000);
                    if(watchingPicture!=current || target!=window || quitting || current.Remaining<=0)break;
                    if(next.IsEmpty || overlay==null || !overlay.Picture || !overlay.InPlace) {
                        FinishPicture(current,true);return;
                    }
                    if(next!=current.Current) {
                        current.Current=next;
                        overlay.PlacePicture(current.X,current.Y,next);
                        current.Location.Text=VisualRequest.Describe(Ui.Chinese,false,current.Size,current.Initial,next);
                        if(current.Question==null)current.Answer.Text=L("位置已更新。可问「它移动了吗？」。",
                            "Position updated. Ask “Did it move?”");
                    }
                    if(current.Question!=null && frame>current.QuestionAfter) {
                        string kind=current.Question;
                        current.Question=null;
                        current.Answer.Text="";
                        if(current.QuestionSequence!=dispatchSequence || input.Text.Length>0)continue;
                        string answer=VisualRequest.Describe(Ui.Chinese,kind=="moved",current.Size,current.Initial,next);
                        current.Location.Text=answer;
                        current.Answer.Text=current.Prompt+L("  ·  已核对新画面","  ·  Updated from a fresh frame");
                        current.Answered=frame;
                        if(prefs.Speak && !recording && !demo)voice.Speak(answer);
                        Bottom();
                    }
                }
            } catch(OperationCanceledException) {
            } catch(Exception e) {
                PictureTrace(e.GetType().Name);
                FinishPicture(current,true);
            } finally {
                FinishPicture(current,false);
                current.Life.Dispose();
            }
        }
    }
}
