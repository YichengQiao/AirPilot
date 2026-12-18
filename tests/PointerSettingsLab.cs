// A modal settings draft and a WPF illustration. No device input or desktop capture.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static T SpeedControl<T>(Settings window,string name) where T:FrameworkElement
        {
            return Elements(window).OfType<T>().Single(x=>x.Name==name && AutomationProperties.GetAutomationId(x)==name);
        }

        internal async Task PointerSettingsLab(int id)
        {
            Require((id==1701 || id==1702) && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && !recording && !live && job==null && decision==null && !takeover.Armed,
                "Pointer settings require an idle private fixture.");
            var profile=Planner.Defaults("compatible");
            profile.CustomInstructions="Fixture only";
            var json=new JavaScriptSerializer();
            var legacy=json.Serialize(new { Provider="compatible",Chinese=Ui.Chinese,KeepHistory=true,
                Profiles=new { compatible=profile },History=new[]{"Sample"},Pins=new[]{"Pinned"} });
            var source=Preferences.FromJson(legacy);
            Require(source.MouseSpeed==PointerSpeed.Fast && source.Profile().CustomInstructions=="Fixture only",
                "Loading old settings changed the default speed or another field.");
            var draft=source.SettingsDraft();
            labTimer.Start();
            if(id==1701) {
                foreach(string invalid in new[]{"-1","99","null","true","\"unexpected\""}) {
                    var p=Preferences.FromJson(legacy.Substring(0,legacy.Length-1)+",\"MouseSpeed\":"+invalid+"}");
                    Require(p.MouseSpeed==PointerSpeed.Slow && p.Profile().CustomInstructions=="Fixture only" &&
                        p.History.Single()=="Sample","An invalid speed was not isolated from unrelated settings.");
                }
                await EditInstructionDialog(draft,false,f=>{
                    var menu=SpeedControl<ComboBox>(f.Dialog,"PointerSpeed");
                    Require(menu.SelectedIndex==0 && menu.Items.Cast<string>().SequenceEqual(
                        new[]{L("快","Fast"),L("常规","Normal"),L("慢","Slow")}) &&
                        AutomationProperties.GetName(menu)==L("接管时的鼠标速度","Mouse speed in Drive"),
                        "Unexpected speed labels or selection.");
                    menu.SelectedIndex=1;menu.SelectedIndex=2;
                    Require(draft.MouseSpeed==PointerSpeed.Fast && !f.Dialog.SpeedPreviewRunning,
                        "Changing selection started a preview or committed a pending edit.");
                    return Task.FromResult(true);
                });
                Require(draft.MouseSpeed==PointerSpeed.Fast,"Cancel persisted a pending speed.");
                foreach(var choice in new[]{PointerSpeed.Normal,PointerSpeed.Slow,PointerSpeed.Fast}) {
                    await EditInstructionDialog(draft,true,f=>{
                        var menu=SpeedControl<ComboBox>(f.Dialog,"PointerSpeed");
                        Require(menu.SelectedIndex==(int)draft.MouseSpeed,"Saved speed was not restored.");
                        menu.SelectedIndex=(int)choice;
                        return Task.FromResult(true);
                    });
                    Require(draft.MouseSpeed==choice,"Saving did not commit the selected speed.");
                    draft=Preferences.FromJson(json.Serialize(draft));
                    Require(draft.MouseSpeed==choice && draft.Profile().CustomInstructions=="Fixture only" &&
                        draft.History.Single()=="Sample" && draft.Pins.Single()=="Pinned",
                        "The speed or another setting changed during serialization.");
                }
                draft.MouseSpeed=(PointerSpeed)99;
                await EditInstructionDialog(draft,true,f=>{
                    Require(SpeedControl<ComboBox>(f.Dialog,"PointerSpeed").SelectedIndex==2,
                        "An unknown in-memory speed did not select Slow.");
                    return Task.FromResult(true);
                });
                Require(draft.MouseSpeed==PointerSpeed.Slow,"An invalid speed survived Save.");
            } else await PointerPreviewLab(draft);
            Require(source.MouseSpeed==PointerSpeed.Fast && Preferences.Isolated && !recording &&
                job==null && decision==null && approvals==0 && !takeover.Armed && !LiveInputActive,
                "The settings fixture changed its source or started work.");
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Pointer settings case={0} lang={1} isolated=True preview={2}",id,L("zh","en"),id==1702);
        }

        async Task PointerPreviewLab(Preferences draft)
        {
            Settings dialog=null;
            TranslateTransform position=null;
            await EditInstructionDialog(draft,false,async f=>{
                dialog=f.Dialog;
                var menu=SpeedControl<ComboBox>(dialog,"PointerSpeed");
                var play=SpeedControl<Button>(dialog,"PreviewPointerSpeed");
                var track=SpeedControl<Grid>(dialog,"PointerSpeedTrack");
                var icon=SpeedControl<System.Windows.Shapes.Path>(dialog,"PointerSpeedIcon");
                var timing=SpeedControl<TextBlock>(dialog,"PointerSpeedTiming");
                var phase=SpeedControl<TextBlock>(dialog,"PointerSpeedPhase");
                var help=SpeedControl<TextBlock>(dialog,"PointerSpeedHelp");
                var view=Elements(dialog).OfType<ScrollViewer>().Single(v=>v.IsAncestorOf(track));
                position=(TranslateTransform)icon.RenderTransform;
                var controls=new FrameworkElement[]{menu,play,track,icon,timing,phase,help};
                view.ScrollToVerticalOffset(view.VerticalOffset+track.TranslatePoint(new Point(),view).Y-125);
                await GuideWait(()=>view.VerticalOffset>0 && controls.All(c=>InstructionVisible(c,view)),
                    "The speed controls did not fit in the settings viewport.");
                Require(AutomationProperties.GetName(play)==L("预览速度","Preview speed") &&
                    !string.IsNullOrEmpty(AutomationProperties.GetHelpText(play)) && track.ActualWidth>120 &&
                    !icon.IsHitTestVisible && position.X==0 && !dialog.SpeedPreviewRunning,
                    "The speed preview was inaccessible or started automatically.");
                foreach(var choice in new[]{PointerSpeed.Fast,PointerSpeed.Normal,PointerSpeed.Slow}) {
                    menu.SelectedIndex=(int)choice;
                    int travel=PointerPace.TravelMs(choice,720),hover=PointerPace.HoverMs(choice);
                    Require(timing.Text=="720 px  ·  "+L("移动 ","Move ")+travel+" ms  ·  "+L("停留 ","Pause ")+hover+" ms" &&
                        position.X==0 && play.IsEnabled,"Preview timing or starting position did not match the selection.");
                    SwitchClick(play);
                    Require(dialog.SpeedPreviewRunning && !play.IsEnabled,"The local animation did not start.");
                    if(choice==PointerSpeed.Fast) {
                        Require(position.X==track.ActualWidth && phase.Text==L("停留中","Pausing"),
                            "Fast did not use the immediate arrival and original pause.");
                    } else {
                        await GuideWait(()=>position.X>track.ActualWidth*.25 && position.X<track.ActualWidth,
                            "No intermediate pointer position was rendered.");
                        Require(phase.Text==L("移动中","Moving") && InstructionVisible(icon,view),
                            "The pointer left the preview while moving.");
                    }
                    if(choice==PointerSpeed.Slow) {
                        Ui.ToPng((FrameworkElement)dialog.Content,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                            "settings-speed-"+L("zh","en")+".png"),1.5);
                        menu.SelectedIndex=0;
                        await Task.Delay(80);
                        Require(!dialog.SpeedPreviewRunning && position.X==0 && play.IsEnabled &&
                            phase.Text==L("待预览","Ready"),"A previous animation survived a speed change.");
                        break;
                    }
                    await GuideWait(()=>!dialog.SpeedPreviewRunning && play.IsEnabled && phase.Text==L("已到达","Done") &&
                        controls.All(c=>InstructionVisible(c,view)),
                        "The preview did not settle.");
                    Require(position.X==track.ActualWidth,
                        "The completed pointer or the timing labels were clipped.");
                }
                menu.SelectedIndex=2;
                SwitchClick(play);
                Require(dialog.SpeedPreviewRunning,"The close test requires an active preview.");
            });
            double closed=position.X;
            await Task.Delay(100);
            Require(!dialog.SpeedPreviewRunning && !dialog.IsVisible && position.X==closed &&
                draft.MouseSpeed==PointerSpeed.Fast,"A closed preview kept running or persisted its selection.");
        }
    }
}
