using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Interop;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Forms = System.Windows.Forms;

namespace AirPilot
{
    internal sealed partial class Cockpit : Window
    {
        Preferences prefs;
        readonly VoiceInput voice = new VoiceInput();
        Shortcuts shortcuts;
        Forms.NotifyIcon tray;
        Border frame, prompt, targetPanel, footer;
        Button targetButton, send, mic, pin, mini, audio;
        TextBlock status, targetName, modelName, placeholder, stopLabel;
        TextBox input;
        Grid page;
        DockPanel body;
        ScrollViewer scroller;
        StackPanel feed, pop, header;
        UniformModes modes;
        Target target;
        Step previous;
        CancellationTokenSource job;
        Overlay overlay;
        bool compact, recording, live, quitting, picker, heldMic;
        volatile int voiceGeneration;
        int selectionGeneration;
        string mode = "preview", lastTyped = "";
        TaskCompletionSource<bool> decision;
        readonly bool demo;
        readonly List<string> recent = new List<string>();
        static string L(string z,string e) { return Ui.L(z,e); }
        static string Short(string text, int n) { return text != null && text.Length > n ? text.Substring(0,n-1)+"…" : text ?? ""; }

        public Cockpit(Preferences settings, bool demonstration = false)
        {
            demo = demonstration; prefs = settings;
            if (prefs.KeepHistory) recent.AddRange(prefs.History);
            Ui.Style(this,476,"AirPilot"); Topmost = true;
            Height = Math.Min(613,SystemParameters.WorkArea.Height-4); Ui.Place(this,true);
            Build();
            SourceInitialized += delegate {
                if (!demo) {
                    shortcuts = new Shortcuts(this,Toggle,HoldBegin,HoldEnd,Stop);
                    tray = new Forms.NotifyIcon { Text = "AirPilot", Icon = System.Drawing.Icon.ExtractAssociatedIcon(
                        System.Reflection.Assembly.GetExecutingAssembly().Location), Visible = true };
                    tray.MouseClick += (s,e) => { if (e.Button==Forms.MouseButtons.Left) Reveal(); };
                    RefreshTray();
                    if (!shortcuts.TalkReady || !shortcuts.ToggleReady)
                        Notice(L("快捷键被占用，请使用窗口中的按钮。","A shortcut is in use. Use the on-screen controls."),true);
                    ConfigureBridge();
                }
            };
            BindVoice();
            PreviewKeyDown += (s,e) => {
                if (e.Key == Key.Escape) {
                    if (picker) HidePicker();
                    else if(job!=null || recording || decision!=null) Stop();
                    else if (overlay!=null && overlay.IsVisible) {CancelDraft();Unmark();}
                    else if (input.Text.Length>0) input.Clear();
                    else Minimize();
                    e.Handled=true;
                }
            };
            Closing += (s,e) => { if(!quitting) { e.Cancel=true; Minimize(); } };
            Closed += delegate {
                if (shortcuts != null) shortcuts.Dispose();
                if (tray != null) { tray.Visible=false; tray.Dispose(); }
                if (bridge != null) bridge.Dispose();
                voice.Dispose(); Unmark();
            };
        }

