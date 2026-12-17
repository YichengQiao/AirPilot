using System;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using System.Text.RegularExpressions;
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
        // A protected sibling suppresses the entire screenshot. A local watch
        // only uses one explicitly named field that passed Walk's checks.
        static Node WatchedField(Shot scene,string name)
        {
            if (string.IsNullOrWhiteSpace(name))return null;
            var matches=scene.Nodes.Where(n=>n.Enabled && (n.Role=="field" || n.Editable) &&
                n.ValueHash!=null && !string.IsNullOrEmpty(n.RuntimeKey) &&
                (n.Name.Equals(name,StringComparison.OrdinalIgnoreCase) || "#"+n.Id==name)).ToList();
            if(matches.Count!=1 || matches[0].ValueClipped ||
                Rules.Restricted(new Step{Op="set"},matches[0]))return null;
            return matches[0];
        }
        // A bounded, read-only watch runs locally even when a planner is configured.
        // The field must remain the same UIA element in the same window and tab.
        void ReportFieldChange(Shot scene,Node field)
        {
            string message=field.Name+"  →  "+(field.Value.Length==0?L("已清空","Empty"):field.Value);
            Mark(scene,new Step{ Op="highlight",Id=field.Id },message,5000);
            Reply(message);
        }
        internal async Task<bool> WatchField(Shot first,string request,CancellationToken token,Desktop.SpeechView onset=null)
        {
            var match=Regex.Match(request.Trim().TrimEnd('。','.','!','！'),
                @"^(?:等(?<field>.{1,60}?)变化后[，, ]*(?:告诉我|读出)(?:新值|内容|新\k<field>)|"+
                @"(?:(?:watch|wait for) (?:the )?(?<field>.{1,60}?) to change(?: and (?:read|tell me) (?:the )?new (?:value|\k<field>))?|"+
                @"after (?:the )?(?<field>.{1,60}?) changes,? (?:read|tell me) (?:the )?new (?:value|\k<field>)))$",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
            if(!match.Success)return false;
            string name=match.Groups["field"].Value.Trim();
            var before=WatchedField(first,name);
            if(before==null || string.IsNullOrEmpty(first.Surface)) {
                Notice(L("请选择一个可读且不受保护的字段。","Choose a single unprotected field."),true);return true;
            }
            var changedScene=await WaitForField(first,before,null,token,onset,name);
            if(changedScene!=null)ReportFieldChange(changedScene,WatchedField(changedScene,name));
            return true;
        }

        async Task WatchCopy(Shot first,WatchRequest request,string actionMode,CancellationToken token,
            Desktop.SpeechView onset)
        {
            var source=request==null?null:WatchedField(first,request.Source);
            var dest=request==null?null:WatchedField(first,request.Destination);
            if(source==null || dest==null || source.RuntimeKey==dest.RuntimeKey ||
                string.IsNullOrEmpty(first.Surface) || !Desktop.CompleteControlTree(first) ||
                !Desktop.TransferField(first,source,true,true) || !Desktop.TransferField(first,dest,false)) {
                Notice(L("请在同一窗口指定一个可读来源和一个可写目标。例如「等代号变化后，把新值填入备注」。",
                    "Name one readable source and one editable destination in this window. Try “When Code changes, put the new value in Notes”."),true);
                return;
            }
            if(onset!=null && !onset.Unchanged(first,new Step {Op="set",Id=dest.Id})) {
                Notice(L("说话期间目标字段已变化，请重新核对。","A target field changed during speech. Please review it again."),true);
                return;
            }
            var next=await WaitForField(first,source,dest,token,onset,source.Name);
            if(next==null)return;
            token.ThrowIfCancellationRequested();
            var field=WatchedField(next,source.Name);
            var targetField=WatchedField(next,dest.Name);
            if(!Desktop.TransferField(next,field,true) || !Desktop.TransferField(next,targetField,false)) {
                Notice(L("新值为空或字段不可用，未写入。","The new value is empty or unavailable. Nothing copied."),true);
                return;
            }
            if(field.ValueHash==targetField.ValueHash) {
                Notice(L("目标已是新值，无需写入。","The destination already has the new value."));return;
            }
            await ReviewTransfer(next,field,next,targetField,TransferKind.Replace,actionMode,token,true);
        }

        partial void OnWatchSample(bool registered,bool notified);
        Border WatchCard(Node source,Node dest,CancellationToken token,out Action<double> update)
        {
            var body=new StackPanel();
            var clock=Ui.Txt("",13,Ui.Mint,true);
            body.Children.Add(Ui.LineUp(Ui.Icon("\uE9D9",15,Ui.Mint).Margin(0,0,8,0),clock,
                Ui.Txt(L("正在观察 · 仅限本机","Watching locally"),13,Ui.Soft,true)));
            body.Children.Add(Ui.Wrap(source.Name+(dest==null?"":"   →   "+dest.Name),16,Ui.Ink).Margin(0,8,0,9));
            var scale=new ScaleTransform(1,1);
            var bar=Ui.Box(null,Ui.Mint,2);
            bar.RenderTransform=scale;
            var track=Ui.Box(bar,Ui.Line,2);
            track.Height=4;
            body.Children.Add(track);
            var cancel=Ui.Btn(L("停止等待","Stop waiting"),delegate {
                if(job!=null && job.Token==token && !token.IsCancellationRequested)CancelTask();
            },Ui.Line,Ui.Ink,30,10);
            var action=dest==null?L("变化后显示新值","Show the next value"):
                mode=="background"?L("变化后先请你确认","Review before writing"):
                L("变化后只显示预览","Preview the next change");
            body.Children.Add(Ui.LineUp(null,cancel,Ui.Wrap(action,12,Ui.Soft).Margin(0,0,9,0)).Margin(0,12,0,0));
            var card=Ui.Box(body,Ui.Panel,12,Ui.Line);
            card.Padding=new Thickness(14,12,14,12);
            update=elapsed=>{
                double left=Math.Max(0,30-elapsed);
                scale.ScaleX=left/30;
                clock.Text=Math.Ceiling(left)+L(" 秒"," s");
            };
            update(0);
            feed.Children.Add(card.Margin(0,5,0,3));
            Bottom();
            return card;
        }
        async Task<Shot> WaitForField(Shot first,Node before,Node dest,CancellationToken token,
            Desktop.SpeechView onset,string lookup)
        {
            // An editable source can publish a new value on every keystroke.
            // Require two matching reads spanning a quiet interval before
            // proposing a replacement. A read-only status updates immediately.
            const int settle=450;
            bool typing=dest!=null && before.Editable,changedAtStart=false;
            string candidate=null;
            long since=0;
            if(onset!=null) {
                bool changed,restored;
                if(!onset.SameWindow(first) || !onset.Known(before,out changed,out restored)) {
                    Notice(L("观察目标已变化，已停止。","Watched target changed. Stopped."),true);return null;
                }
                if(changed) {
                    token.ThrowIfCancellationRequested();
                    if(restored) {
                        string message=before.Name+L(" 在说话期间有变化，现已恢复原值。",
                            " changed during speech and returned to its original value.");
                        Mark(first,new Step{ Op="highlight",Id=before.Id },message,5000);
                        Reply(message);
                        return null;
                    }
                    if(!typing)return first;
                    changedAtStart=true;
                    candidate=before.ValueHash;
                }
            }
            status.Text=L("正在等待变化 · 最多 30 秒","Watching for a change · up to 30s");
            var timer=System.Diagnostics.Stopwatch.StartNew();
            var step=dest==null?null:new Step { Op="set",Id=dest.Id };
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            using(var wake=Desktop.WatchChanges(first,before,deadline.Token)) {
                deadline.CancelAfter(30000);
                Action<double> update;
                var card=WatchCard(before,dest,token,out update);
                try {
                    while(timer.Elapsed.TotalSeconds<30) {
                        int delay=candidate==null?350:(int)Math.Max(1,Math.Min(350,settle-(timer.ElapsedMilliseconds-since)));
                        bool notified=await wake.Wait(delay,deadline.Token);
                        update(timer.Elapsed.TotalSeconds);
                        OnWatchSample(wake.Registered,notified);
                        var next=await Snapshot(first.Target,false,deadline.Token);
                        deadline.Token.ThrowIfCancellationRequested();
                        var field=WatchedField(next,lookup);
                        if(first.Surface!=next.Surface || !Rules.SameControl(before,field) ||
                            (dest!=null && (!Desktop.CompleteControlTree(next) || !Rules.StillBound(first,next,step) ||
                            !Rules.SameControl(dest,WatchedField(next,dest.Name))))) {
                            Notice(L("观察目标已变化，已停止。","Watched target changed. Stopped."),true);return null;
                        }
                        bool updated=field.ValueHash!=before.ValueHash;
                        if(changedAtStart) {
                            bool restored;
                            if(!onset.Known(field,out updated,out restored) || !updated || restored) {
                                Notice(L("来源已恢复或无法核实，未写入。","Source reverted or could not be verified. Nothing copied."),true);
                                return null;
                            }
                        }
                        if(!updated) { candidate=null; continue; }
                        if(!typing)return next;
                        if(candidate!=field.ValueHash) {
                            candidate=field.ValueHash;
                            since=timer.ElapsedMilliseconds;
                            continue;
                        }
                        if(timer.ElapsedMilliseconds-since>=settle)return next;
                    }
                } catch(OperationCanceledException) {
                    token.ThrowIfCancellationRequested();
                } finally { feed.Children.Remove(card); }
            }
            Notice(L("30 秒内没有检测到变化。","No change detected in 30 seconds."));
            return null;
        }
        // Buttons capture a shot, including its physical desktop origin.
        // Moving a window can leave all relative coordinates and pixels unchanged.
        internal static bool SamePreview(Shot last, Shot scene)
        {
            if (last==null || !Rules.StillBound(last,scene,new Step())) return false;
            if (last.Jpeg==null || scene.Jpeg==null) return last.Jpeg==scene.Jpeg;
            if (last.Jpeg.Length!=scene.Jpeg.Length) return false;
            for (int i=0; i<last.Jpeg.Length; i++)
                if (last.Jpeg[i]!=scene.Jpeg[i]) return false;
            return true;
        }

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
            Shot last=null; int delay=220;
            LiveUpdates=0;
            try {
                while(!stop.IsCancellationRequested && observed==target && picker && IsVisible) {
                    var scene=await Snapshot(observed,true,stop);
                    stop.ThrowIfCancellationRequested();
                    var origin=scene.Target;
                    targetName.Text=origin.Title;
                    if (!SamePreview(last,scene)) {
                        LiveUpdates++; delay=240;
                        last=scene;
                        if(scene.Jpeg!=null) {
                            using(var ms=new MemoryStream(scene.Jpeg)) {
                                var bitmap=new BitmapImage();
                                bitmap.BeginInit();bitmap.CacheOption=BitmapCacheOption.OnLoad;
                                bitmap.StreamSource=ms;bitmap.DecodePixelWidth=650;bitmap.EndInit();
                                bitmap.Freeze();image.Source=bitmap;
                            }
                        } else image.Source=null;
                        info.Text=scene.Sensitive?L("已隐藏画面 · 保护区域","Image withheld · protected content"):
                            scene.Jpeg==null?L("画面为空。请还原窗口或使用下方控件。","Blank image. Restore the window or use the controls below."):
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
