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
// The build invokes csc directly. Without a target framework declaration WPF
// can use primary-monitor layout metrics even for a per-monitor-aware HWND.
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
namespace AirPilot
{
    internal static class Program
    {
        // Local launchers use temporary settings even in a speech-only session.
        // Do not read the user's saved provider, keys or command history.
        internal static Preferences StartupPreferences(string[] args)
        {
            bool speechOnly=Array.IndexOf(args,"--speech-only")>=0;
            bool vision=Array.IndexOf(args,"--vision")>=0;
            if(speechOnly && vision)throw new ArgumentException("Choose speech only or vision.");
            bool offline=speechOnly || Array.IndexOf(args,"--offline")>=0;
            Preferences.Isolated=offline;
            var prefs=Preferences.Read();
            if(offline) {
                prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                prefs.SingleSense=Array.IndexOf(args,"--sense")>=0;
                prefs.PreferWindowsSpeech=!prefs.SingleSense;
                if(prefs.SingleSense)prefs.SpeechModel="sensevoice";
                if(!speechOnly) {
                    prefs.Provider="compatible";
                    prefs.Profiles[prefs.Provider]=new ModelConfig {
                        Provider=prefs.Provider, Model=vision?"airpilot-vision":"airpilot-test",
                        Endpoint=vision?"http://127.0.0.1:18332/v1":"http://127.0.0.1:18331/v1",SendImage=vision
                    };
                }
            }
            if(Array.IndexOf(args,"--zh")>=0)prefs.Chinese=true;
            if(Array.IndexOf(args,"--en")>=0)prefs.Chinese=false;
            if(offline && Array.IndexOf(args,"--bilingual")>=0) {
                prefs.SingleSense=false;
                prefs.Bilingual=true;
                prefs.SelectLocalVoice(prefs.Chinese);
            }
            return prefs;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            if(args.Length==1 && args[0]==PortableSpeech.WorkerArgument)return PortableSpeech.RunWorker();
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
                    var prefs=StartupPreferences(args);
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
