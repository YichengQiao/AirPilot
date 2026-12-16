using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal static class TestHost
    {
        [STAThread]
        public static int Main(string[] args)
        {
            Preferences.Isolated = true;
            if(args.Contains("--checks")) return Cockpit.CheckSequences();
            bool cn=args.Contains("--zh");
            var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
            int status=1;
            var window=new Cockpit(new Preferences { Chinese=cn }, true);
            window.Loaded+=async delegate {
                try {
                    await window.Exercise(cn,args.Contains("--steps"));
                    Console.WriteLine("PASS desktop workflow");
                    status=0;
                } catch(Exception e) { Console.WriteLine(e); }
                finally { window.Quit(); app.Shutdown(); }
            };
            app.Run(window);
            return status;
        }
    }
    internal sealed partial class Cockpit
    {
        string folder;
        static void Check(bool ok,string description)
        {
            if(!ok)throw new Exception("FAIL "+description);
            Console.WriteLine("OK "+description);
        }
        static async Task Until(Func<bool> condition)
        {
            for(int i=0;i<140;i++) { if(condition())return;await Task.Delay(50); }
            throw new TimeoutException("UI state timeout.");
        }
        async Task Snap(string name)
        {
            await Task.Delay(160);
            Ui.ToPng(frame,Path.Combine(folder,name+".png"),2);
            if(overlay!=null && overlay.IsVisible)
                Ui.ToPng(overlay,Path.Combine(folder,name+"-overlay.png"),1.25);
            else File.Delete(Path.Combine(folder,name+"-overlay.png"));
            if(target!=null && Desktop.Current(target)) {
                var shot=await Snapshot(target,true,CancellationToken.None);
                if(shot.Jpeg!=null)File.WriteAllBytes(Path.Combine(folder,name+"-app.jpg"),shot.Jpeg);
            }
        }
        static IEnumerable<DependencyObject> Visuals(DependencyObject obj)
        {
            if(obj==null)yield break;
            yield return obj;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                foreach(var child in Visuals(VisualTreeHelper.GetChild(obj,i)))yield return child;
        }
        void Accept()
        {
            ChooseAnswer(L("确认执行","Run once"));
        }
        void ChooseAnswer(string label)
        {
            var b=Visuals(feed).OfType<Button>().FirstOrDefault(btn=>btn.Content as string==label);
            Check(b!=null,"Review accessible · "+label);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        async Task SendExample(string text)
        {
            input.Text=text; send.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Until(()=>job==null || decision!=null);
            await Task.Delay(100);
        }
        internal async Task Exercise(bool cn,bool sequence)
        {
            folder=Path.GetFullPath(".build/shots-"+(cn?"zh":"en"));Directory.CreateDirectory(folder);
            await Snap("home");
            var config=new Settings(prefs,this);config.Show();
            await Task.Delay(220);
            Ui.ToPng((FrameworkElement)config.Content,Path.Combine(folder,"settings.png"),1.5);
            config.Close();
            Compact(true); await Snap("compact");Compact(false);
            using(var p=Process.Start(new ProcessStartInfo(Path.GetFullPath("out/AirPilot.exe"),"--practice "+(cn?"zh":"en")){UseShellExecute=false})) {
                try {
                    Target fixture=null;
                    for(int i=0;i<60 && fixture==null;i++) {
                        await Task.Delay(90);
                        fixture=await Task.Run(()=>Desktop.Windows().FirstOrDefault(t=>t.Pid==p.Id));
                    }
                    Check(fixture!=null,"Unique practice process");
                    Select(fixture);Activate();
                    if(sequence) {
                        await ExerciseSequence();
                        return;
                    }
                    string field=L("标题","Title");
                    string value=L("周五例会","Weekly review");
                    string request=L("在标题填入周五例会","Fill Title with Weekly review");
                    input.Text=request;
                    await Snap("ready");
                    Inspect(); await Until(()=>LiveUpdates>0); await Snap("inspect");HidePicker();
                    var snap=await Snapshot(target,true,CancellationToken.None);
                    Check(snap.Jpeg!=null && !snap.Sensitive,"Private image");
                    var action=Local.Parse(snap,request,null);
                    Check(action!=null && action.Text==value && Rules.Bound(snap,action).Name==field,"Local action");
                    await SendExample(request);
                    await Snap("preview");
                    Check(decision==null && overlay!=null,"Preview only");
                    var unchanged=await Snapshot(target,false,CancellationToken.None);
                    Check(Local.Find(unchanged,field,true).Value=="","No write");
                    SelectMode("background"); await SendExample(request);
                    Check(decision!=null,"Pending review");
                    await Snap("review");
                    Stop(); await Until(()=>job==null);
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),field,true).Value=="","Declined write");
                    await SendExample(request); Accept();
                    await Until(()=>job==null);
                    await Snap("result");
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),field,true).Value==value,"Verified exact text");
                    await SendExample(L("改成周一早会","Change to Monday sync"));
                    Check(decision!=null,"Contextual follow-up");Accept();await Until(()=>job==null);
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),field,true).Value==L("周一早会","Monday sync"),"Follow-up targets same field");
                    await SendExample(L("在备注填入明天上午十点","Fill Notes with Meet at ten"));
                    Accept();await Until(()=>job==null);
                    Check(Local.Find(await Snapshot(target,false,CancellationToken.None),L("备注","Notes"),true).Value==L("明天上午十点","Meet at ten"),"Notes written");
                    await Snap("notes");
                    SelectMode("guide");
                    await SendExample(L("点击保存","Click Save"));
                    Check(decision==null && overlay!=null,"Guidance only");
                    await Snap("guide");
                    Check(!(await Snapshot(target,false,CancellationToken.None)).Nodes.Any(n=>n.Name.Contains("·  1")),"Guide did not click");
                    SelectMode("background"); await SendExample(L("点击保存","Click Save"));
                    await Snap("approve-save");
                    Accept();await Until(()=>job==null);
                    await Snap("saved");
                    Check((await Snapshot(target,false,CancellationToken.None)).Nodes.Any(n=>n.Name.Contains("·  1")),"Exactly one save");
                    Favorite();History();await Snap("history");HidePicker();
                } finally {
                    if(!p.HasExited){p.CloseMainWindow();p.WaitForExit(2500);}
                }
            }
            Check(!Desktop.Current(target),"Closed window invalidated");
        }
    }
}
