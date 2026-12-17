using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        readonly List<int> scrollMoves=new List<int>();
        partial void OnScrollVerified(int direction,double position)
        {
            if(!firstVerifiedMark.HasValue)firstVerifiedMark=labTimer.ElapsedMilliseconds;
            scrollMoves.Add(direction);
            Console.WriteLine("Scroll verified {0} at {1} ms / {2:F2}%",direction,labTimer.ElapsedMilliseconds,position);
        }
        async Task ScrollStopped(string expected)
        {
            await GuideWait(()=>job==null,"Did not end scrolling.",8000);
            elapsed=labTimer.ElapsedMilliseconds;
            Require(!recording && !live && scrolling==null && decision==null && !takeover.Armed &&
                overlay==null && heardViews.Count==0 && previous==null && input.Text.Length==0,"State survived stop.");
            await Task.Delay(650);
            await InspectLab("","",expected);
        }
        string ScrollLog()
        {
            return string.Concat(scrollMoves.Select(i=>i>0?" down":" up"));
        }
        async Task ScrollAudio(ScrollSession session)
        {
            string[] phrases={L("向下滚动列表，一直往下滚动","Scroll down the page a little more"),
                L("暂停","Pause"),L("继续","Resume"),L("向上滚动","Scroll up"),L("停止","Stop")};
            int n=0;
            long onset=-1;
            voice.PhraseStarted+=id=>{ onset=labTimer.ElapsedMilliseconds;Console.WriteLine("Onset {0} at {1} ms",id,onset); };
            voice.PhrasePartial+=(id,text)=>Console.WriteLine("Partial {0} at {1} ms [{2}]",id,labTimer.ElapsedMilliseconds,text);
            voice.Final+=text=>{ n++;Console.WriteLine("Raw transcript "+text); };
            voice.Error+=error=>Console.WriteLine("Error "+error);
            for(int i=0;i<phrases.Length;i++) {
                var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,phrases[i]));
                int before=scrollMoves.Count;
                long start=labTimer.ElapsedMilliseconds;
                labSpeech.Say(pcm,true);
                long end=start+labSpeech.SpeechEnd;
                Console.WriteLine("Audio {0} from {1} to {2} ms [{3}]",i+1,start,end,phrases[i]);
                await GuideWait(()=>onset>=start,"Missing speech onset.",1100);
                Require(onset<end && onset-start<=600,"Unexpected PCM delivery delay.");
                if(i==4)break;
                await GuideWait(()=>job==null || n>i,"No spoken command.",8500);
                Require(job!=null && n==i+1 && scrolling==session,"Unexpected stop / "+LabNotices());
                if(i==0) {
                    await GuideWait(()=>scrollMoves.Count>0,"No movement while speaking.");
                    Console.WriteLine("First verified movement relative to audio end {0} ms",firstVerifiedMark.Value-end);
                    Require(scrollMoves[0]==1 && firstVerifiedMark.Value<end,"First movement was late.");
                    Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"voice-scroll-"+L("zh","en")+".png"),1.5);
                }
                if(i==1) {
                    int at=scrollMoves.Count;
                    await Task.Delay(1200);
                    Require(session.Motion.Direction==0 && scrollMoves.Count==at,"Did not pause.");
                }
                if(i==2 || i==3) {
                    int goal=i==2?1:-1;
                    await GuideWait(()=>scrollMoves.Skip(before).Count(d=>d==goal)>=2,"Did not continue or reverse.",6500);
                }
            }
            await GuideWait(()=>job==null,"Spoken stop not honored.",7000);
            Require(n>=4 && scrollMoves.Contains(-1),"Missing spoken controls.");
            await ScrollStopped(ScrollLog());
        }

        async Task MutateScroll(Shot scene,int id)
        {
            var change=new Step { Op="click",Id=One(scene,"button","Change scroll area").Id };
            await Task.Run(()=>Desktop.Execute(scene,change,false,CancellationToken.None));
            if(id==812)labUrl+="#changed";
            await Task.Delay(200);
        }
        async Task ScrollExercise(Shot initial,int id,string name)
        {
            if(id==802)Require(prefs.Bilingual,"Use the two local speech services.");
            else prefs.PreferWindowsSpeech=false;
            if(id==803)SelectMode("preview");
            string prompt=L("语音滚动项目列表","Voice scroll Item list");
            Func<string,Button> button=label=>Elements(feed).OfType<Button>().Single(b=>label.Equals(b.Content));
            if(id==815) {
                VoiceOptions();labTimer.Start();
                var menu=Elements(pop).OfType<Button>().Single(b=>L("语音滚动","Voice scrolling").Equals(b.ToolTip));
                menu.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();
            } else await SendLab(prompt);
            feed.UpdateLayout();
            if(id==803) {
                await GuideWait(()=>overlay!=null && overlay.Painted,"No preview outline.");
                Require(!recording && !takeover.Armed && decision==null && job==null,"Preview enabled capture.");
                await InspectLab("","","");
                button(L("切换到后台并核对","Review in Background")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await WaitLab();feed.UpdateLayout();
            }
            Require(decision!=null && !recording && !takeover.Armed && mode=="background" && LabNotices().Contains(name) &&
                LabNotices().Contains("30"),"No specific review / "+LabNotices());
            firstReview=labTimer.ElapsedMilliseconds;
            var allow=button(L("允许语音滚动","Allow voice scrolling"));
            if(!allow.IsEnabled) {
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!decision.Task.IsCompleted && !takeover.Armed,"Click-through approval.");
            }
            if(id==803) {
                button(L("取消","Cancel")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));cancellations++;
                await ScrollStopped("");
                await SendLab(L("语音滚动然后点击保存","Start voice scrolling then click Save"));
                Require(decision==null && job==null && !recording && !takeover.Armed,"Malformed prompt escaped.");return;
            }
            await GuideWait(()=>allow.IsEnabled && overlay.Painted,"No visible approval.");
            if(id==802)Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"scroll-review-"+L("zh","en")+".png"),1.5);
            if(id==809)await MutateScroll(initial,id);
            allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
            await GuideWait(()=>job==null || scrolling!=null,"No microphone.",8000);
            var session=scrolling;
            if(id==809) {
                Require(session==null && !recording && scrollMoves.Count==0,"Changed approval recorded audio.");
                await ScrollStopped(" changed down");return;
            }
            Require(session!=null && session.Region.Name==name && session.Region.Position==0 && takeover.Armed &&
                recording && live && !heardViews.Any(),"Unexpected scroll source / "+LabNotices());
            if(id==802){await ScrollAudio(session);return;}
            if(id==814) {
                long armed=labTimer.ElapsedMilliseconds;
                await GuideWait(()=>job==null,"No expiry.",33000);
                long cutoff=labTimer.ElapsedMilliseconds-armed;
                Console.WriteLine("Silent expiry {0} ms",cutoff);
                Require(cutoff>=29750 && cutoff<32000 && session.Count==0,"Unexpected cutoff.");
                await ScrollStopped("");return;
            }
            Action<int> onset=p=>{session.Motion.Freeze(p);SpeechBegan(p);};
            string down=L("向下滚动","Scroll down");
            onset(1);
            ScrollWords(2,down,false);ScrollWords(1,down,false);
            await Task.Delay(200);
            Require(scrollMoves.Count==0 && session.Motion.Direction==0,"A single or stale hypothesis moved.");
            ScrollWords(1,down,false);
            await GuideWait(()=>scrollMoves.Count==1,"No in-speech step.");
            await Task.Delay(1000);
            Require(scrollMoves.Count==1 && session.Motion.Direction==0,"Unconfirmed continuous movement.");
            if(id>=810 && id<=813) {
                var after=await InspectLab("",""," down");
                await MutateScroll(after,id);
                SpeechReady(1,down);
                await ScrollStopped(id==810?" down changed down":" down changed");
                Require(scrollMoves.Count==1,"Changed area received a second move.");return;
            }
            if(id==804 || id==815) {
                SpeechReady(1,down);
                await GuideWait(()=>scrollMoves.Count==2,"Did not continue.");
                onset(2);SpeechReady(2,L("快一点","Speed up"));
                Require(session.Motion.Speed==2 && session.Motion.Direction==1,"No speed increase.");
                await GuideWait(()=>scrollMoves.Count==3,"Missing faster step.");
                onset(3);SpeechReady(3,L("慢一点","Slow down"));
                Require(session.Motion.Speed==1 && session.Motion.Direction==1,"No slowdown.");
                onset(4);SpeechReady(4,L("暂停","Pause"));await Task.Delay(1200);
                Require(scrollMoves.Count==3,"Pause moved.");
                onset(5);SpeechReady(5,L("继续","Resume"));
                await GuideWait(()=>scrollMoves.Count==4,"No resume.");
                onset(6);SpeechReady(6,L("向上滚动一点","Scroll up a little"));
                await GuideWait(()=>scrollMoves.Count==5,"No reverse.");
                Require(scrollMoves.Last()==-1,"Wrong direction.");
                onset(7);SpeechReady(7,L("停止","Stop"));
            } else if(id==805 || id==806) {
                var lease=job.Token;
                takeover.Observe(id==806,id==806?256:512,0);
                Require(lease.IsCancellationRequested,"Input did not revoke.");
            } else if(id==807) {
                onset(2);SpeechReady(1,down);SpeechMissed(2);await Task.Delay(1200);
                Require(scrollMoves.Count==1 && session.Motion.Direction==0,"Late transcript restarted.");
                button(L("结束滚动","End scrolling")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            } else if(id==808) {
                SpeechReady(1,L("点击保存","Click Save"));await Task.Delay(1300);
                Require(job!=null && decision==null && session.Motion.Direction==0 && scrollMoves.Count==1,
                    "Unrelated action escaped.");Stop();
            } else if(id==816) {
                var lease=job.Token;
                onset(2);
                ScrollWords(1,L("停止","Stop"),false);
                Require(!lease.IsCancellationRequested,"Stale tentative stop escaped.");
                SpeechReady(1,L("停止","Stop"));
                Require(lease.IsCancellationRequested,"Delayed stop lost to a new onset.");
                SpeechReady(2,down);
            } else throw new Exception("Unimplemented exercise.");
            await ScrollStopped(id==804 || id==815?" down down down down up":" down");
        }
        async Task VoiceScrollLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background",
                "Only the isolated form may be scrolled.");
            string name=L("项目列表","Item list");
            if(id!=801){await ScrollExercise(initial,id,name);return;}
            labTimer.Start();
            var list=await Task.Run(()=>Desktop.ScrollRegions(initial,CancellationToken.None));
            Console.WriteLine("Scroll areas: "+string.Join(" / ",list.Select(a=>a.Name+" "+a.Position+"%")));
            var region=list.Single(a=>a.Name==name);
            var restore=PlaceScrollPanel(region.Scene,region.Box);
            Console.WriteLine("Area {0},{1} {2}x{3}, panel {4},{5} {6}x{7}",region.Scene.Left+region.Box.X,
                region.Scene.Top+region.Box.Y,region.Box.W,region.Box.H,Left,Top,Width,Height);
            await Task.Delay(150);
            int sends=0;
            foreach(int direction in new[]{0,-1,1,1,-1}) {
                var prior=region;
                long start=labTimer.ElapsedMilliseconds;
                region=await Task.Run(()=>Desktop.ScrollStep(prior,direction,CancellationToken.None,()=>{ sends++;return true; }));
                Console.WriteLine("Step {0} from {1} to {2} in {3} ms",direction,prior.Position,region.Position,
                    labTimer.ElapsedMilliseconds-start);
                Require(region.Name==name && (direction==0 || (direction<0 && prior.Position==0)?
                    region.Position==prior.Position:(region.Position-prior.Position)*direction>0),"Scroll direction.");
            }
            Require(sends==3,"Expected exactly three sends.");
            elapsed=labTimer.ElapsedMilliseconds;
            await InspectLab("",""," down down up");
            restore();
        }
    }
}