        void Build()
        {
            Ui.Chinese = prefs.Chinese;
            var root = new DockPanel();
            frame=Ui.Shell(root);
            Content=frame;
            header = new StackPanel().Margin(16,12,16,0);
            var brand = Ui.Row(Ui.Logo(29),Ui.Txt("AirPilot",19,Ui.Ink,true).Margin(8,0,0,1));
            Ui.Draggable(this,brand);
            mini=Ui.Tool("\uE73F",L("精简视图","Compact view"),()=>Compact(!compact));
            var tools=Ui.Row(Ui.Tool("\uE81C",L("历史与收藏","History & favorites"),History),
                Ui.Tool("\uE713",L("设置","Settings"),Configure),mini,
                Ui.Tool("\uE921",L("收起至托盘","Hide in tray"),Minimize),
                Ui.Tool("\uE711",L("退出 AirPilot","Exit AirPilot"),Quit));
            var bar=Ui.LineUp(brand,tools,new Border { Background=Brushes.Transparent });
            Ui.Draggable(this,bar); header.Children.Add(bar);
            targetName=Ui.Txt("",13,Ui.Ink,true);
            var scope=Ui.LineUp(Ui.Icon("\uE737",15,Ui.Mint).Margin(1,0,10,0),
                Ui.Icon("\uE70D",11,Ui.Soft).Margin(7,0,1,0),targetName);
            targetButton=Ui.Btn(scope,Choose,"#23273A",Ui.Ink,40,12,L("选择窗口","Choose window"));
            targetButton.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            var watch=Ui.Btn(Ui.Icon("\uE7B3",16,Ui.Mint),Inspect,"#223339",Ui.Ink,40,13,L("本机窗口实况与控件","Live window & controls"));
            targetPanel=Ui.Box(Ui.LineUp(null,watch.Margin(7,0,0,0),targetButton),Ui.Clear,10).Margin(0,13,0,10);
            header.Children.Add(targetPanel);
            modes = new UniformModes(SelectMode);
            header.Children.Add(modes.Root.Margin(0,0,0,8)); modes.Mark(mode);
            DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
            var bottom = new StackPanel().Margin(16,6,16,10);
            input=Ui.Edit(L("输入指令","Enter a command")); input.FontSize=15;
            input.MaxLength=4000; input.TextWrapping=TextWrapping.Wrap; input.AcceptsReturn=true;
            input.MaxHeight=70; input.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            input.PreviewKeyDown += (s,e) => {
                if(e.Key==Key.Enter && Keyboard.Modifiers!=ModifierKeys.Shift) { e.Handled=true; Submit(); }
            };
            input.TextChanged += delegate {
                if (placeholder!=null) placeholder.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                DraftChanged();
            };
            placeholder=Ui.Txt(L("想让我做什么？","What would you like to do?"),14,Ui.Muted).Margin(2,0,0,0);
            placeholder.IsHitTestVisible=false;
            var edit=new Grid(); edit.Children.Add(input); edit.Children.Add(placeholder);
            var composer=new StackPanel(); composer.Children.Add(edit.Margin(12,8,12,6));
            modelName=Ui.Txt("",12,Ui.Soft);
            var provider=Ui.Btn(Ui.Row(Ui.Icon("\uEA86",14,Ui.Violet).Margin(0,0,7,0),modelName,Ui.Icon("\uE70D",10,Ui.Soft).Margin(8,0,0,0)),
                Configure,Ui.Clear,Ui.Soft,32,6,L("模型与设置","Model settings"));
            modelName.MaxWidth=128;
            pin=Ui.Tool("\uE734",L("收藏当前指令","Favorite this command"),Favorite);
            audio=Ui.Tool("\uE994",L("语音菜单","Voice menu"),VoiceOptions);
            mic=Ui.Btn(Ui.Icon("\uE720"),null,"#33394F",Ui.Ink,34,0,L("按住说话  Ctrl + Alt + V","Hold to talk  Ctrl + Alt + V"));
            mic.Width=34;
            mic.PreviewMouseLeftButtonDown+=(s,e)=>{ e.Handled=true; mic.CaptureMouse(); HoldBegin(); };
            mic.PreviewMouseLeftButtonUp+=(s,e)=>{e.Handled=true; mic.ReleaseMouseCapture(); HoldEnd(); };
            mic.LostMouseCapture+=delegate { if(heldMic) HoldEnd(); };
            mic.Click+=delegate { if(recording) HoldEnd(); else HoldBegin(); };
            send=Ui.Btn(null,Submit,Ui.Violet,Ui.Ground,34,0,L("发送或停止","Send or stop")); send.Width=37;
            composer.Children.Add(Ui.LineUp(provider,Ui.Row(pin,audio,mic.Margin(4,0,7,0),send),new Border()).Margin(5,0,8,8));
            prompt=Ui.Box(composer,"#1D2131",14,"#484F6C"); bottom.Children.Add(prompt);
            input.GotKeyboardFocus+=delegate{prompt.BorderBrush=Ui.B("#8989CE");};
            input.LostKeyboardFocus+=delegate{prompt.BorderBrush=Ui.B("#484F6C");};
            status=Ui.Txt("",11,Ui.Muted);
            stopLabel=Ui.Txt("Esc × 2   "+L("停止","Stop"),11,Ui.Muted);
            bottom.Children.Add(Ui.LineUp(Ui.Icon("\uE72E",11,Ui.Mint).Margin(0,0,6,0),stopLabel,status).Margin(4,8,4,0));
            footer=Ui.Box(bottom,Ui.Clear,0);
            DockPanel.SetDock(footer,Dock.Bottom); root.Children.Add(footer);
            page=new Grid(); root.Children.Add(page);
            body=new DockPanel(); page.Children.Add(body);
            feed=new StackPanel().Margin(18,2,18,2);
            scroller=new ScrollViewer { Content=feed, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
            body.Children.Add(scroller);
            pop=new StackPanel().Margin(17,1,17,8);
            page.Children.Add(new ScrollViewer { Content=pop,Background=Ui.B(Ui.Ground),Visibility=Visibility.Collapsed,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled });
            picker=false;
            Welcome(); Refresh();
        }

        void Welcome()
        {
            feed.Children.Clear();
            var hero=new Grid { Height = 126 };
            hero.Children.Add(Ui.Horizon());
            var h=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            h.Children.Add(Ui.Txt(L("从一个窗口开始","Start with one window"),20,Ui.Ink,true));
            h.Children.Add(Ui.Txt(L("先看操作预览，再决定是否执行。","See each step before it runs."),12,"#D0D7F2").Margin(0,5,0,10));
            var practice = Ui.Btn(L("打开练习便笺   ↗","Try a practice note   ↗"),async ()=>await PracticeAsync(), "#E3E3FF","#252449",30,13);
            practice.HorizontalAlignment=HorizontalAlignment.Left;
            h.Children.Add(practice); hero.Children.Add(h.Margin(17,0,0,0));
            feed.Children.Add(hero.Margin(0,4,0,12));
            feed.Children.Add(Ui.Txt(L("试试这些指令","Try a command"),12,Ui.Muted,true).Margin(4,0,0,5));
            Example("\uE7C9",L("高亮标题","Highlight Title"),L("标注","Point"));
            Example("\uE70F",L("在标题填入周五例会","Fill Title with Weekly review"),L("填写","Fill"));
            Example("\uE8FD",L("在标题填入周五例会，然后在备注填入十点，然后点击保存",
                "Fill Title with Weekly review, then fill Notes with 10 AM, then click Save"),L("多步","Steps"));
        }
        void Example(string icon,string command,string kind)
        {
            var b=Ui.Btn(Ui.LineUp(Ui.Icon(icon,14,Ui.Violet).Margin(0,0,10,0),Ui.Txt(kind+"  ↗",11,Ui.Muted),Ui.Txt(command)),
                async delegate {
                    if(recording || job!=null) return;
                    string draft=input.Text;
                    if(target==null && !await PracticeAsync()) return;
                    if(input.Text!=draft || recording || job!=null) return;
                    input.Text=command; input.CaretIndex=input.Text.Length; input.Focus();
                },"#1C2030",Ui.Ink,36,11,command);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            feed.Children.Add(b.Margin(0,2,0,2));
        }
        void Refresh()
        {
            bool busy=job!=null;
            targetName.Text=target==null ? L("选择要协助的窗口","Choose a window") : target.Title;
            targetButton.IsHitTestVisible=!busy && !recording; modes.Root.IsHitTestVisible=!busy;
            modelName.Text=prefs.Provider=="local"?L("本地指令","Local commands"):prefs.Profile().Model;
            status.Text=recording?L("正在聆听","Listening"):busy?L("按停止可随时中断","Stop at any time"):
                target==null?L("尚未共享窗口","No window shared"):L("仅限所选窗口","Selected window only");
            send.Content=Ui.Icon(busy || recording ? "\uE71A":"\uE74A",16,Ui.Ground);
            send.Background=Ui.B(busy||recording?"#FF9C9C":Ui.Violet);
            mic.Background=Ui.B(recording?"#227C6F":"#33394F");
            if(shortcuts!=null) {
                bool watching=shortcuts.Watch(busy||recording||overlay!=null||prefs.Speak);
                stopLabel.Text=watching ? "Esc × 2   "+L("停止","Stop") :
                    L("请使用停止按钮","Use the Stop button");
            }
        }
        void ExampleMenu(string glyph,string title,Action click,string description = "")
        {
            var b=Ui.Btn(Ui.LineUp(Ui.Icon(glyph,14,Ui.Violet).Margin(0,0,10,0),
                Ui.Txt(description,11,Ui.Muted).Margin(9,0,1,0),Ui.Txt(title)),click,Ui.Panel,Ui.Ink,39,12,title);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            pop.Children.Add(b.Margin(0,0,0,5));
        }
        void Popup(string title)
        {
            if(job!=null || recording) return;
            CancelDraft();
            selectionGeneration++;
            StopInspect();
            Compact(false); picker=true; pop.Children.Clear(); page.Children[1].Visibility=Visibility.Visible;
            pop.Children.Add(Ui.LineUp(null,Ui.Tool("\uE711",L("返回","Back"),HidePicker),Ui.Txt(title,15,Ui.Ink,true)).Margin(2,0,0,7));
            ((ScrollViewer)page.Children[1]).ScrollToTop();
        }
        void HidePicker() { StopInspect();picker=false; page.Children[1].Visibility=Visibility.Collapsed;pop.Children.Clear(); }
        async void Choose()
        {
            if(job!=null || recording) return;
            if(picker){HidePicker();return;}
            Popup(L("选择一个可见窗口","Choose one visible window"));
            ExampleMenu("\uE70B",L("新建练习便笺","New practice note"),async ()=>await PracticeAsync(),L("离线","Offline"));
            if(target!=null) ExampleMenu("\uE711",L("断开当前窗口","Disconnect window"),()=>Select(null));
            var host=pop.Children[0];
            try {
                var list=await Task.Run(()=>Desktop.Windows());
                if(!picker || pop.Children[0]!=host) return;
                foreach(var item in list) {
                    var choice=item;
                    ExampleMenu("\uE737",choice.Title,()=>Select(choice),Short(choice.Name,14));
                }
            } catch(Exception e){HidePicker();Notice(e.Message,true);}
        }
        internal async Task<bool> PracticeAsync()
        {
            if(job!=null || recording || quitting) return false;
            CancelDraft();
            HidePicker();
            int generation=++selectionGeneration;
            try {
                using(var app=Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,
                    "--practice "+(Ui.Chinese?"zh":"en")) { UseShellExecute=false })) {
                    var id=app.Id;
                    long born=app.StartTime.ToUniversalTime().Ticks;
                    for(int i=0;i<50;i++) {
                        await Task.Delay(100);
                        if(generation!=selectionGeneration || app.HasExited) return false;
                        var candidate=await Task.Run(()=>Desktop.Windows().FirstOrDefault(w=>w.Pid==id && w.Born==born));
                        if(generation!=selectionGeneration || quitting || job!=null || recording || app.HasExited) return false;
                        if(candidate!=null){ Select(candidate); Reveal(); return true; }
                    }
                }
                Notice(L("未找到练习窗口，请重新选择。","Select the practice window manually."),true);
            } catch(Exception e){Notice(e.Message,true);}
            return false;
        }
        internal void Select(Target value)
        {
            if(job!=null || recording) return;
            CancelDraft();
            selectionGeneration++;
            HidePicker(); target=value; previous=null; Unmark(); Welcome(); Refresh();
            input.Focus();
        }
        void SelectMode(string id)
        {
            if(job!=null)return;
            CancelDraft();
            mode=id; modes.Mark(id); HidePicker(); Unmark(); Refresh();
            status.Text=mode=="preview"?L("只预览，不执行","Plans only · no input"):
                mode=="guide"?L("标注与讲解，不执行","Point & explain only"):
                mode=="drive"?L("前台操作 · 移动鼠标可中断","Foreground · move mouse to stop"):
                L("后台操作 · 不移动鼠标","Background · pointer stays put");
        }

