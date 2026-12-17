using System;
using System.IO;
using System.Linq;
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
        FrameworkElement LocalPreview(byte[] bytes)
        {
            using(var stream=new MemoryStream(bytes,false)) {
                var image=new BitmapImage();
                image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                image.StreamSource=stream;image.EndInit();image.Freeze();
                var picture=new Image { Name="SharedPicturePreview", Source=image, Stretch=Stretch.Uniform, MaxHeight=140,
                    HorizontalAlignment=HorizontalAlignment.Center };
                var pane=new ScrollViewer { MaxHeight=160, Content=picture, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                    VerticalScrollBarVisibility=ScrollBarVisibility.Disabled };
                var container=new StackPanel();
                var size=new CheckBox{ Content=L("查看原图","Inspect at full size")+"  ·  "+image.PixelWidth+" × "+image.PixelHeight,
                    Foreground=Ui.B(Ui.Soft),Margin=new Thickness(0,4,0,0) };
                size.Click+=delegate {
                    bool full=size.IsChecked==true;
                    pane.HorizontalScrollBarVisibility=pane.VerticalScrollBarVisibility=full?ScrollBarVisibility.Auto:ScrollBarVisibility.Disabled;
                    picture.MaxHeight=full?double.PositiveInfinity:140;
                    picture.Width=full?image.PixelWidth:double.NaN;
                    picture.Height=full?image.PixelHeight:double.NaN;
                };
                container.Children.Add(pane);container.Children.Add(size);
                return container;
            }
        }

        // A hung provider must not hold the request open after Stop. A late
        // read may only dispose its resources. It cannot trigger a model call.
        Task pictureRead;
        async Task<T> ReadPicture<T>(Func<CancellationToken,T> read,CancellationToken stop,int timeout=8000)
        {
            if(pictureRead!=null && !pictureRead.IsCompleted)
                throw new InvalidOperationException(L("前一次读取尚未结束。","The previous read is still finishing."));
            using(var bounded=CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                var token=bounded.Token;
                bounded.CancelAfter(timeout);
                var work=Task.Run(()=>read(token),token);
                pictureRead=work;
                try {
                    if(await Task.WhenAny(work,Task.Delay(Timeout.Infinite,token))!=work || token.IsCancellationRequested) {
                        ObserveLateRead(work);
                        stop.ThrowIfCancellationRequested();
                        throw new TimeoutException(L("读取图片超时。","Picture capture timed out."));
                    }
                    var value=await work;
                    stop.ThrowIfCancellationRequested();
                    return value;
                } finally {
                    bounded.Cancel();
                    if(work.IsCompleted && pictureRead==work)pictureRead=null;
                }
            }
        }
        async void ObserveLateRead(Task work)
        {
            try { await work; } catch(Exception) {}
            finally { if(pictureRead==work)pictureRead=null; }
        }

        // Explicit, task-local authorization for a single image. The normal
        // protected window and its controls never enter the model request.
        internal static bool PictureMode(Shot frame,ModelConfig config,string request,string mode)
        {
            if(!frame.Sensitive || frame.Target==null || frame.Target.Name!="msedge" || !config.SendImage ||
                config.Provider!="compatible" || config.Model!="airpilot-vision")return false;
            var endpoint=Planner.Destination(config);
            return (endpoint.Host=="127.0.0.1" || endpoint.Host=="[::1]") &&
                Planner.UseGrounding(config,endpoint,request,mode);
        }
        async Task PictureGuide(Shot frame,ModelConfig config,string request,string mode,CancellationToken stop,
            VisualRequest follow=null)
        {
            if(!PictureMode(frame,config,request,mode))return;
            string destination=Planner.Destination(config).GetLeftPart(UriPartial.Authority);
            status.Text=L("正在检查图片来源…","Checking the image source…");
            var choices=await ReadPicture(t=>Desktop.ArtworkChoices(frame,t),stop);
            stop.ThrowIfCancellationRequested();
            if(choices.Count==0) {
                Notice(L("此页面未能核实可单独读取的图片。已保留整窗保护，未发送。",
                    "No picture could be isolated safely. The window stays protected. Nothing sent."),true);
                return;
            }
            var image=choices.Count==1?choices[0]:await TransferChoice(
                L("请选择一张网页图片","Choose one page image"),choices,
                n=>n.Name+"  ·  "+n.W+" × "+n.H,n=>"Picture "+n.Id,stop);
            if(image==null)return;
            string label=image.Name+"  ·  "+image.W+" × "+image.H;
            MakeRoom(frame,image);
            Mark(frame,new Step{ Op="highlight",Id=image.Id },label,60000);
            try {
                status.Text=L("核对所选图片区域","Review the selected picture");
                if(!await Ask(L("允许本机临时截取此窗口并裁剪图片？","Allow temporary window capture to crop this picture?"),
                    (follow!=null?L("会在内存中反复截取所选窗口，裁剪框内图片。首次定位后在本机跟踪 30 秒，可随时停止。发送前请核对图片。",
                    "AirPilot will capture this window repeatedly in memory and crop the outlined picture. Tracking runs locally for 30 seconds after locating the object. You can stop at any time."):
                    L("本次标注会在内存中多次截取所选窗口以核对变化。只保留框内图片，发送前请再次确认。",
                    "This task will capture the selected window in memory to check for changes. Only the crop is kept. Review before sharing."))+
                    "\n"+WindowScope(frame.Target)+"\n"+label,
                    L("预览图片","Preview picture"),stop)) {
                    Notice(L("未读取图片。","No picture read."));return;
                }
            } finally { Unmark(); }
            var preview=await ReadPicture(t=>Desktop.ReadArtwork(frame,image,t),stop);
            stop.ThrowIfCancellationRequested();
            status.Text=L("检查图片后再允许本机模型访问","Check the preview before sharing");
            if(!await Ask(L("仅向本机模型发送这张图片和指令？","Share this picture and request locally?"),
                destination+"  ·  "+config.Model+"\n"+request+(follow==null?"":
                L("\n只发送这一次。后续画面仅在本机比对。","\nOnly this frame is shared. Later frames are compared on device.")),
                L("允许本次","Allow once"),stop,null,preview)) {
                Notice(L("已取消，未发送。","Canceled before sharing."));return;
            }
            var verified=await ReadPicture(t=>Desktop.ReadArtwork(frame,image,t),stop);
            stop.ThrowIfCancellationRequested();
            if(!preview.SequenceEqual(verified)) {
                Notice(L("预览图片已变化，未发送。","The preview changed. Nothing sent."),true);return;
            }
            status.Text=L("正在定位图片中的目标…","Locating the target in the picture…");
            var portion=new Shot{Width=image.W,Height=image.H,Jpeg=preview};
            var proposal=await Task.Run(()=>Planner.NextAsync(config,portion,request,"",mode,null,stop),stop);
            stop.ThrowIfCancellationRequested();
            if(proposal.Op!="highlight" || proposal.Id!=0 || proposal.X<0 || proposal.Y<0 ||
                proposal.X2>=image.W || proposal.Y2>=image.H || proposal.X2<=proposal.X || proposal.Y2<=proposal.Y)
                throw new InvalidOperationException("Invalid image annotation.");
            if(follow!=null) {
                await StartPicture(frame,image,preview,proposal,follow.Label,stop);
                return;
            }
            var latest=await ReadPicture(t=>Desktop.ReadArtwork(frame,image,t),stop);
            stop.ThrowIfCancellationRequested();
            if(!preview.SequenceEqual(latest)) {
                Notice(L("图片已变化，请重新标注。","The picture changed. Request another annotation."),true);return;
            }
            var mark=new Step{ Op="highlight", X=image.X+proposal.X, Y=image.Y+proposal.Y,
                X2=image.X+proposal.X2,Y2=image.Y+proposal.Y2 };
            Mark(frame,mark,request,8500);
            Notice(L("已标注图片，未点击。","Picture marked. No click sent."));
        }
    }
}
