using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static string offlineLabRoot,offlineLabCache;
        static int offlineCase;
        bool OfflineActionLab { get { return FixtureDesktop.IsOfflineAction(offlineCase); } }
        PortableSpeech commandWorker;
        bool OfflineRouteMatches(PortableSpeech worker)
        {
            return worker!=null && offlineVoice==worker && offlineChinese==Ui.Chinese &&
                voice.PortableTranscribe!=null && voice.PortableTranscribe.Target==worker &&
                voice.Language==(Ui.Chinese?"zh-CN":"en-US") && voice.Model=="sensevoice" &&
                string.IsNullOrEmpty(voice.Endpoint) && string.IsNullOrEmpty(voice.HintEndpoint) &&
                string.IsNullOrEmpty(voice.Key) && voice.WhisperPartials && voice.LocalDictationPreviews;
        }

        void CheckOfflineCommandWorker(bool active)
        {
            Require(OfflineActionLab && FixtureDesktop.PrivateWorker && demo && Preferences.Isolated &&
                labSpeech!=null && labSpeech.KeepAlive && shortcuts==null && prefs.Provider=="local" &&
                !prefs.PreferWindowsSpeech && !prefs.Bilingual && !prefs.SingleSense &&
                string.IsNullOrEmpty(prefs.SpeechEndpoint) && string.IsNullOrEmpty(prefs.SpeechKey) &&
                offlineVoice!=null && offlineVoice.Available && offlineChinese==Ui.Chinese,
                "Expected the isolated offline worker and no external profile.");
            if(commandWorker==null)commandWorker=offlineVoice;
            Require(commandWorker==offlineVoice && (active?
                recording && live && !heldMic && commandRoute!=null && voice.CommandSession() &&
                !voice.CaptureReleased && OfflineRouteMatches(commandWorker):
                !recording && !live && !voice.CommandSession() && voice.CaptureReleased &&
                (voice.PortableTranscribe==null || voice.PortableTranscribe.Target==commandWorker)),
                "The offline recognizer changed or capture outlived the command session.");
        }
        internal static void SetOfflineLab(int id)
        {
            Require(Preferences.Isolated && FixtureDesktop.PrivateWorker && FixtureDesktop.IsOfflineSpeech(id),
                "Offline setup requires an isolated desktop.");
            var home=AppDomain.CurrentDomain.BaseDirectory;
            offlineCase=id;
            offlineLabRoot=Path.Combine(home,"pack-"+Guid.NewGuid().ToString("N"));
            offlineLabCache=Path.GetFullPath(Path.Combine(home,@"..\sense"));
            Require(!Directory.Exists(offlineLabRoot) && File.Exists(Path.Combine(offlineLabCache,"model.int8.onnx")),
                "Populate .build/sense before running offline speech checks.");
        }
        partial void TestSpeechDirectory(ref string directory)
        {
            if(offlineLabRoot!=null && Preferences.Isolated && FixtureDesktop.PrivateWorker)
                directory=offlineLabRoot;
        }
        partial void TestSpeechSource(ref string file)
        {
            if(offlineLabRoot!=null && Preferences.Isolated && FixtureDesktop.PrivateWorker)
                file=Path.Combine(offlineLabCache,"model.int8.onnx");
        }
        internal void EndOfflineLab()
        {
            if(!FixtureDesktop.PrivateWorker || offlineLabRoot==null || !Preferences.Isolated)return;
            string root=offlineLabRoot;
            Require(offlineVoice==null && offlineSetup==null && voice.PortableTranscribe==null,
                "Quit retained offline state.");
            if(!Directory.Exists(root))return;
            Require((File.GetAttributes(root)&FileAttributes.ReparsePoint)==0,"Unexpected pack link.");
            foreach(string name in new[]{"model.int8.onnx","tokens.txt","LICENSE","sherpa-onnx-c-api.dll","onnxruntime.dll"})
                File.Delete(Path.Combine(root,name));
            Directory.Delete(root,false);
        }

        Button OfflineLabButton(string name)
        {
            return Elements(picker?(DependencyObject)pop:feed).OfType<Button>().SingleOrDefault(b=>b.Name==name);
        }

        void CheckOfflineClick(string name)
        {
            var button=OfflineLabButton(name);
            Require(button!=null,"Missing "+name);
            button.BringIntoView();
            CheckListeningButton(button);
            SwitchClick(button);
        }

        void RenderOfflinePanel(string stage)
        {
            if(offlineCase!=1826)return;
            Require(demo && Preferences.Isolated && FixtureDesktop.PrivateWorker,"Unexpected panel.");
            frame.UpdateLayout();
            var image=new RenderTargetBitmap((int)Math.Ceiling(ActualWidth*1.5),
                (int)Math.Ceiling(ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
            image.Render(this);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            string name="offline-"+L("zh","en")+"-"+stage+".png";
            using(var output=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name)))encoder.Save(output);
        }

        async Task EnableLabOffline()
        {
            Require(Preferences.Isolated && FixtureDesktop.PrivateWorker && !live && !recording && !picker &&
                offlineVoice==null && offlineSetup==null && voice.CaptureReleased && !takeover.Armed &&
                !quitting && job==null && decision==null && demo && shortcuts==null,"Expected idle offline setup.");
            var original=target;
            string draft=input.Text;
            int gen=voiceGeneration;
            bool cached=SpeechPack.Present(offlineLabRoot);
            if(original==null && !cached) {
                RenderOfflinePanel("start");
                CheckOfflineClick("OfflineSpeechEntry");
            } else {
                SwitchClick(audio);
                var open=Elements(pop).OfType<Button>().Single(b=>
                    System.Windows.Automation.AutomationProperties.GetName(b)==L("离线语音","Offline speech"));
                CheckListeningButton(open);
                SwitchClick(open);
            }
            Require(picker && (OfflineLabButton("OfflineDownload")!=null)==!cached &&
                (OfflineLabButton("OfflineImport")!=null)==!cached,"Incorrect setup entry.");
            RenderOfflinePanel("options");
            var elapsed=Stopwatch.StartNew();
            CheckOfflineClick(cached?"OfflineEnable":"OfflineImport");
            await GuideWait(()=>offlineSetup==null,"Offline setup timed out.",65000);
            string body=string.Join(" / ",Elements(pop).OfType<TextBlock>().Select(t=>t.Text));
            Require(offlineVoice!=null && offlineChinese==Ui.Chinese && SpeechPack.Present(offlineLabRoot) &&
                body.Contains(L("示例识别正确","Sample matched")) && body.Contains(L("实际转写","Transcript")) &&
                input.Text==draft && gen==voiceGeneration && voice.CaptureReleased && !recording && !live &&
                target==original && !takeover.Armed && approvals==0 && decision==null && job==null &&
                previous==null && voice.PortableTranscribe==null,"Offline sample failed or acted / "+body);
            RenderOfflinePanel("enabled");
            CheckOfflineClick("OfflineDone");
            Require(!picker && target==original && input.Text==draft && offlineVoice!=null,
                "Done changed the window, draft or recognizer.");
            Console.WriteLine("Offline setup case={0} cached={1} sample_ms={2} voice_started=False",offlineCase,cached,elapsed.ElapsedMilliseconds);
        }

        internal async Task OfflineSetupLab(int id)
        {
            Require(id==offlineCase && target==null && !picker && !recording && !live && demo &&
                shortcuts==null && Preferences.Isolated && FixtureDesktop.PrivateWorker,"Expected the private start panel.");
            if(id==1830) {
                prefs.Locale="no-recognizer";
                prefs.SpeechEndpoint="";
                input.Text="Draft stays here";
            }
            var serializer=new JavaScriptSerializer();
            string saved=serializer.Serialize(prefs);
            int gen=voiceGeneration;
            if(id==1827) {
                CheckOfflineClick("OfflineSpeechEntry");
                var old=OfflineLabButton("OfflineImport");
                CheckOfflineClick("OfflineImport");
                var token=offlineSetup.Token;
                CheckOfflineClick("OfflineCancel");
                SwitchClick(old);
                await Task.Delay(750);
                Require(token.IsCancellationRequested && !picker && offlineVoice==null && offlineSetup==null &&
                    !Directory.Exists(offlineLabRoot),"Cancel let a late import publish a pack.");
            } else if(id==1828) {
                await Task.Run(()=>SpeechPack.Prepare(offlineLabRoot,offlineLabCache,CancellationToken.None,null));
                var path=Path.Combine(offlineLabRoot,"tokens.txt");
                byte[] bad=File.ReadAllBytes(path);
                bad[0]^=1;
                File.WriteAllBytes(path,bad);
                CheckOfflineClick("OfflineSpeechEntry");
                CheckOfflineClick("OfflineEnable");
                await GuideWait(()=>offlineSetup==null,"Tampered pack did not settle.",15000);
                Require(offlineVoice==null && OfflineLabButton("OfflineRetry")!=null &&
                    bad.SequenceEqual(File.ReadAllBytes(path)),"Tampered files were loaded or overwritten.");
                CheckOfflineClick("OfflineRepair");
                await GuideWait(()=>offlineSetup==null,"Repair verification did not settle.",15000);
                string backup=Directory.GetDirectories(Path.GetDirectoryName(offlineLabRoot),
                    Path.GetFileName(offlineLabRoot)+".damaged-*").Single();
                Require(!Directory.Exists(offlineLabRoot) && bad.SequenceEqual(File.ReadAllBytes(Path.Combine(backup,"tokens.txt"))) &&
                    Elements(pop).OfType<TextBlock>().Any(x=>x.Text==backup),"Original files not retained.");
                CheckOfflineClick("OfflineRetry");
                CheckOfflineClick("OfflineImport");
                await GuideWait(()=>offlineSetup==null,"Reimport did not settle.",65000);
                Require(offlineVoice!=null && offlineVoice.Available && bad.SequenceEqual(File.ReadAllBytes(Path.Combine(backup,"tokens.txt"))),
                    "Could not reimport without changing the saved copy.");
                CheckOfflineClick("OfflineDone");
                Require((File.GetAttributes(backup)&FileAttributes.ReparsePoint)==0,"Unexpected backup link.");
                foreach(string file in new[]{"model.int8.onnx","tokens.txt","LICENSE","sherpa-onnx-c-api.dll","onnxruntime.dll"})
                    File.Delete(Path.Combine(backup,file));
                Directory.Delete(backup,false);
            } else {
                if(id==1830) {
                    StartVoice(false,null);
                    Require(picker && OfflineLabButton("OfflineImport")!=null &&
                        Elements(pop).OfType<TextBlock>().Any(x=>x.Text.Contains(L("Windows 缺少","Windows has no recognizer"))) &&
                        !recording && voiceGeneration==gen && voice.CaptureReleased && input.Text=="Draft stays here",
                        "A missing recognizer should offer setup without recording or consuming a draft.");
                    HidePicker();
                }
                await EnableLabOffline();
                if(id==1829 || id==1830) {
                    var worker=offlineVoice;
                    using(var process=Process.GetProcessById(worker.ProcessId)) {
                        ShowOfflineSpeech();
                        if(id==1829) {
                            CheckOfflineClick("OfflineChange");
                            CurrentVoiceRoute(true).Apply(voice);
                            Require(voice.Language==(Ui.Chinese?"en-US":"zh-CN") &&
                                voice.PortableTranscribe.Target==worker && voice.Endpoint=="" && voice.Key=="" &&
                                voice.HintEndpoint==null && voice.WhisperPartials && voice.LocalDictationPreviews,
                                "Inconsistent offline language change.");
                        }
                        var old=OfflineLabButton("OfflineDisable");
                        CheckOfflineClick("OfflineDisable");
                        Require(process.WaitForExit(3500) && !picker && offlineVoice==null &&
                            voice.PortableTranscribe==null,"A disabled model stayed active.");
                        if(id==1829) {
                            await EnableLabOffline();
                            SwitchClick(old);
                            Require(offlineVoice!=null && offlineVoice!=worker,"A stale control disabled the new model.");
                            var lost=offlineVoice;
                            using(var owned=Process.GetProcessById(lost.ProcessId)) {
                                Require(owned.Handle!=IntPtr.Zero && owned.MainModule.FileName==
                                    System.Reflection.Assembly.GetExecutingAssembly().Location && lost.Available,
                                    "Expected this fixture's own offline worker.");
                                owned.Kill();
                                Require(owned.WaitForExit(3500),"Test worker did not stop.");
                            }
                            await GuideWait(()=>OfflineStopped && offlineBadge.Text==L("已停止","Stopped"),
                                "Lost process was still shown as active.");
                            input.Text="Retain this draft";
                            StartVoice(false,null);
                            Require(picker && offlineVoice==lost && OfflineLabButton("OfflineEnable")!=null &&
                                OfflineLabButton("OfflineDisable")!=null && voiceGeneration==gen && voice.CaptureReleased &&
                                !recording && input.Text=="Retain this draft","The dead worker allowed a fallback or cleared a draft.");
                            CheckOfflineClick("OfflineEnable");
                            await GuideWait(()=>offlineSetup==null,"Explicit restart timed out.",65000);
                            Require(offlineVoice!=null && offlineVoice!=lost && offlineVoice.Available &&
                                input.Text=="Retain this draft","Explicit worker recovery failed.");
                            CheckOfflineClick("OfflineDone");
                        } else Require(input.Text=="Draft stays here","A sample overwrote typed text.");
                    }
                }
            }
            Require(voiceGeneration==gen && !picker && !recording && !live && voice.CaptureReleased &&
                target==null && !takeover.Armed && job==null && decision==null && previous==null &&
                approvals==0 && saved==serializer.Serialize(prefs),"Unexpected settings, microphone or task change.");
        }
    }
}
