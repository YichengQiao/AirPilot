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
        internal Func<List<Target>> availableWindows = Desktop.Windows;
        readonly VoiceInput voice;
        Shortcuts shortcuts;
        readonly Takeover takeover = new Takeover();
        Forms.NotifyIcon tray;
        Border frame, prompt, targetPanel, footer;
        Button targetButton, send, mic, pin, mini, audio, handsFree, stopTask;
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

        public Cockpit(Preferences settings, bool demonstration = false, VoiceInput speech = null)
        {
            voice=speech ?? new VoiceInput();
            demo = demonstration; prefs = settings;
            if (prefs.KeepHistory) recent.AddRange(prefs.History);
            Ui.Style(this,476,"AirPilot"); Topmost = true;
            Height = Math.Min(ExpandedHeight,SystemParameters.WorkArea.Height-4); Ui.Place(this,true);
            Build();
            SourceInitialized += delegate {
                if (!demo) {
                    shortcuts = new Shortcuts(this,Toggle,HoldBegin,HoldEnd,QueueStop,takeover);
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
                    else if(job!=null || recording || liveSubmit!=null || decision!=null || choicesPending!=null) Stop();
                    else if (tracking!=null || trail!=null || watchingPicture!=null || (overlay!=null && overlay.IsVisible)) Unmark();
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
                if (calc != null) { calc.Dispose(); calc=null; }
                CancelOfflineSetup();
                voice.Dispose(); ReleaseOfflineSpeech(); Unmark();
            };
        }

        void QueueStop()
        {
            int sequence=dispatchSequence, generation=voiceGeneration;
            takeover.Interrupt();
            Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(delegate {
                if(sequence==dispatchSequence && (generation==voiceGeneration || liveSubmit!=null) && !quitting) Stop();
            }));
        }

        Action<bool> scrollComposer;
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
                if(e.Key==Key.Enter && Keyboard.Modifiers!=ModifierKeys.Shift) { e.Handled=true; Submit(true); }
            };
            input.TextChanged += delegate {
                EditDuringLiveInput();
                if(ListeningForCommands)System.Threading.Interlocked.Exchange(ref draftChangedAt,Stopwatch.GetTimestamp());
                if(input.Text.Length!=0) {
                    RetireTranscriptEdit();
                    TypeOverPreview();
                    if(PendingSpeech && !spokenTurn.Typed) {
                        spokenTurn.Typed=true;
                        ClearCommandCaption();
                        latestHint=null;
                        hintGeneration++;
                        ClearSpeechHint();
                    }
                }
                if(input.Text.Length==0)ForgetTypedEdit();
                if (placeholder!=null) placeholder.Visibility=input.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                if(send!=null)RefreshSend();
                if(windowSwitch!=null && input.Text.Length!=0)HidePicker();
            };
            placeholder=Ui.Txt(L("想让我做什么？","What would you like to do?"),14,Ui.Muted).Margin(2,0,0,0);
            placeholder.IsHitTestVisible=false;
            var edit=new Grid(); edit.Children.Add(input); edit.Children.Add(placeholder);
            var composer=new StackPanel();
            composer.Children.Add(BuildSpeechStrip());
            composer.Children.Add(edit.Margin(12,8,12,6));
            modelName=Ui.Txt("",12,Ui.Soft);
            var provider=Ui.Btn(Ui.Row(Ui.Icon("\uEA86",14,Ui.Violet).Margin(0,0,7,0),modelName,Ui.Icon("\uE70D",10,Ui.Soft).Margin(8,0,0,0)),
                Configure,Ui.Clear,Ui.Soft,32,6,L("模型与设置","Model settings"));
            modelName.MaxWidth=101;
            pin=Ui.Tool("\uE734",L("收藏当前指令","Favorite this command"),Favorite);
            audio=Ui.Tool("\uE994",L("语音菜单","Voice menu"),VoiceOptions);
            mic=Ui.Btn(Ui.Icon("\uE720"),null,"#33394F",Ui.Ink,34,0,L("按住说话  Ctrl + Alt + V","Hold to talk  Ctrl + Alt + V"));
            mic.Width=34;
            mic.PreviewMouseLeftButtonDown+=(s,e)=>{ e.Handled=true; mic.CaptureMouse(); HoldBegin(); };
            mic.PreviewMouseLeftButtonUp+=(s,e)=>{e.Handled=true; mic.ReleaseMouseCapture(); HoldEnd(); };
            mic.LostMouseCapture+=delegate { if(heldMic) HoldEnd(); };
            mic.Click+=delegate { if(recording) HoldEnd(); else HoldBegin(); };
            handsFree=Ui.Btn(null,ToggleListening,Ui.Panel,Ui.Mint,34,9);
            stopTask=Ui.Btn(Ui.Row(Ui.Icon("\uE71A",12,"#FFB6AD").Margin(0,0,6,0),
                Ui.Txt(L("停止任务","Stop task"),12,"#FFB6AD",true)),()=>StopCurrentTask(0),
                "#482D39",Ui.Ink,34,9,L("停止当前任务，继续聆听","Stop the current task and keep listening"));
            send=Ui.Btn(null,()=>Submit(CanSendDraft),Ui.Violet,Ui.Ground,34,0); send.Width=37;
            var actions=Ui.Row(pin,audio,mic.Margin(4,0,0,0),handsFree.Margin(6,0,0,0),stopTask.Margin(6,0,0,0),send.Margin(6,0,0,0));
            var toolbar=Ui.LineUp(provider,actions,new Border()).Margin(5,0,8,8);
            composer.Children.Add(toolbar);
            // During scrolling the panel may fit only above or below the
            // target. Keep the real input and send control in a single row.
            edit.ColumnDefinitions.Add(new ColumnDefinition());
            edit.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            scrollComposer=on=>{
                if(on) {
                    actions.Children.Remove(send);
                    Grid.SetColumn(send,1);
                    edit.Children.Add(send);
                    toolbar.Visibility=Visibility.Collapsed;
                    edit.Margin=new Thickness(12,5,6,5);
                    input.MaxHeight=32;
                    prompt.Visibility=Visibility.Visible;
                } else {
                    edit.Children.Remove(send);
                    actions.Children.Add(send);
                    toolbar.Visibility=Visibility.Visible;
                    edit.Margin=new Thickness(12,8,12,6);
                    input.MaxHeight=compact?26:70;
                }
            };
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
            if(watchingPicture!=null || tracking!=null || trail!=null)Unmark();
            TakeChoices();
            feed.Children.Clear();
            if(calc!=null && calc.Owns(target)) {
                feed.Children.Add(Ui.Txt(L("关联表格","Linked spreadsheet"),18,Ui.Ink,true).Margin(4,12,0,7));
                feed.Children.Add(Ui.Wrap(L("在 B1 和 B2 中输入普通数值，保持 B3 为空。先预览合计，再切到后台确认写入。",
                    "Enter numbers in B1 and B2, leaving B3 empty. Preview the total, then choose Background to approve the formula."),
                    13,Ui.Soft).Margin(4,0,4,12));
                Example("\uE80A",L("在 B3 用公式计算 B1 和 B2 的和","In B3, use a formula to add B1 and B2"),L("公式","Add"));
                Example("\uE80A",L("将 A1:A5 的和写入 A6","Sum A1:A5 into A6"),L("范围","Range"));
                feed.Children.Add(Ui.Wrap(L("要将合计填到其他应用，请先选择目标窗口，再输入「将表格 B1 和 B2 的和写入浏览器的标题」。",
                    "To send a total to a form, select the destination window first. Try “Put the sum of spreadsheet cells B1 and B2 into Title in the browser”."),
                    13,Ui.Soft).Margin(4,14,4,0));
                return;
            }
            var hero=new Grid { Height = 126 };
            hero.Children.Add(Ui.Horizon());
            var h=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            h.Children.Add(Ui.Txt(L("从一个窗口开始","Start with one window"),20,Ui.Ink,true));
            h.Children.Add(Ui.Txt(L("先看操作预览，再决定是否执行。","See each step before it runs."),12,"#D0D7F2").Margin(0,5,0,10));
            var practice = Ui.Btn(L("打开练习便笺   ↗","Try a practice note   ↗"),async ()=>await PracticeAsync(), "#E3E3FF","#252449",30,13);
            practice.HorizontalAlignment=HorizontalAlignment.Left;
            h.Children.Add(practice); hero.Children.Add(h.Margin(17,0,0,0));
            feed.Children.Add(hero.Margin(0,4,0,12));
            if(CanShowOfflineSpeech && target==null)AddOfflineEntry();
            feed.Children.Add(Ui.Txt(L("试试这些指令","Try a command"),12,Ui.Muted,true).Margin(4,0,0,5));
            Example("\uE7C9",L("高亮标题","Highlight Title"),L("标注","Point"));
            if(target!=null && target.Name=="msedge")
                Example("\uE721",L("滚动列表，找到送货备注","Scroll the list to Delivery notes"),
                    L("找字段","Find"),L("送货备注","Delivery notes"));
            Example("\uE8A9",L("带我填写表单","Walk me through this form"),L("分步指引","Guide"));
            Example("\uE70F",L("在标题填入周五例会，然后在备注填入十点","Fill Title with Review, then fill Notes with 10am"),L("多步","Steps"));
            Example("\uE74B",L("点击保存","Click Save"),L("点击","Click"));
            if(target!=null)Example("\uE9D9",L("等标题变化后，把新值填入备注","When Title changes, put the new value in Notes"),
                L("观察","Watch"));
        }
        void Example(string icon,string command,string kind,string replaceLabel=null)
        {
            var b=Ui.Btn(Ui.LineUp(Ui.Icon(icon,14,Ui.Violet).Margin(0,0,10,0),Ui.Txt(kind+"  ↗",11,Ui.Muted),Ui.Txt(command)),
                async delegate {
                    if(recording || job!=null) return;
                    string draft=input.Text;
                    if(replaceLabel!=null && draft.Length!=0) {
                        Notice(L("请先处理输入框里的指令。","Finish the current draft first."),true);
                        return;
                    }
                    if(target==null && !await PracticeAsync()) return;
                    if(input.Text!=draft || recording || job!=null) return;
                    input.Text=command; input.CaretIndex=input.Text.Length; input.Focus();
                    if(replaceLabel!=null) {
                        int start=command.LastIndexOf(replaceLabel,StringComparison.Ordinal);
                        if(start>=0)input.Select(start,replaceLabel.Length);
                    }
                },"#1C2030",Ui.Ink,36,11,command);
            b.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            feed.Children.Add(b.Margin(0,2,0,2));
        }
        void Refresh()
        {
            bool busy=job!=null;
            placeholder.Text=LiveInputActive ? L("键入会停止语音操作，按 Enter 发送","Type to end the voice action · Enter to send") :
                busy ? L("输入新指令，按 Enter 改口","Type a correction and press Enter") :
                live ? L("也可键入指令，按 Enter 发送","Or type a command and press Enter") : L("想让我做什么？","What would you like to do?");
            ShowTargetName(target);
            bool canSwitch=recording && live && !LiveInputActive && !heldMic;
            targetButton.IsHitTestVisible=(!busy && !recording) || canSwitch;
            string choose=canSwitch?L("暂停聆听并切换窗口","Pause listening and switch windows"):L("选择窗口","Choose window");
            targetButton.ToolTip=choose;
            AutomationProperties.SetName(targetButton,choose);
            modes.Root.IsHitTestVisible=!busy;
            modelName.Text=prefs.Provider=="local"?L("本地指令","Local commands"):prefs.Profile().Model;
            audio.ToolTip=offlineVoice==null?L("语音菜单","Voice menu"):OfflineStopped?OfflineStoppedMessage:
                L("离线语音 · SenseVoice","Offline speech · SenseVoice")+(offlineChinese?" · zh-CN":" · en-US");
            bool listening=recording && (dictation==null || !(dictation.Next??dictation).Released) &&
                (toggling==null || !toggling.Released);
            status.Text=toggling!=null?(listening?L("语音开关 · 仅一句","Voice toggle · One phrase"):
                L("正在核对复选框","Checking checkbox")):
                scrolling!=null?L("语音滚动 · 移动鼠标或按键结束","Voice scrolling · Move or type to end"):
                dictation!=null?(listening?(dictation.Continuous?L("两句听写 · 正在收音","Two phrases · Listening"):
                dictation.Total==2?(dictation.Number==1?L("正在收音 · 第 1 句","Listening · Phrase 1"):L("正在收音 · 第 2 句","Listening · Phrase 2")):
                L("实时听写 · 仅一句","Live dictation · One phrase")):
                L("正在核对听写结果","Checking dictation")):
                trail!=null?(recording?L("分步指引 · 正在聆听","Walkthrough · Listening"):
                    L("仅作指引 · 不操作窗口","Guidance only · no input")):
                watchingPicture!=null?(recording?L("跟踪图片中 · 正在聆听","Tracking picture · Listening"):
                L("正在本机跟踪图片","Tracking picture locally")):
                recording && windowPair!=null?L("正在聆听 · 已配对两个窗口","Listening · Two windows paired"):
                ListeningForCommands && mode=="preview"?L("语音已开启 · 仅预览","Voice on · Preview only"):
                recording?L("正在聆听","Listening"):busy?L("按停止可随时中断","Stop at any time"):
                target==null?L("尚未共享窗口","No window shared"):L("仅限所选窗口","Selected window only");
            RefreshListeningControls();
            mic.Background=Ui.B(listening?"#227C6F":"#33394F");
            if(shortcuts!=null) {
                bool watching=shortcuts.Watch(busy||recording||overlay!=null||tracking!=null||trail!=null||watchingPicture!=null||prefs.Speak);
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
        void Popup(string title,WindowSwitch keep=null)
        {
            if(job!=null || recording) return;
            CancelOfflineSetup();
            if(keep==null)EndWindowSwitch();
            else if(!CurrentSwitch(keep))return;
            if(watchingPicture!=null)Unmark();
            selectionGeneration++;
            StopInspect();
            Compact(false); picker=true; pop.Children.Clear(); page.Children[1].Visibility=Visibility.Visible;
            pop.Children.Add(Ui.LineUp(null,Ui.Tool("\uE711",L("返回","Back"),HidePicker),Ui.Txt(title,15,Ui.Ink,true)).Margin(2,0,0,7));
            ((ScrollViewer)page.Children[1]).ScrollToTop();
        }
        void HidePicker() { CancelOfflineSetup();EndWindowSwitch();StopInspect();picker=false; page.Children[1].Visibility=Visibility.Collapsed;pop.Children.Clear(); }
        async void Choose()
        {
            if(recording && live) { ChooseListeningWindow();return; }
            if(job!=null || recording) return;
            if(picker){HidePicker();return;}
            Popup(L("选择一个可见窗口","Choose one visible window"));
            ExampleMenu("\uE70B",L("新建练习便笺","New practice note"),async ()=>await PracticeAsync(),L("离线","Offline"));
            bool linked=calc!=null && calc.Alive, onSheet=linked && calc.Owns(target);
            if(!onSheet && (linked || CalcLink.Available))
                ExampleMenu("\uE80A",linked ? L("返回关联表格","Return to linked sheet") :
                    L("新建关联表格","New linked sheet"),async ()=>await OpenCalc(),"LibreOffice Calc");
            if(linked) ExampleMenu("\uE711",L("断开表格关联","Disconnect sheet"),DisconnectCalc,L("保留窗口","Keep open"));
            if(target!=null && !onSheet) ExampleMenu("\uE8C8",L("从另一个窗口复制字段","Copy a field from another window"),
                ChooseSource,L("仅本机","On device"));
            if(target!=null && !onSheet) ExampleMenu("\uE711",L("断开当前窗口","Disconnect window"),()=>Select(null));
            var host=pop.Children[0];
            try {
                var list=await Task.Run(availableWindows);
                if(!picker || pop.Children[0]!=host) return;
                foreach(var item in list) {
                    if(calc!=null && calc.Owns(item))continue;
                    var choice=item;
                    ExampleMenu("\uE737",WindowTitle(choice),()=>Select(choice),Short(choice.Name,14));
                }
            } catch(Exception e){HidePicker();Notice(e.Message,true);}
        }
        internal async Task<bool> PracticeAsync()
        {
            if(job!=null || recording || quitting) return false;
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
            selectionGeneration++;
            HidePicker(); target=value; previous=null; Unmark(); Welcome(); Refresh();
            input.Focus();
        }
        void SelectMode(string id)
        {
            if(job!=null)return;
            if(id!=mode) {
                ForgetTypedEdit();
                RetireTranscriptEdit();
                dispatchSequence++;
                ClearCommandCaption();
                TakeChoices();
                if(spokenTurn!=null)spokenTurn.Choices=null;
            }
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
            selectionGeneration++; HidePicker(); Unmark(); voice.Silence();
            var settings=prefs.SettingsDraft();
            if(new Settings(settings,this).ShowDialog()==true){
                if(settings.Locale!=prefs.Locale || settings.SpeechEndpoint!=prefs.SpeechEndpoint ||
                    settings.SpeechKey!=prefs.SpeechKey || settings.SpeechModel!=prefs.SpeechModel ||
                    settings.PreferWindowsSpeech!=prefs.PreferWindowsSpeech)ReleaseOfflineSpeech();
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
            if(on && (watchingPicture!=null || trail!=null))Unmark();
            if(on) HidePicker();
            bool expanding=compact && !on;
            compact=on;
            page.Visibility=on?Visibility.Collapsed:Visibility.Visible;
            // Reserve a full caption row without moving the stop controls
            // between utterances or growing a compact panel off screen.
            header.Margin(16,on?5:12,16,0);
            targetPanel.Margin(0,on?5:13,0,on?5:10);
            modes.Root.Margin(0,0,0,on?0:8);
            input.MaxHeight=on?26:70;
            if(on)Height=320;
            else if(expanding)ExpandPanel();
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
