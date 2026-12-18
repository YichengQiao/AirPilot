using System;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        PortableSpeech offlineVoice;
        CancellationTokenSource offlineSetup;
        bool offlineChinese;
        TextBlock offlineBadge;

        // The isolated launcher never looks for a user's speech files. Only
        // the private test host supplies a disposable directory in that mode.
        partial void TestSpeechDirectory(ref string directory);
        partial void TestSpeechSource(ref string file);
        string OfflineDirectory
        {
            get {
                string path=Preferences.Isolated?null:SpeechPack.DefaultDirectory;
                TestSpeechDirectory(ref path);
                return path;
            }
        }
        bool CanShowOfflineSpeech { get { return !string.IsNullOrEmpty(OfflineDirectory); } }
        VoiceRoute CurrentVoiceRoute(bool continuous)
        {
            return new VoiceRoute(prefs,continuous,offlineVoice,offlineChinese);
        }
        bool OfflineStopped { get { return offlineVoice!=null && !offlineVoice.Available; } }
        string OfflineLabel
        {
            get { return offlineVoice==null?L("设置","Set up"):OfflineStopped?L("已停止","Stopped"):"SenseVoice"; }
        }
        string OfflineStoppedMessage
        {
            get { return L("离线识别已停止。请重新启用，或手动恢复原识别器。",
                "Offline speech stopped. Enable it again or restore your previous recognizer."); }
        }
        void WatchOfflineSpeech(PortableSpeech worker)
        {
            worker.NotifyOnExit(()=>UI(()=>{
                if(quitting || worker!=offlineVoice)return;
                if(offlineBadge!=null)offlineBadge.Text=OfflineLabel;
                if(recording && voice.PortableTranscribe!=null && voice.PortableTranscribe.Target==worker)
                    Stop();
                Refresh();
                if(!picker)Notice(OfflineStoppedMessage,true);
            }));
        }
        void ReleaseOfflineSpeech()
        {
            var old=offlineVoice;
            offlineVoice=null;
            voice.PortableTranscribe=null;
            if(old!=null)old.Dispose();
            if(offlineBadge!=null)offlineBadge.Text=L("设置","Set up");
        }
        void CancelOfflineSetup()
        {
            var operation=offlineSetup;
            offlineSetup=null;
            if(operation!=null)operation.Cancel();
        }

        void AddOfflineEntry()
        {
            string title=L("离线语音","Offline speech");
            offlineBadge=Ui.Txt(OfflineLabel,12,Ui.Mint,true);
            var content=Ui.LineUp(Ui.Icon("\uE720",15,Ui.Mint).Margin(0,0,10,0),
                offlineBadge,Ui.Txt(title+L("  ·  合成示例不开麦","  ·  Sample with mic off"),13,Ui.Ink));
            var b=Ui.Btn(content,ShowOfflineSpeech,"#1C3037",Ui.Ink,38,12,title);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            b.Name="OfflineSpeechEntry";
            AutomationProperties.SetName(b,title);
            feed.Children.Add(b.Margin(0,0,0,10));
        }

        Button OfflineButton(string id,string text,Action action,bool primary=false)
        {
            int generation=selectionGeneration;
            var button=Ui.Btn(text,()=>{
                if(generation==selectionGeneration && picker && !quitting && !recording && job==null)action();
            },primary?Ui.Mint:Ui.Panel,primary?Ui.Ground:Ui.Ink,36,10,text);
            button.Name=id;
            AutomationProperties.SetName(button,text);
            pop.Children.Add(button.Margin(0,4,0,2));
            return button;
        }
        void ShowOfflineSpeech()
        {
            if(!CanShowOfflineSpeech || recording || job!=null || quitting || offlineSetup!=null)return;
            Popup(L("离线语音","Offline speech"));
            string folder=OfflineDirectory;
            bool stopped=OfflineStopped;
            bool active=offlineVoice!=null && !stopped;
            bool ready=active || SpeechPack.Present(folder);
            var summary=new StackPanel();
            summary.Children.Add(Ui.Txt("SenseVoice Small   ·   CPU",15,Ui.Ink,true));
            summary.Children.Add(Ui.Wrap(active?
                L("本次运行已启用。音频由本机进程识别，退出后释放模型。","On for this session. Audio stays in a local process. Quitting releases the model."):
                L("支持中文和英文。启用时用合成语音自检，不打开麦克风，也不执行指令。","Chinese and English. Setup tests a synthetic phrase with the mic off. It runs no commands."),13,Ui.Soft).Margin(0,6,0,0));
            pop.Children.Add(Ui.Box(summary.Margin(14,12,14,12),"#1C3037",11,"#345651").Margin(0,3,0,8));
            if(stopped)pop.Children.Add(Ui.Wrap(OfflineStoppedMessage,13,Ui.Mint).Margin(2,0,2,6));
            if(active) {
                pop.Children.Add(Ui.Txt(offlineChinese?"中文 · zh-CN":"English · en-US",13,Ui.Mint,true).Margin(2,2,0,8));
                OfflineButton("OfflineChange",offlineChinese?L("改用英文识别","Switch to English speech"):
                    L("改用中文识别","Switch to Chinese speech"),()=>{
                    offlineChinese=!offlineChinese;
                    Refresh();ShowOfflineSpeech();
                });
            }
            if(active || stopped) {
                OfflineButton("OfflineDisable",L("停用并恢复原识别器","Turn off and restore previous recognizer"),()=>{
                    ReleaseOfflineSpeech();HidePicker();Refresh();
                    Notice(L("已恢复原识别器。已下载的文件保留在本机。","Previous recognizer restored. Speech files stay on this PC."));
                });
                if(active)return;
            }
            if(ready) {
                OfflineButton("OfflineEnable",L("启用并测试离线语音","Enable and test offline speech"),
                    ()=>StartOfflineSetup(folder,null,false),true);
            } else {
                pop.Children.Add(Ui.Wrap(L("首次下载约 258 MB，来自 Hugging Face 和 PyPI。文件校验后保存在当前用户的应用数据目录。无需 Python。",
                    "About 258 MB from Hugging Face and PyPI. Verified files stay in your local app data. No Python required."),13).Margin(2,0,2,4));
                var link=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(L("查看模型许可","Read the model license")));
                link.Click+=delegate { try {
                    System.Diagnostics.Process.Start("https://github.com/modelscope/FunASR/blob/main/MODEL_LICENSE");
                } catch { Notice(L("无法打开模型许可链接。","Could not open the model license."),true); } };
                link.Foreground=Ui.B(Ui.Mint);
                var license=Ui.Txt("",12);
                license.Inlines.Add(link);
                pop.Children.Add(license.Margin(2,0,0,7));
                OfflineButton("OfflineDownload",L("下载、启用并测试","Download, enable and test"),
                    ()=>StartOfflineSetup(folder,null,true),true);
                OfflineButton("OfflineImport",L("从已有缓存导入","Import an existing cache"),()=>{
                    var choose=new OpenFileDialog { Filter="SenseVoice Small|model.int8.onnx",CheckFileExists=true };
                    int generation=selectionGeneration;
                    string file=null;
                    TestSpeechSource(ref file);
                    if(file==null && !Preferences.Isolated && choose.ShowDialog(this)==true)file=choose.FileName;
                    if(file!=null && picker && generation==selectionGeneration && Path.GetFileName(file)=="model.int8.onnx")
                        StartOfflineSetup(folder,Path.GetDirectoryName(file),false);
                });
                pop.Children.Add(Ui.Wrap(L("已有 AirPilot 语音缓存时，选择其中的 model.int8.onnx。模型、词表、许可和 core 安装包必须在同一目录。","For an existing AirPilot cache, choose model.int8.onnx beside its tokens, license and core wheel."),12,Ui.Muted).Margin(2,5,0,3));
            }
            pop.Children.Add(Ui.Wrap(L("只在本次运行中替代原识别器，不改变已保存的语音配置。","Uses this recognizer for this session only. Your saved speech settings stay unchanged."),12,Ui.Soft).Margin(2,7,0,0));
        }

        async void SetAsideOfflinePack(string folder)
        {
            if(!picker || quitting || recording || job!=null || offlineSetup!=null ||
                (offlineVoice!=null && !OfflineStopped) || folder==null || folder!=OfflineDirectory)return;
            Popup(L("检查语音包","Checking the speech pack"));
            int generation=selectionGeneration;
            var owner=offlineSetup=new CancellationTokenSource();
            var token=owner.Token;
            OfflineButton("OfflineCancel",L("取消","Cancel"),HidePicker);
            try {
                string backup=null;
                try { backup=await Task.Run(()=>SpeechPack.SetAside(folder,token),token); }
                catch(Exception) { if(token.IsCancellationRequested)return; }
                if(offlineSetup!=owner || generation!=selectionGeneration || !picker || quitting || recording || job!=null)return;
                offlineSetup=null;
                Popup(backup!=null?L("原文件已保留","Original files kept"):L("未移动语音包","Speech pack unchanged"));
                var info=backup!=null?
                    L("已将损坏的目录改名。返回设置后可重新下载或导入。","Renamed the damaged folder. Return to setup to download or import again."):
                    L("文件可能完好、正被使用，或目录含其他内容。请关闭其他 AirPilot 实例，检查以下目录后再试。",
                        "The pack may be valid, in use or contain other files. Close other AirPilot instances and check this folder before retrying.");
                pop.Children.Add(Ui.Wrap(info,13,Ui.Soft).Margin(3,12,3,6));
                pop.Children.Add(Ui.Wrap(backup??folder,12,Ui.Ink).Margin(3,6,3,12));
                OfflineButton("OfflineRetry",L("返回语音设置","Back to offline setup"),ShowOfflineSpeech,true);
            } finally {
                if(offlineSetup==owner)offlineSetup=null;
                owner.Dispose();
            }
        }

        static byte[] OfflineSample(bool chinese,string phrase)
        {
            try {
                using(var synth=new SpeechSynthesizer())
                using(var buffer=new MemoryStream()) {
                    var selected=synth.GetInstalledVoices().FirstOrDefault(v=>v.Enabled &&
                        v.VoiceInfo.Culture.Name==(chinese?"zh-CN":"en-US"));
                    if(selected==null)return null;
                    synth.SelectVoice(selected.VoiceInfo.Name);
                    synth.SetOutputToAudioStream(buffer,new SpeechAudioFormatInfo(16000,AudioBitsPerSample.Sixteen,AudioChannel.Mono));
                    synth.Speak(phrase);
                    synth.SetOutputToNull();
                    return buffer.Length>0?buffer.ToArray():null;
                }
            } catch(Exception) { return null; }
        }

        async void StartOfflineSetup(string folder,string source,bool download)
        {
            if(!picker || quitting || recording || job!=null || (offlineVoice!=null && !OfflineStopped) || offlineSetup!=null ||
                folder==null || folder!=OfflineDirectory || (download && (Preferences.Isolated || source!=null)))return;
            Popup(L("准备离线语音","Preparing offline speech"));
            int generation=selectionGeneration;
            bool chinese=OfflineStopped?offlineChinese:Ui.Chinese;
            var owner=offlineSetup=new CancellationTokenSource();
            var stop=owner.Token;
            Func<bool> current=()=>offlineSetup==owner && generation==selectionGeneration && picker &&
                !quitting && !recording && job==null && !stop.IsCancellationRequested;
            string stage=download?L("下载并校验","Downloading and verifying"):
                source==null?L("校验并载入","Verifying and loading"):L("导入并校验","Importing and verifying");
            var state=Ui.Wrap(stage,14,Ui.Ink);
            var progress=new ProgressBar { Height=5,Maximum=100,Foreground=Ui.B(Ui.Mint),IsIndeterminate=true };
            pop.Children.Add(state.Margin(3,14,3,8));
            pop.Children.Add(progress.Margin(3,0,3,12));
            pop.Children.Add(Ui.Wrap(L("合成示例 · 麦克风关闭","Synthetic sample · Microphone off"),13,Ui.Soft).Margin(3,0,3,10));
            OfflineButton("OfflineCancel",L("取消","Cancel"),HidePicker);
            string sample=chinese?"在备注填入周五例会":"Fill Notes with Green";
            PortableSpeech worker=null;
            try {
                string text=await Task.Run(()=>{
                    if(download || source!=null)SpeechPack.Prepare(folder,source,stop,p=>UI(()=>{
                        if(!current())return;
                        progress.IsIndeterminate=false;
                        progress.Value=p;
                        state.Text=p==100?L("载入识别器…","Loading recognizer…"):stage+" · "+p+"%";
                    }));
                    stop.ThrowIfCancellationRequested();
                    var pcm=OfflineSample(chinese,sample);
                    stop.ThrowIfCancellationRequested();
                    worker=new PortableSpeech(folder,stop);
                    stop.ThrowIfCancellationRequested();
                    return pcm==null?null:worker.Transcribe(pcm,chinese?"zh-CN":"en-US",stop);
                },stop);
                if(!current())return;
                WatchOfflineSpeech(worker);
                if(!worker.Available)throw new InvalidOperationException();
                ReleaseOfflineSpeech();
                offlineVoice=worker;
                worker=null;
                offlineChinese=chinese;
                if(offlineBadge!=null)offlineBadge.Text="SenseVoice";
                offlineSetup=null;
                Refresh();
                Popup(L("离线语音已启用","Offline speech is on"));
                bool match=text!=null && string.Equals(text.Trim().TrimEnd('。','.'),sample,StringComparison.OrdinalIgnoreCase);
                pop.Children.Add(Ui.Txt(match?L("示例识别正确","Sample matched"):
                    text==null?L("没有可用的合成音色","No matching synthesis voice"):L("示例转写有差异","Sample differed"),
                    15,match?Ui.Mint:Ui.Ink,true).Margin(3,12,0,8));
                pop.Children.Add(Ui.Wrap(L("示例原文  ","Sample  ")+sample,13,Ui.Soft).Margin(3,0,3,6));
                if(text!=null)pop.Children.Add(Ui.Wrap(L("实际转写  ","Transcript  ")+Short(text,150),14,Ui.Ink).Margin(3,0,3,6));
                pop.Children.Add(Ui.Wrap(L("没有打开麦克风或执行指令。选择窗口后，按住麦克风说话，松开核对文字。也可以点「持续聆听」。",
                    "No microphone or command was used. Select a window, hold the mic to speak and release to review. Or choose Listen."),13).Margin(3,6,3,12));
                OfflineButton("OfflineDone",L("完成","Done"),HidePicker,true);
            } catch(Exception ex) {
                if(!current())return;
                offlineSetup=null;
                Popup(L("离线语音未启用","Offline speech is off"));
                string reason=ex is InvalidDataException?L("文件校验失败。请检查模型和运行库版本。","Verification failed. Check the model and runtime versions."):
                    download?L("无法下载、校验或加载语音包。请检查网络和可用空间，或导入本机缓存。","Could not download, verify or load the pack. Check the connection and free space, or import a cache."):
                    L("无法校验或加载语音包。请检查文件是否齐全，并确认有读取权限。","Could not verify or load the pack. Check the files and read permissions.");
                pop.Children.Add(Ui.Wrap(reason,13,Ui.Soft).Margin(3,12,3,10));
                if(Directory.Exists(folder)) {
                    pop.Children.Add(Ui.Wrap(L("可检查现有语音包。仅在确认损坏时改名保留原目录，不删除文件。",
                        "Check the pack and rename its folder only if damaged. All original files are kept."),13).Margin(3,4,3,8));
                    OfflineButton("OfflineRepair",L("检查并备份损坏的语音包","Check and set aside a damaged pack"),
                        ()=>SetAsideOfflinePack(folder));
                }
                OfflineButton("OfflineRetry",L("返回语音设置","Back to offline setup"),ShowOfflineSpeech);
            } finally {
                if(offlineSetup==owner)offlineSetup=null;
                if(worker!=null)worker.Dispose();
                owner.Dispose();
            }
        }
    }
}