        void History()
        {
            if(job!=null||recording) return;
            Popup(L("收藏与历史","Favorites & history"));
            ExampleMenu("\uE777",L("返回示例","Show examples"),()=>{ HidePicker(); Welcome(); });
            foreach(string text in prefs.Pins)
            {
                string value=text;
                ExampleMenu("\uE735",text,()=>Use(value),L("收藏","Saved"));
            }
            foreach(string text in recent) { string value=text; ExampleMenu("\uE81C",text,()=>Use(value)); }
            if(recent.Count>0) ExampleMenu("\uE894",L("清除请求历史","Clear history"),()=>{
                var draft=prefs.SettingsDraft();
                draft.History.Clear();
                try { draft.Write(); }
                catch(Exception e){ HidePicker(); Notice(e.Message,true); return; }
                prefs=draft; recent.Clear(); previous=null; lastTyped=""; Welcome(); History();
            });
            else pop.Children.Add(Ui.Wrap(L("用星标收藏常用请求。历史默认只在本次打开期间保留。","Star a request to save it. History stays in this session by default."),12,Ui.Muted).Margin(0,9,0,0));
        }
        void Use(string text) { HidePicker(); input.Text=text; input.CaretIndex=text.Length; input.Focus(); }
        void Favorite()
        {
            if(job!=null || recording)return;
            HidePicker();
            string value=input.Text.Trim().Length>0?input.Text.Trim():lastTyped;
            if(value.Length==0){History();return;}
            var draft=prefs.SettingsDraft();
            bool removed=draft.Pins.Remove(value);
            if(!removed){ draft.Pins.Insert(0,value); draft.Pins=draft.Pins.Take(20).ToList(); }
            try { draft.Write(); }
            catch(Exception e){ Notice(e.Message,true); return; }
            prefs=draft;
            status.Text=removed?L("已移除收藏","Removed from favorites"):L("已在本机加密收藏","Saved locally · encrypted");
        }
        void Configure()
        {
            if(job!=null || recording) return;
            CancelDraft();
            selectionGeneration++; HidePicker(); Unmark(); voice.Silence();
            var settings=prefs.SettingsDraft();
            if(new Settings(settings,this).ShowDialog()==true){
                prefs=settings;
                string draft=input.Text; Compact(false);
                Build(); input.Text=draft; RefreshTray(); ConfigureBridge();
            }
        }
        void RefreshTray()
        {
            if(tray==null) return;
            if(tray.ContextMenuStrip!=null) tray.ContextMenuStrip.Dispose();
            var menu=new Forms.ContextMenuStrip();
            menu.Items.Add(L("打开 AirPilot","Open AirPilot"), null,(s,e)=>Reveal());
            menu.Items.Add(L("停止","Stop"),null,(s,e)=>Stop());
            menu.Items.Add(L("设置","Settings"),null,(s,e)=>{Reveal(); Configure();});
            menu.Items.Add(L("退出","Quit"),null,(s,e)=>Quit());
            tray.ContextMenuStrip=menu;
        }
        void Compact(bool on)
        {
            if(on && (decision!=null||job!=null))return;
            if(on) HidePicker();
            compact=on;
            page.Visibility=on?Visibility.Collapsed:Visibility.Visible;
            input.MaxHeight=on?26:70;
            Height=on?320:Math.Min(613,SystemParameters.WorkArea.Height-4);
            if(Top+Height>SystemParameters.WorkArea.Bottom && Top >= SystemParameters.WorkArea.Top &&
                Left >= SystemParameters.WorkArea.Left && Left<SystemParameters.WorkArea.Right)
                Top=Math.Max(SystemParameters.WorkArea.Top,SystemParameters.WorkArea.Bottom-Height);
            mini.Content=Ui.Icon(on?"\uE740":"\uE73F",15,Ui.Soft);
        }
        void Reveal() { Show(); Activate(); input.Focus(); }
        void Toggle() { if(IsVisible && IsActive && job==null && !recording)Minimize(); else Reveal(); }
        void Minimize(){ Stop(); HidePicker(); Hide(); }
        internal void Quit(){ quitting=true; Stop(); Close(); }
    }

    internal sealed class UniformModes
    {
        public readonly Border Root;
        readonly Dictionary<string,Button> tabs=new Dictionary<string,Button>();
        public UniformModes(Action<string> choose)
        {
            var g=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=4};
            var names=Ui.Chinese?new[]{"预览","后台","接管","指引"}:new[]{"Preview","Background","Drive","Guide"};
            var tips=Ui.Chinese?new[]{"查看下一步，不写入","在目标窗口后台操作","前台键鼠操作，逐步授权","高亮控件和讲解"}:
                new[]{"See the next step without input","Work without moving the pointer","Approve foreground keyboard and mouse actions","Highlight & explain"};
            int i=0;
            foreach(string id in new[]{"preview","background","drive","guide"}) {
                var key=id;
                var button=Ui.Btn(names[i],()=>choose(key),Ui.Clear,Ui.Muted,31,1,tips[i]);
                button.FontSize=12.5; tabs.Add(id,button); g.Children.Add(button); i++;
            }
            Root=Ui.Box(g,"#0E111B",11); Root.Padding=new Thickness(3);
        }
        public void Mark(string id)
        {
            foreach(var t in tabs) {
                t.Value.Background=Ui.B(t.Key==id?"#343451":Ui.Clear);
                t.Value.Foreground=Ui.B(t.Key==id?"#DEDEFF":Ui.Muted);
                t.Value.FontWeight=t.Key==id?FontWeights.SemiBold:FontWeights.Normal;
            }
        }
    }
}
