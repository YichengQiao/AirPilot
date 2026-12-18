using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Microsoft.Win32;

namespace AirPilot
{
    public sealed class Preferences
    {
        public bool Chinese = System.Globalization.CultureInfo.CurrentUICulture.Name.StartsWith("zh");
        public string Provider = "local", Locale = "", SpeechEndpoint = "", SpeechModel = "whisper-1", SpeechKey = "";
        public bool Speak, Review = true, KeepHistory, AllowBridge, PreferWindowsSpeech;
        public Dictionary<string,ModelConfig> Profiles = new Dictionary<string,ModelConfig>();
        public List<string> History = new List<string>();
        public List<string> Pins = new List<string>();
        internal static bool Isolated = false;
        internal const string LocalVoiceUrl="http://127.0.0.1:18237/v1/audio/transcriptions";
        internal const string MixedVoiceUrl="http://127.0.0.1:18244/v1/audio/transcriptions";
        // Launcher-only flags. Editing the recognizer cannot grant them back.
        internal bool Bilingual, SingleSense;
        internal void SetSpeechService(string endpoint,string model,string key,bool preferWindows)
        {
            if(endpoint!=SpeechEndpoint || model!=SpeechModel || !string.IsNullOrEmpty(key) || preferWindows)
                Bilingual=SingleSense=false;
            SpeechEndpoint=endpoint; SpeechModel=model; SpeechKey=key; PreferWindowsSpeech=preferWindows;
        }
        internal void SelectLocalVoice(bool chinese)
        {
            if(!Isolated || !Bilingual || !string.IsNullOrEmpty(SpeechKey))
                throw new InvalidOperationException("This session does not own both local recognizers.");
            Locale=chinese?"zh-CN":"en-US";
            SpeechEndpoint=chinese?MixedVoiceUrl:LocalVoiceUrl;
            SpeechModel=chinese?"sensevoice":"whisper-1";
            PreferWindowsSpeech=false;
        }
        static string PathName { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"AirPilot","settings.bin"); } }
        internal ModelConfig Profile()
        {
            ModelConfig config;
            if (!Profiles.TryGetValue(Provider, out config)) config = Planner.Defaults(Provider);
            return config;
        }
        // Settings replaces whole model profiles. Keep containers separate so a
        // failed write or a cancelled dialog cannot mutate the running session.
        internal Preferences SettingsDraft()
        {
            var draft = (Preferences)MemberwiseClone();
            draft.Profiles = new Dictionary<string,ModelConfig>(Profiles);
            draft.History = new List<string>(History);
            draft.Pins = new List<string>(Pins);
            return draft;
        }
        internal static Preferences Read()
        {
            if (!Isolated && File.Exists(PathName)) {
                try {
                    var bytes = ProtectedData.Unprotect(File.ReadAllBytes(PathName),null,DataProtectionScope.CurrentUser);
                    return new JavaScriptSerializer().Deserialize<Preferences>(Encoding.UTF8.GetString(bytes));
                } catch { throw new InvalidDataException("Could not unlock AirPilot settings. " + PathName); }
            }
            return new Preferences();
        }
        internal void Write()
        {
            if (Isolated) return;
            var bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(this));
            var encrypted = ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(Path.GetDirectoryName(PathName));
            string tmp = PathName + "." + Guid.NewGuid().ToString("N");
            File.WriteAllBytes(tmp,encrypted);
            if (File.Exists(PathName)) File.Replace(tmp, PathName, null); else File.Move(tmp, PathName);
        }
    }

    internal sealed class Settings : Window
    {
        readonly StackPanel list = new StackPanel();
        readonly Preferences prefs;
        readonly ComboBox provider = new ComboBox(), language = new ComboBox(), speech = new ComboBox();
        readonly TextBox url = Ui.Edit("Endpoint"), model = Ui.Edit("Model"), whisper, asrModel;
        readonly TextBox instructions = Ui.Edit("Custom instructions");
        readonly TextBlock instructionCount = Ui.Txt("",12,Ui.Soft);
        readonly TextBlock clearNotice = Ui.Wrap("",12,"#FFCA9A");
        readonly Button clearInstructions;
        readonly Dictionary<string,ModelConfig> drafts = new Dictionary<string,ModelConfig>();
        readonly HashSet<string> cleared = new HashSet<string>();
        string editing;
        bool loading;
        readonly PasswordBox key = Secret("API key"), asrKey = Secret("Whisper key");
        readonly StackPanel connection = new StackPanel();
        readonly CheckBox image, speak, review, history, bridge, preferWindows;
        readonly TextBlock error = Ui.Wrap("",12,"#FFA999");
        readonly string[] ids = {"local","openai","anthropic","gemini","openrouter","ollama","lmstudio","compatible"};
        string L(string z,string e) { return Ui.L(z,e); }
        static PasswordBox Secret(string name)
        {
            var box = new PasswordBox { Background = Ui.B(Ui.Clear), Foreground = Ui.B(Ui.Ink),
                BorderThickness = new Thickness(0), FontSize = 14, MinHeight = 26,
                CaretBrush = Ui.B(Ui.Ink), VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(box,name);
            return box;
        }
        CheckBox Choice(string label,bool value)
        {
            return new CheckBox { Foreground = Ui.B(Ui.Ink), FontSize = 13, IsChecked = value,
                Content = Ui.Wrap(label,13,Ui.Ink), Margin = new Thickness(0,7,0,6) };
        }
        void Heading(string name)
        {
            list.Children.Add(Ui.Txt(name,15,Ui.Violet,true).Margin(0,18,0,5));
        }
        static void Field(Panel panel, string name, Control editor)
        {
            panel.Children.Add(Ui.Txt(name,12,Ui.Soft,true).Margin(0,8,0,5));
            AutomationProperties.SetName(editor,name);
            if (editor is ComboBox) {
                editor.Height = 33; editor.FontSize = 13;
                editor.Foreground = Ui.B(Ui.Ground);
                panel.Children.Add(editor);
            } else panel.Children.Add(Ui.InputBox(editor));
        }
        static void Identify(FrameworkElement element,string name)
        {
            element.Name=name;
            AutomationProperties.SetAutomationId(element,name);
        }
        public Settings(Preferences p, Window host)
        {
            prefs = p; Owner = host;
            Ui.Style(this, 480, "AirPilot  /  "+ L("设置","Settings"));
            Height = Math.Min(715,SystemParameters.WorkArea.Height-12);
            WindowStartupLocation = WindowStartupLocation.CenterScreen; Topmost = true;
            var root = new DockPanel();
            var cancel=Ui.Tool("\uE711",L("取消","Cancel"),Close);
            Identify(cancel,"CancelSettings");
            var top = Ui.LineUp(Ui.Logo(28).Margin(0,0,10,0),cancel,
                Ui.Txt(L("设置","Settings"),18,Ui.Ink,true)).Margin(22,16,16,5);
            DockPanel.SetDock(top,Dock.Top); root.Children.Add(top); Ui.Draggable(this,top);
            var save=Ui.Btn(L("保存","Save"), Save,Ui.Violet,Ui.Ground,37,21);
            Identify(save,"SaveSettings");
            var bottom = Ui.LineUp(null,save,error.Margin(0,0,12,0)).Margin(23,12,23,20);
            DockPanel.SetDock(bottom,Dock.Bottom); root.Children.Add(bottom);
            root.Children.Add(new ScrollViewer { Content = list.Margin(23,0,23,14),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            Content = Ui.Shell(root);
            if (Preferences.Isolated)
                list.Children.Add(Ui.Wrap(L("本次启动使用临时设置。退出后还原，历史与收藏不会写入磁盘。",
                    "Session settings only. Changes, history and favorites are discarded on exit."),12,Ui.Mint));
            Heading(L("模型与隐私","Model & privacy"));
            provider.ItemsSource = new string[]{L("仅使用本地快捷指令","Local commands only"),"OpenAI","Anthropic","Gemini","OpenRouter","Ollama","LM Studio",L("兼容 OpenAI 的接口","OpenAI-compatible")};
            Identify(provider,"PlannerProvider");
            Identify(url,"PlannerEndpoint");
            Identify(model,"PlannerModel");
            Field(list,L("规划模型","Planner"),provider);
            list.Children.Add(Ui.Wrap(L("仅保存当前服务的配置。","Only the selected provider’s settings are saved."),12,Ui.Muted).Margin(0,5,0,0));
            Identify(clearNotice,"PendingInstructionClears");
            list.Children.Add(clearNotice.Margin(0,5,0,0));
            list.Children.Add(connection);
            Field(connection,L("服务地址","Endpoint"),url);
            Field(connection,L("模型名称","Model ID"),model);
            Field(connection,L("API 密钥 · 当前 Windows 用户加密","API key · encrypted for this Windows account"),key);
            var title=L("自定义指令","Custom instructions");
            clearInstructions=Ui.Btn(L("清空","Clear"),()=>SetEditor(instructions,""),Ui.Panel,Ui.Violet,27,10,
                L("清空自定义指令","Clear custom instructions"));
            Identify(clearInstructions,"ClearCustomInstructions");
            Identify(instructionCount,"CustomInstructionsCount");
            connection.Children.Add(Ui.LineUp(Ui.Txt(title,12,Ui.Soft,true),clearInstructions,
                instructionCount.Margin(10,0,5,0)).Margin(0,9,0,5));
            Identify(instructions,"CustomInstructions");
            AutomationProperties.SetName(instructions,title);
            instructions.AcceptsReturn=true;
            instructions.TextWrapping=TextWrapping.Wrap;
            instructions.VerticalContentAlignment=VerticalAlignment.Top;
            instructions.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            instructions.Height=88;
            connection.Children.Add(Ui.InputBox(instructions));
            connection.Children.Add(Ui.Wrap(L(
                "仅在你批准后，指令才会随普通规划请求发给此服务。本地快捷指令和专用图片定位不使用这些指令。改动地址或模型名称会清空此栏。",
                "These instructions go to this provider only when you approve a planning request. Local commands and dedicated image targeting ignore them. Changing the endpoint or model ID clears this field."),
                12,Ui.Muted).Margin(0,6,0,4));
            image = Choice(L("附加所选窗口的画面","Include an image of the selected window"),false);
            connection.Children.Add(image);
            connection.Children.Add(Ui.Wrap(L("无法匹配本地指令时，会先征求同意，再把请求、当前任务记录、窗口标题、控件名称和部分内容发给所选服务。请勿选择含敏感信息的窗口。","Unmatched requests require consent before sharing your task, recent steps, window title, control labels and short values with this provider. Avoid sensitive windows."),12,Ui.Muted));
            provider.SelectionChanged += delegate { LoadProvider(); };
            url.TextChanged += delegate { if(!loading) { key.Clear(); ResetInstructions(); } };
            model.TextChanged += delegate { if(!loading)ResetInstructions(); };
            instructions.TextChanged += delegate { if(!loading)UpdateInstructions(true); };
            provider.SelectedIndex = Math.Max(0,Array.IndexOf(ids,p.Provider));
            Heading(L("语音","Voice"));
            language.ItemsSource = new string[]{"简体中文","English"};
            language.SelectedIndex = p.Chinese ? 0 : 1; Field(list,L("界面语言","App language"),language);
            speech.ItemsSource = new string[]{"中文 (zh-CN)","English (en-US)"};
            speech.SelectedIndex = (string.IsNullOrEmpty(p.Locale) ? p.Chinese : p.Locale.StartsWith("zh")) ? 0 : 1;
            Field(list,L("语音识别语言","Voice language"),speech);
            if(p.Bilingual)list.Children.Add(Ui.Wrap(L("中文使用 SenseVoice。英文持续聆听由 SenseVoice 提供临时提示，Whisper Base.en 转写整句。手动修改识别器设置将关闭快捷切换。",
                "SenseVoice handles Chinese and live English hints. Whisper Base.en transcribes full English phrases. Editing recognizer settings disables quick switching."),12,Ui.Muted).Margin(0,5,0,2));
            string engines = string.Join(", ",VoiceInput.Languages());
            list.Children.Add(Ui.Wrap(L("本机识别器   ","Windows recognizers   ") + (engines.Length == 0 ? "—" : engines),12,Ui.Muted).Margin(0,7,0,2));
            speak = Choice(L("朗读回复","Speak replies"),p.Speak); list.Children.Add(speak);
            whisper = Ui.Edit("Whisper",p.SpeechEndpoint); asrModel = Ui.Edit("Whisper model",p.SpeechModel);
            asrKey.Password = p.SpeechKey ?? "";
            whisper.TextChanged += delegate { asrKey.Clear(); };
            Field(list,L("本机语音服务地址 · 留空使用 Windows","Local speech URL · blank for Windows"),whisper);
            preferWindows=Choice(L("优先使用 Windows 识别器，缺少时使用本机语音服务",
                "Prefer Windows speech where available, otherwise use the local service"),p.PreferWindowsSpeech);
            list.Children.Add(preferWindows);
            list.Children.Add(Ui.Txt("http://127.0.0.1:8080/v1/audio/transcriptions",11,Ui.Muted).Margin(0,4,0,0));
            Field(list,L("语音模型","Transcription model"),asrModel);
            Field(list,L("本地语音密钥 · 可选","Local speech token · optional"),asrKey);
            Heading(L("操作与记录","Control & history"));
            review = Choice(L("执行前逐步确认","Review each step before acting"),p.Review);
            history = Choice(L("在本机加密保留最近 30 条请求","Keep 30 recent requests encrypted on this PC"),p.KeepHistory);
            bridge = Choice(L("允许本机 MCP 请求进入审批队列","Allow local MCP proposals for manual review"),p.AllowBridge);
            list.Children.Add(review);
            list.Children.Add(Ui.Wrap(L("关闭后仅自动执行本地后台滚动。写入、点击和模型操作仍需确认。","When off, only local background scrolling can run automatically. Writes, clicks and model steps still need approval."),12,Ui.Muted));
            list.Children.Add(history); list.Children.Add(bridge);
            list.Children.Add(Ui.Wrap(L("快捷键   Ctrl + Alt + Space 唤起窗口。按住 Ctrl + Alt + V 说话。连续按两次 Esc 停止。","Ctrl + Alt + Space shows AirPilot. Hold Ctrl + Alt + V to speak. Double Esc stops."),12,Ui.Soft).Margin(0,10,0,0));
            PreviewKeyDown += (s,e) => { if(e.Key==System.Windows.Input.Key.Escape) Close(); };
        }
        // Switching providers and clearing a destination must also discard
        // undo history. Undo remains available while editing the same draft.
        static void SetEditor(TextBox editor,string value)
        {
            editor.IsUndoEnabled=false;
            try { editor.Text=value??"";editor.Select(0,0); }
            finally { editor.IsUndoEnabled=true; }
        }
        void ResetInstructions()
        {
            loading=true;
            try { SetEditor(instructions,""); }
            finally { loading=false; }
            UpdateInstructions();
        }
        void UpdateInstructions(bool userChange=false)
        {
            var value=instructions.Text;
            clearInstructions.IsEnabled=value.Length!=0;
            bool valid=true;
            try { value=Planner.NormalizeCustomInstructions(value); }
            catch(Planner.Failure) { valid=false;value=value.Replace("\r\n","\n"); }
            if(userChange) {
                ModelConfig saved;
                if(valid && value.Length==0 && prefs.Profiles.TryGetValue(editing,out saved) &&
                    !string.IsNullOrWhiteSpace(saved.CustomInstructions))cleared.Add(editing);
                else cleared.Remove(editing);
            }
            instructionCount.Text=value.Length+" / 1200";
            instructionCount.Foreground=Ui.B(valid?Ui.Soft:"#FFA999");
            string[] pending=ids.Where(id=>id!=editing && cleared.Contains(id))
                .Select(id=>(string)provider.Items[Array.IndexOf(ids,id)]).ToArray();
            clearNotice.Visibility=pending.Length==0?Visibility.Collapsed:Visibility.Visible;
            clearNotice.Text=pending.Length==0?"":L("保存时还会清空以下服务的自定义指令。","Saving will also clear custom instructions for these providers.")+
                "\n"+string.Join(L("、",", "),pending);
            error.Text="";
        }
        ModelConfig EditorProfile()
        {
            return new ModelConfig { Provider=editing,Endpoint=url.Text,Model=model.Text,Key=key.Password,
                SendImage=image.IsChecked==true,CustomInstructions=editing=="local"?"":instructions.Text };
        }
        void LoadProvider()
        {
            if(provider.SelectedIndex<0)return;
            string name=ids[provider.SelectedIndex];
            if(editing!=null && editing!="local")drafts[editing]=EditorProfile();
            editing=name;
            ModelConfig cfg;
            if(!drafts.TryGetValue(name,out cfg) && !prefs.Profiles.TryGetValue(name,out cfg))cfg=Planner.Defaults(name);
            loading=true;
            try {
                connection.Visibility=name=="local"?Visibility.Collapsed:Visibility.Visible;
                url.IsReadOnly=!(name=="compatible" || name=="lmstudio" || name=="ollama");
                SetEditor(url,cfg.Endpoint);
                SetEditor(model,cfg.Model);
                key.Password=cfg.Key??"";
                image.IsChecked=cfg.SendImage;
                SetEditor(instructions,name=="local"?"":cfg.CustomInstructions);
            } finally { loading=false; }
            UpdateInstructions();
        }
        void Save()
        {
            try {
                if(provider.SelectedIndex<0)throw new ArgumentException(L("请选择规划模型。","Choose a planner."));
                var cfg=EditorProfile();
                cfg.Model=cfg.Model.Trim();cfg.Endpoint=cfg.Endpoint.Trim();cfg.Key=cfg.Key.Trim();
                if (cfg.Provider != "local") {
                    try { cfg.CustomInstructions=Planner.NormalizeCustomInstructions(cfg.CustomInstructions); }
                    catch(Planner.Failure) {
                        instructions.Focus();instructions.BringIntoView();
                        throw new ArgumentException(L("自定义指令过长或含无效字符。","Custom instructions are too long or contain invalid characters."));
                    }
                    if (cfg.Model == "") throw new ArgumentException(L("请填写模型名称。","Enter a model ID."));
                    Planner.Destination(cfg);
                }
                string endpoint = whisper.Text.Trim(); Uri uri;
                if (endpoint.Length > 0 && (!Uri.TryCreate(endpoint, UriKind.Absolute, out uri) ||
                    !uri.IsLoopback || (uri.Scheme != "http" && uri.Scheme != "https") || uri.UserInfo.Length > 0))
                    throw new ArgumentException(L("语音只允许本机回环地址。","Speech requires a loopback URL."));
                prefs.Provider = cfg.Provider; prefs.Profiles[cfg.Provider] = cfg;
                // Only an explicit deletion crosses a provider switch. Copy
                // the saved profile verbatim, never another editor's draft.
                foreach(string id in cleared) {
                    if(id==cfg.Provider)continue;
                    var old=prefs.Profiles[id];
                    prefs.Profiles[id]=new ModelConfig { Provider=old.Provider,Endpoint=old.Endpoint,
                        Model=old.Model,Key=old.Key,SendImage=old.SendImage,CustomInstructions="" };
                }
                prefs.SetSpeechService(endpoint,asrModel.Text.Trim(),asrKey.Password,preferWindows.IsChecked==true);
                prefs.Locale = speech.SelectedIndex == 0 ? "zh-CN" : "en-US";
                prefs.Chinese = language.SelectedIndex == 0; prefs.Speak = speak.IsChecked == true;
                if(prefs.Bilingual)prefs.SelectLocalVoice(speech.SelectedIndex==0);
                prefs.Review = review.IsChecked == true; prefs.KeepHistory = history.IsChecked == true;
                prefs.AllowBridge = bridge.IsChecked == true;
                if (!prefs.KeepHistory) prefs.History.Clear();
                prefs.Write(); DialogResult = true;
            } catch(Exception ex) { error.Text = ex.Message; }
        }
    }
}
