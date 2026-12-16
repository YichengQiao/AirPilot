using System;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using System.Globalization;
using System.IO;
using System.Diagnostics;

[assembly: AssemblyTitle("AirPilot")]
[assembly: AssemblyProduct("AirPilot")]
[assembly: AssemblyDescription("A window-scoped voice and screen assistant for Windows")]
[assembly: AssemblyVersion("0.2.0.0")]
[assembly: AssemblyFileVersion("0.2.0.0")]
[assembly: AssemblyInformationalVersion("0.2.0-dev")]
namespace AirPilot
{
    internal static class Program
    {
        [STAThread]
        public static int Main(string[] args)
        {
            if (args.Length>0 && args[0]=="--mcp") return Bridge.RunStdio();
            var app=new Application { ShutdownMode=ShutdownMode.OnMainWindowClose };
            if (args.Length>0 && args[0]=="--practice") {
                Ui.Chinese=args.Length<2 || args[1]=="zh";
                return app.Run(new Practice());
            }
            try {
                string id=@"Local\AirPilot."+System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
                bool first;
                using (var signal=new EventWaitHandle(false,EventResetMode.AutoReset,id,out first)) {
                    if (!first) { signal.Set(); return 0; }
                    var prefs=Preferences.Read();
                    if (Array.IndexOf(args,"--zh")>=0) prefs.Chinese=true;
                    if (Array.IndexOf(args,"--en")>=0) prefs.Chinese=false;
                    var window=new Cockpit(prefs);
                    var registered=ThreadPool.RegisterWaitForSingleObject(signal,delegate {
                        window.Dispatcher.BeginInvoke(new Action(()=>{window.Show();window.Activate();}));
                    },null,Timeout.Infinite,false);
                    if (Array.IndexOf(args,"--demo")>=0)
                        window.ContentRendered+=async delegate { await window.PracticeAsync(); };
                    try { return app.Run(window); } finally { registered.Unregister(null); }
                }
            } catch (Exception e) {
                MessageBox.Show(e.Message,"AirPilot",MessageBoxButton.OK,MessageBoxImage.Warning);
                return 1;
            }
        }
    }
}
