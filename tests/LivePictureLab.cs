using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AirPilot
{
    public static partial class Desktop
    {
        [ThreadStatic] static long pictureStamp;
        [ThreadStatic] static string pictureTiming;
        static partial void ArtworkStage(string name,long at)
        {
            if(name=="start")pictureTiming="Capture";
            else if(pictureTiming!=null)pictureTiming+=" "+name+" "+(at-pictureStamp)*1000/Stopwatch.Frequency;
            pictureStamp=at;
            if(name=="finish") { Console.WriteLine(pictureTiming);pictureTiming=null; }
        }
    }
    internal sealed partial class Cockpit
    {
        partial void PictureTrace(string stage) { Console.WriteLine("Picture "+stage); }

        // A loopback observer serves one fixed normalized box only for safety
        // tests. Real-model and real-decoder cases use the local services.
        static void PictureResponse(TcpListener server,string run,string request)
        {
            using(var client=server.AcceptTcpClient())
            using(var io=client.GetStream()) {
                io.ReadTimeout=4000;
                var header="";
                while(!header.EndsWith("\r\n\r\n",StringComparison.Ordinal)) {
                    int ch=io.ReadByte();
                    Require(ch!=-1 && header.Length<16384,"Invalid header.");
                    header+=(char)ch;
                }
                int size=int.Parse(header.Split('\n').Single(line=>line.StartsWith("Content-Length:",
                    StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim());
                Require(size>0 && size<1000000 && header.StartsWith("POST /v1/chat/completions "),"Unexpected destination.");
                var payload=Encoding.UTF8.GetString(new BinaryReader(io).ReadBytes(size));
                string key="data:image/jpeg;base64,";
                int i=payload.IndexOf(key,StringComparison.Ordinal);
                Require(i>=0 && i==payload.LastIndexOf(key,StringComparison.Ordinal) &&
                    payload.Contains(request) && !payload.Contains(run) && !payload.Contains("file:///") &&
                    !payload.Contains("Events") && !payload.Contains("controls") && !payload.Contains("AirPilot Lab"),
                    "Only the requested object and a single crop may be sent.");
                int start=i+key.Length;
                var bytes=Convert.FromBase64String(payload.Substring(start,payload.IndexOf('"',start)-start));
                using(var stream=new MemoryStream(bytes))
                using(var picture=new System.Drawing.Bitmap(stream)) {
                    var a=picture.GetPixel(picture.Width*50/220,picture.Height*70/140);
                    var b=picture.GetPixel(picture.Width*160/220,picture.Height*80/140);
                    Require(Math.Abs((double)picture.Width/picture.Height-220.0/140)<.02 &&
                        a.B>170 && a.R<100 && b.G>95 && b.R<40,"Wrong outgoing picture.");
                }
                string body="data: {\"choices\":[{\"delta\":{\"content\":\"{\\\"bbox_2d\\\":[523,143,932,786]}\"},\"finish_reason\":\"stop\"}]}\n\ndata: [DONE]\n\n";
                byte[] response=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: text/event-stream\r\nContent-Length: "+
                    body.Length+"\r\n\r\n"+body);
                io.Write(response,0,response.Length);
            }
        }

        bool AtTriangle(Shot s,Node image,int center)
        {
            if(overlay==null || !overlay.Picture || !overlay.InPlace || !overlay.Painted ||
                overlay.IsHitTestVisible || overlay.ShowActivated)return false;
            var group=VisualTreeHelper.GetDrawing(overlay);
            if(group==null)return false;
            foreach(var shape in Shapes(group).Where(d=>d.Pen!=null && d.Geometry is RectangleGeometry)) {
                var r=shape.Geometry.Bounds;
                var p=overlay.PointToScreen(r.TopLeft);
                var q=overlay.PointToScreen(r.BottomRight);
                var box=new Rect((p.X-s.Left-image.X)*220/image.W,(p.Y-s.Top-image.Y)*140/image.H,
                    (q.X-p.X)*220/image.W,(q.Y-p.Y)*140/image.H);
                if(box.Contains(center,80) && !box.Contains(center==160?50:166,70) &&
                    Math.Abs(box.Left+box.Width/2-center)<9 && box.Width>=55 && box.Width<=112 && box.Height>=55)
                    return true;
            }
            return false;
        }

        async Task LivePictureLab(Shot initial,int id)
        {
            Require(Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) && labUrl.Contains("&motion=1") &&
                initial.Sensitive && initial.Jpeg==null && mode=="guide","Private Edge and protected window required.");
            var image=One(initial,"image",L("图形","Shapes"));
            var first=L("跟随绿色三角形","Track the green triangle");
            var query=L("它移动了吗","Did it move?");
            string preview=L("预览图片","Preview picture"),share=L("允许本次","Allow once");
            bool model=id==601 || id==602;
            var observer=new TcpListener(IPAddress.Loopback,0);
            observer.Start();
            var run=new SpokenRun();
            try {
                prefs.Provider="compatible";
                var config=new ModelConfig { Provider="compatible",Model="airpilot-vision",SendImage=true,
                    Endpoint="http://127.0.0.1:"+(model?visionPort:((IPEndPoint)observer.LocalEndpoint).Port)+"/v1" };
                prefs.Profiles[prefs.Provider]=config;
                byte[] follow=null;
                if(id==602) {
                    var start=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,first));
                    follow=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,query));
                    voice.SpeechStarted+=delegate {run.Starts++;run.Onset=labTimer.ElapsedMilliseconds;};
                    voice.Final+=text=>{run.Finals++;run.Final=labTimer.ElapsedMilliseconds;Console.WriteLine("Raw transcript "+text);};
                    voice.PhraseMissed+=phrase=>run.Error="No transcript "+phrase;
                    voice.Error+=error=>run.Error=error;
                    await OpenLabSpeech();
                    await SayLab(run,first,start);
                } else {
                    labTimer.Start();
                    Dispatch(first);
                    await WaitLab();
                }
                feed.UpdateLayout();
                Require(decision!=null && LabNotices().Contains(L("30 秒","30 seconds")) &&
                    !observer.Pending() && watchingPicture==null,"Tracking needs explicit consent / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                if(id==608) {
                    await LabConsent(preview,true);
                    Require(decision==null && job==null && overlay==null && pictureRead==null,"Late capture after decline.");
                    Dispatch(first);await WaitLab();
                }
                await LabConsent(preview);
                CheckLabPixels(image);
                Require(watchingPicture==null && !observer.Pending(),"Shared before preview.");
                if(id==608) {
                    await LabConsent(share,true);
                    Dispatch(L("跟随三角形然后点击它","Track the triangle and click it"));await WaitLab();
                    Require(watchingPicture==null && decision==null && job==null && !observer.Pending() &&
                        LabNotices().Contains(L("先指定","Name one picture object")),"Decline or multiple actions escaped locally.");
                    elapsed=labTimer.ElapsedMilliseconds;
                    await InspectLab("","","");
                    return;
                }
                Task wire=null;
                if(!model)wire=Task.Run(()=>PictureResponse(observer,labRun,L("圈出绿色三角形","Circle the green triangle")));
                await LabConsent(share);
                if(wire!=null && wire.IsCompleted)await wire;
                Require(job==null && watchingPicture!=null && decision==null && approvals==2,
                    "No visible tracking session / "+LabNotices());
                if(wire!=null)await wire;
                var session=watchingPicture;
                await GuideWait(()=>AtTriangle(initial,image,160),"First position not drawn.");
                firstVerifiedMark=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Vision box "+session.Initial+" current "+session.Current+" in "+session.Size);
                var original=overlay;
                config.Endpoint="http://"+observer.LocalEndpoint+"/v1";
                if(id==601 || id==602 || id==603 || id==613) {
                    Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"track-"+L("zh","en")+".png"),1.5);
                    var swap=L("交换位置","Swap shapes");
                    Task speaking=null;
                    int before=session.Started;
                    long begin=labTimer.ElapsedMilliseconds;
                    if(id==602) {
                        var shot=await InspectLab("","","");
                        var step=new Step{Op="click",Id=One(shot,"button",swap).Id};
                        Require(AtTriangle(initial,image,160),"Triangle changed before the question.");
                        long audio=labTimer.ElapsedMilliseconds;
                        speaking=SayLab(run,query,follow);
                        await GuideWait(()=>run.Starts==2,"Missed the follow-up onset.");
                        begin=labTimer.ElapsedMilliseconds;
                        Require(begin-audio<labSpeech.SpeechEnd && run.Finals==1,"Swap started outside speech.");
                        await Task.Run(()=>Desktop.Execute(shot,step,false,CancellationToken.None));
                        Console.WriteLine("Swap invocation completed relative to speech end "+(labTimer.ElapsedMilliseconds-audio-labSpeech.SpeechEnd)+" ms");
                    } else await MutatePicture(swap);
                    await GuideWait(()=>watchingPicture==session && AtTriangle(initial,image,56),"Lost triangle on swap.",6000);
                    long lag=labTimer.ElapsedMilliseconds-begin;
                    Console.WriteLine("Swap to verified annotation "+lag+" ms");
                    Require(original==overlay && session.Current.Left<session.Initial.Left-image.W/3,
                        "The pointer did not follow to the other half.");
                    long asked=labTimer.ElapsedMilliseconds;
                    if(speaking!=null)await speaking;
                    else {before=session.Started;Dispatch(query);}
                    await GuideWait(()=>session.Answered>before && session.Answered>session.QuestionAfter,
                        "No reply from a fresh sample / "+LabNotices(),6500);
                    Require(watchingPicture==session && session.QuestionAfter>=before && session.Location.Text.Contains(L("向左","moved left")) &&
                        session.Answer.Text.Contains(L("已核对","fresh frame")) && !recent.Contains(query) && decision==null && job==null,
                        "Incorrect direction / "+LabNotices());
                    Console.WriteLine("Question answered at frame "+session.Answered+" after "+session.QuestionAfter);
                    Console.WriteLine("Fresh reply after submission "+(labTimer.ElapsedMilliseconds-(id==602?run.Final:asked))+" ms");
                    Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"moved-"+L("zh","en")+".png"),1.5);
                    if(id==602)Require(run.Finals==2 && live && voiceGeneration==1,"Listening was restarted.");
                    if(id==603) {
                        await GuideWait(()=>pictureRead!=null,"No native frame in flight.");
                        Dispatch(L("停止跟踪","Stop tracking"));
                    } else {
                        await MutatePicture(L("还原图形","Reset shapes"));
                        await GuideWait(()=>AtTriangle(initial,image,160),"Lost triangle after return.");
                        var done=Elements(feed).OfType<Button>().Single(b=>L("停止跟踪","Stop tracking").Equals(b.Content));
                        done.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                } else if(id==604) {
                    var cover=new Window {Width=80,Height=60,WindowStyle=WindowStyle.None,ShowActivated=false,
                        Topmost=true,ShowInTaskbar=false,Background=Brushes.DimGray};
                    try {
                        cover.Show();
                        Require(PlaceGuideLab(new WindowInteropHelper(cover).Handle,new IntPtr(-1),
                            initial.Left+image.X,initial.Top+image.Y,image.W,image.H,0x10),"Cannot cover canvas.");
                        await GuideWait(()=>watchingPicture==null,"Tracking survived occlusion.");
                    } finally {cover.Close();}
                } else if(id==609) {
                    await MutatePicture(L("连续交换","Cycle shapes"));
                    foreach(int center in new[]{56,160,56,160}) {
                        await GuideWait(()=>watchingPicture==session && original==overlay && AtTriangle(initial,image,center),
                            "Missed automatic shape change to "+center,6500);
                        Console.WriteLine("Verified cycle "+center+" at "+session.Time.ElapsedMilliseconds+" ms");
                    }
                    await GuideWait(()=>watchingPicture==null,"Tracking deadline missed.",33000);
                    Require(session.Time.ElapsedMilliseconds>=29800 && session.Time.ElapsedMilliseconds<31000,
                        "Unexpected retirement time / "+LabNotices());
                } else if(id==611) {
                    // Inject a speech baseline that saw a different page and
                    // returned before the next native picture sample.
                    var baseline=new Desktop.SpeechView(initial);
                    Require(baseline.StayedOn(session.SurfaceStamp),"Wrong speech baseline.");
                    baseline.Observe(new Desktop.SpeechView(new Shot { Surface="other test page" }));
                    baseline.Observe(new Desktop.SpeechView(initial));
                    var source=new TaskCompletionSource<Desktop.SpeechView>();
                    Dispatch(query,null,0,source.Task,new SpokenTurn { PictureId=session.Id });
                    Require(session.Question==null && watchingPicture==session,"Answered before the speech baseline.");
                    source.SetResult(baseline);
                    await GuideWait(()=>watchingPicture==null,"Observed page switch was ignored.");
                    Require(session.Answered==0,"Answered after a page switch.");
                } else if(id==612) {
                    await GuideWait(()=>pictureRead!=null,"No native read at menu open.");
                    Popup("Test");
                    Require(picker && watchingPicture==null && overlay==null && session.Life.IsCancellationRequested,
                        "Sampling continued under the menu.");
                    HidePicker();
                } else {
                    string action=id==605?"Change lab address":id==606?"Protect lab picture":
                        id==607?L("移除三角形","Remove triangle"):L("复制三角形","Duplicate triangle");
                    await MutatePicture(action);
                    if(id==605)labUrl+="#changed";
                    await GuideWait(()=>watchingPicture==null,"Unsafe tracking after "+action);
                }
                Require(watchingPicture==null && overlay==null && !original.IsVisible && decision==null && job==null &&
                    (id<=603 || id==609 || id==612 || id==613 || LabNotices().Contains(L("无法核实唯一目标","no longer unique"))),
                    "Missing stop indication / "+LabNotices());
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(900);
                Dispatch(query);
                await WaitLab();
                Require(watchingPicture==null && overlay==null && job==null && decision==null && !observer.Pending() &&
                    LabNotices().Contains(L("先指定","Name one picture object")),"Late visual reply or extra model call / "+LabNotices());
                await InspectLab("","","");
                Console.WriteLine("Samples started "+session.Started+", elapsed "+session.Time.ElapsedMilliseconds+" ms");
            } finally { Stop();observer.Stop(); }
        }
    }
}
