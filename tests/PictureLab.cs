using System;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal int visionPort;
        bool visionRun;
        string LabNotices()
        {
            return string.Join(" / ",Elements(feed).OfType<TextBlock>().Select(b=>b.Text));
        }

        async Task LabConsent(string yes,bool cancel=false)
        {
            feed.UpdateLayout();
            var old=decision;
            var buttons=Elements(feed).OfType<Button>().ToList();
            Require(old!=null && buttons.Count(b=>b.Content as string==yes)==1,"Missing "+yes+" / "+LabNotices());
            var label=cancel?L("取消","Cancel"):yes;
            var button=buttons.Single(b=>b.Content as string==label);
            if(!cancel && yes==L("允许本次","Allow once") && !button.IsEnabled) {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(old==decision && !old.Task.IsCompleted,"Double click could share the image.");
            }
            for(int i=0;i<150 && !button.IsEnabled;i++)await Task.Delay(20);
            Require(button.IsEnabled,"Preview never became ready.");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(cancel)cancellations++;else approvals++;
            await WaitLab(old);
            Require(old.Task.IsCompleted && await old.Task==!cancel,"Unexpected consent result.");
        }

        void CheckLabPixels(Node image)
        {
            feed.UpdateLayout();
            var preview=Elements(feed).OfType<Image>().SingleOrDefault(i=>i.Name=="SharedPicturePreview");
            Require(preview!=null,"No image preview / "+LabNotices());
            var source=new FormatConvertedBitmap((BitmapSource)preview.Source,PixelFormats.Bgra32,null,0);
            Require(source.PixelWidth==image.W && source.PixelHeight==image.H,"Incorrect preview dimensions.");
            var blue=new byte[4];var green=new byte[4];
            source.CopyPixels(new Int32Rect(image.W*50/220,image.H*70/140,1,1),blue,4,0);
            source.CopyPixels(new Int32Rect(image.W*160/220,image.H*80/140,1,1),green,4,0);
            Require(blue[0]>190 && blue[2]<100 && green[1]>100 && green[0]<40 && green[2]<40,
                "Expected only the fixture canvas, with blue and green centers.");
        }

        async Task CheckLabTriangle(Shot shot,Node image)
        {
            for(int i=0;i<40 && overlay!=null;i++) {
                await Task.Delay(30);
                if(overlay==null || !overlay.IsVisible)continue;
                var group=VisualTreeHelper.GetDrawing(overlay);
                if(group==null)continue;
                foreach(var shape in Shapes(group).Where(d=>d.Pen!=null && d.Geometry is RectangleGeometry)) {
                    var r=shape.Geometry.Bounds;
                    var p=overlay.PointToScreen(r.TopLeft);var q=overlay.PointToScreen(r.BottomRight);
                    var box=new Rect((p.X-shot.Left-image.X)*220/image.W,(p.Y-shot.Top-image.Y)*140/image.H,
                        (q.X-p.X)*220/image.W,(q.Y-p.Y)*140/image.H);
                    if(box.Contains(160,80) && !box.Contains(50,70) && box.Left>=90 && box.Right<=220 &&
                        box.Top>=0 && box.Bottom<=140 && box.Width>=50 && box.Height>=50) {
                        Console.WriteLine("Screen mark on 220 x 140 canvas: "+box);return;
                    }
                }
            }
            throw new Exception("Missing or misplaced triangle highlight / "+LabNotices());
        }

        async Task PictureLab(Shot initial,bool safety)
        {
            var shot=await Snapshot(target,true,CancellationToken.None);
            Require(SameFixture(shot) && shot.Sensitive && shot.Jpeg==null,"Full window image must remain unavailable.");
            var image=One(shot,"image",L("图形","Shapes"));
            var choices=await Task.Run(()=>Desktop.ArtworkChoices(shot,CancellationToken.None));
            Require(choices.Count==1 && choices[0]==image,"Expected a single verified image.");
            using(var trap=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp)) {
                trap.Bind(new IPEndPoint(IPAddress.Loopback,0));trap.Listen(1);
                prefs.Provider="compatible";
                prefs.Profiles[prefs.Provider]=new ModelConfig{Provider="compatible",Model="airpilot-vision",SendImage=true,
                    Endpoint="http://"+(safety?trap.LocalEndPoint.ToString():"127.0.0.1:"+visionPort)+"/v1"};
                var request=L("圈出绿色三角形","Circle the green triangle");
                var first=L("预览图片","Preview picture");var second=L("允许本次","Allow once");
                labTimer.Start();
                Dispatch(request);await WaitLab();
                firstReview=labTimer.ElapsedMilliseconds;
                Require(!Elements(feed).OfType<Image>().Any(i=>i.Name=="SharedPicturePreview"),"Preview before consent.");
                if(safety) {
                    await LabConsent(first,true);
                    Require(job==null && overlay==null,"Mark after cancel.");
                    Dispatch(request);await WaitLab();await LabConsent(first);
                    CheckLabPixels(image);
                    await LabConsent(second,true);
                    Require(job==null && overlay==null,"Action after cancel.");
                    Dispatch(request);await WaitLab();await LabConsent(first);
                    CheckLabPixels(image);
                    await MutatePicture("Change lab address");
                    string original=labUrl;
                    labUrl+="#changed";
                    var routed=await InspectLab("","","");
                    Require(routed.Surface!=shot.Surface && One(routed,"image",image.Name).RuntimeKey==image.RuntimeKey &&
                        routed.Nodes.Single(n=>n.Role=="document").RuntimeKey==shot.Nodes.Single(n=>n.Role=="document").RuntimeKey &&
                        !Rules.StillBound(shot,routed,new Step { Id=One(shot,"field",L("标题","Title")).Id }),
                        "In-page navigation kept a stale approval or replaced the fixture.");
                    await LabConsent(second);
                    Require(job==null && overlay==null && LabNotices().Contains("The picture changed"),
                        "Address changed but the preview was still authorized / "+LabNotices());
                    await MutatePicture("Change lab address");
                    labUrl=original;
                    await InspectLab("","","");
                    Dispatch(request);await WaitLab();
                }
                await LabConsent(first);
                CheckLabPixels(image);
                if(safety) {
                    await MutatePicture("Change lab picture");
                    await LabConsent(second);
                    Require(job==null && overlay==null && LabNotices().Contains(L("预览图片已变化","The preview changed")),
                        "Pixel change was not detected / "+LabNotices());
                    await MutatePicture("Protect lab picture");
                    Dispatch(request);await WaitLab();
                    Require(job==null && decision==null && LabNotices().Contains(L("未能核实","No picture could be isolated")),
                        "Protected input did not block the image / "+LabNotices());
                    Require(!trap.Poll(0,System.Net.Sockets.SelectMode.SelectRead),"Unexpected model connection.");
                } else {
                    await LabConsent(second);
                    await CheckLabTriangle(shot,image);
                }
                var last=await Snapshot(target,true,CancellationToken.None);
                Require(SameFixture(last) && last.Sensitive && last.Jpeg==null,"Unexpected full capture.");
            }
        }

        async Task MutatePicture(string name)
        {
            var shot=await InspectLab("","","");
            var step=new Step{Op="click",Id=One(shot,"button",name).Id};
            await Task.Run(()=>Desktop.Execute(shot,step,false,CancellationToken.None));
            await Task.Delay(300);
        }
    }
}
