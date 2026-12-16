using System;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        CancellationTokenSource inspection;
        internal int LiveUpdates {get;private set;}
        internal void StopInspect()
        {
            if (inspection!=null) {inspection.Cancel();inspection=null;}
        }
        internal async void Inspect()
        {
            if (job!=null || recording) return;
            if (inspection!=null) {HidePicker();return;}
            if (target==null) {Choose();return;}
            var observed=target;
            Popup(L("窗口实况 · 仅本机","Live window · local only"));
            var source=new CancellationTokenSource();
            inspection=source;
            var stop=source.Token;
            var image=new Image { Stretch=Stretch.Uniform, MaxHeight=135, SnapsToDevicePixels=true };
            var info=Ui.Txt(L("正在读取…","Reading…"),12,Ui.Muted);
            var items=new StackPanel();
            pop.Children.Add(Ui.Box(image,"#0E101A",8).Margin(0,0,0,6));
            pop.Children.Add(info.Margin(1,1,0,6));pop.Children.Add(items);
            string last=null; int delay=220;
            LiveUpdates=0;
            try {
                while(!stop.IsCancellationRequested && observed==target && picker && IsVisible) {
                    var scene=await Snapshot(observed,true,stop);
                    stop.ThrowIfCancellationRequested();
                    var origin=scene.Target;
                    targetName.Text=origin.Title;
                    var fingerprint = string.Join(";", scene.Nodes.Select(n=>n.Id+"|"+n.Role+"|"+n.Name+"|"+n.Value+"|"+n.X+"|"+n.Y));
                    if(scene.Jpeg!=null) {
                        using(var sha=SHA256.Create()) fingerprint+=Convert.ToBase64String(sha.ComputeHash(scene.Jpeg));
                    }
                    if (last!=fingerprint) {
                        LiveUpdates++; delay=240;
                        last=fingerprint;
                        if(scene.Jpeg!=null) {
                            using(var ms=new MemoryStream(scene.Jpeg)) {
                                var bitmap=new BitmapImage();
                                bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                                bitmap.StreamSource=ms;bitmap.DecodePixelWidth=650;bitmap.EndInit();
                                bitmap.Freeze();image.Source=bitmap;
                            }
                        } else image.Source=null;
                        info.Text=scene.Sensitive?L("已隐藏画面 · 保护区域","Image withheld · protected content"):
                            L("选择控件可在窗口上定位","Select a control to point to it")+"   ·   "+scene.Width+" × "+scene.Height;
                        var nodes=scene.Nodes.Where(n=>n.Enabled && n.Name.Length>0 && n.Role!="image")
                            .OrderBy(n=>n.Editable?0:n.Role=="button"?1:2).Take(60).ToList();
                        items.Children.Clear();
                        foreach(var item in nodes) {
                            var candidate=item;
                            var b=Ui.Btn(Ui.LineUp(Ui.Txt("#"+candidate.Id,12,Ui.Violet,true).Margin(0,0,12,0),
                                Ui.Txt(candidate.Role,11,Ui.Muted).Margin(5,0,1,0),Ui.Txt(candidate.Name)),delegate {
                                    Mark(scene,new Step{ Op="point",Id=candidate.Id },candidate.Name,3500);
                                }, Ui.Panel,Ui.Ink,32,10,candidate.Name);
                            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                            items.Children.Add(b.Margin(0,1,0,2));
                        }
                    } else delay=Math.Min(1300,delay+180);
                    await Task.Delay(delay,stop);
                }
            } catch(OperationCanceledException) {}
            catch(Exception ex) { if(!stop.IsCancellationRequested){image.Source=null;items.Children.Clear();info.Text=ex.Message;} }
            finally { if(inspection==source)inspection=null; source.Dispose(); }
        }
    }
}
