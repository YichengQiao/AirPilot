using System;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AirPilot;

// No desktop enumeration, global input, saved screenshots or API credentials.
// Child windows are disposable. The coordinator uses only their main handles.
class ModelVision
{
    const string FixtureTitle = "AirPilot visual practice";

    // Reversing the two colors leaves all text, control names and bounds unchanged.
    static int Tiles(bool reverse)
    {
        var app = new Application();
        var row = new UniformGrid { Columns = 2, Margin = new Thickness(12) };
        var window = new Window { Width = 540, Height = 300, Title = FixtureTitle,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = Brushes.White,
            ResizeMode = ResizeMode.NoResize, Content = row, ShowActivated = false };
        for (int i=0; i<2; i++)
        {
            bool red = reverse ? i==1 : i==0;
            var button = new Button { Background = red ? Brushes.Red : Brushes.Blue,
                Margin = new Thickness(12), BorderThickness = new Thickness(0), Focusable = false };
            AutomationProperties.SetName(button, "Tile " + (i+1));
            button.Click += delegate {
                AutomationProperties.SetName(button, red ? "Correct" : "Incorrect");
                button.Content = red ? "Correct" : "Incorrect";
            };
            row.Children.Add(button);
        }
        return app.Run(window);
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static Target Bind(Process child, string expected)
    {
        for (int i=0; i<50; i++)
        {
            child.Refresh();
            Check(!child.HasExited, "Practice child exited.");
            if (child.MainWindowHandle != IntPtr.Zero && child.MainWindowTitle == expected)
                return new Target { Name=child.ProcessName, Handle=child.MainWindowHandle.ToInt64(),
                    Born=child.StartTime.ToUniversalTime().Ticks, Pid=child.Id, Title=expected };
            Thread.Sleep(100);
        }
        throw new InvalidOperationException("Could not bind the expected practice child.");
    }

    static bool Run(ModelConfig config, string variant)
    {
        bool tiles=variant.StartsWith("tiles");
        bool zh=variant=="zh";
        string args=tiles ? "--"+variant : "--practice "+variant;
        string title=tiles ? FixtureTitle : "AirPilot  /  "+(zh ? "练习便笺" : "Practice note");
        string name=tiles ? (variant=="tiles2" ? "Tile 2" : "Tile 1") : (zh ? "保存" : "Save");
        string request=tiles ? "Highlight the red square." :
            zh ? "点击紫色按钮。请返回 click 操作和控件 id。" : "Click the purple button. Return click with its control id.";
        var timer=Stopwatch.StartNew();
        using (var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(90)))
        using (var child=Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,args)
            { UseShellExecute=false, CreateNoWindow=true }))
        {
            try
            {
                var token=deadline.Token;
                Target target=Bind(child,title);
                Thread.Sleep(350);
                var before=Desktop.Capture(target,true,token);
                Check(before.Target.Title==title && !before.Sensitive && before.Jpeg!=null && !child.HasExited,
                    "Missing or protected practice image.");
                var node=before.Nodes.Single(n=>n.Role=="button" && n.Enabled && n.Name==name);
                Console.Write("{0} {1}x{2} ({3} bytes), expected #{4} at [{5},{6},{7},{8}] · ",
                    variant,before.Width,before.Height,before.Jpeg.Length,node.Id,node.X,node.Y,node.W,node.H);
                // Give the localization pass pixels only. Keep UIA as an independent oracle.
                var view=tiles ? new Shot { Width=before.Width, Height=before.Height, Jpeg=before.Jpeg } : before;
                var watch=Stopwatch.StartNew();
                var step=Planner.NextAsync(config,view,request,"",tiles ? "guide" : "background",null,token)
                    .GetAwaiter().GetResult();
                Console.Write("{0} #{1} ({2},{3}) {4} ms · ",step.Op,step.Id,step.X,step.Y,watch.ElapsedMilliseconds);
                if (tiles)
                {
                    Console.Write("to ({0},{1}) · ",step.X2,step.Y2);
                    int x=(step.X+step.X2)/2, y=(step.Y+step.Y2)/2;
                    Check(step.Op=="highlight" && step.Id==0 && x>=node.X && x<node.X+node.W &&
                        y>=node.Y && y<node.Y+node.H, "Missed the red square.");
                    Console.WriteLine("image-only localization passed");
                    return true;
                }
                Check(step.Op=="click" && step.Id==node.Id && !child.HasExited && Desktop.Current(target),
                    "Unexpected action. No input was sent.");
                Rules.Validate(before,step);
                Desktop.Execute(before,step,false,token);
                // InvokePattern can return before the click handler. Poll fresh frames and never replay.
                for (int i=0; i<12; i++)
                {
                    Thread.Sleep(100);
                    var after=Desktop.Capture(target,true,token);
                    if (after.Nodes.Any(n=>n.Name==(zh ? "已保存到本窗口" : "Saved in this window")+"  ·  1"))
                    {
                        Check(after.Jpeg!=null && !after.Jpeg.SequenceEqual(before.Jpeg) &&
                            after.Nodes.Count(n=>n.Editable && n.Value=="")==2, "Unexpected practice state.");
                        Console.WriteLine("one in-memory save verified, {0} ms total",timer.ElapsedMilliseconds);
                        return true;
                    }
                }
                throw new InvalidOperationException("Missing save readback.");
            }
            catch (Exception e) { Console.WriteLine("FAIL "+e.Message); return false; }
            finally
            {
                if (!child.HasExited)
                {
                    child.CloseMainWindow();
                    if (!child.WaitForExit(2000)) { child.Kill(); child.WaitForExit(); }
                }
            }
        }
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args[0]=="--practice") return AirPilot.Program.Main(args);
        if (args[0]=="--tiles1" || args[0]=="--tiles2") return Tiles(args[0]=="--tiles2");
        Console.OutputEncoding=new UTF8Encoding(false);
        var config=Planner.Defaults("compatible");
        config.Endpoint="http://127.0.0.1:"+Int32.Parse(args[0])+"/v1";
        config.Model="airpilot-vision";
        config.SendImage=true;
        bool ok=true;
        if(args[1]!="notes") foreach (var variant in new [] { "tiles1","tiles2" }) ok &= Run(config,variant);
        if(args[1]!="tiles") foreach (var variant in new [] { "en","zh" }) ok &= Run(config,variant);
        return ok ? 0 : 1;
    }
}
