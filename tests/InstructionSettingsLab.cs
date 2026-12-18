// Exercise the real modal editor with independent, in-memory profiles.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class InstructionFields
        {
            internal readonly Settings Dialog;
            internal readonly ComboBox Provider;
            internal readonly TextBox Endpoint,Model,Box;
            internal readonly TextBlock Count,Pending;
            internal readonly Button Clear,Save,Cancel;
            internal readonly PasswordBox Key;

            T Find<T>(string id) where T:FrameworkElement
            {
                return Elements(Dialog).OfType<T>().Single(x=>x.Name==id && AutomationProperties.GetAutomationId(x)==id);
            }
            internal InstructionFields(Settings dialog)
            {
                Dialog=dialog;
                Provider=Find<ComboBox>("PlannerProvider");
                Endpoint=Find<TextBox>("PlannerEndpoint");
                Model=Find<TextBox>("PlannerModel");
                Box=Find<TextBox>("CustomInstructions");
                Count=Find<TextBlock>("CustomInstructionsCount");
                Pending=Find<TextBlock>("PendingInstructionClears");
                Clear=Find<Button>("ClearCustomInstructions");
                Save=Find<Button>("SaveSettings");
                Cancel=Find<Button>("CancelSettings");
                Key=Elements(dialog).OfType<PasswordBox>().Single(b=>AutomationProperties.GetName(b)
                    .StartsWith(Ui.L("API 密钥","API key"),StringComparison.Ordinal));
            }
            internal void Select(string item)
            {
                Provider.SelectedItem=item;
                Dialog.UpdateLayout();
                Require(item.Equals(Provider.SelectedItem) && !Box.CanUndo && !Box.CanRedo,
                    "The provider did not change cleanly.");
            }
            internal void CheckText(string text)
            {
                Require(Box.Text.Replace("\r\n","\n")==text && Count.Text==text.Length+" / 1200" &&
                    Clear.IsEnabled==(text.Length!=0),"Wrong instruction value, count or clear state.");
            }
            internal void AssertCleared()
            {
                CheckText("");
                Require(!Box.CanUndo && !Box.CanRedo && !Box.Undo() && !Box.Redo() && Box.Text=="",
                    "An old instruction could be restored by undo or redo.");
            }
        }

        async Task EditInstructionDialog(Preferences draft,bool save,Func<InstructionFields,Task> edit)
        {
            Require(Preferences.Isolated && FixtureDesktop.PrivateWorker && draft!=prefs,
                "The settings test requires a private, disposable session.");
            var dialog=new Settings(draft,this);
            var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            dialog.Loaded+=async delegate {
                try {
                    await Task.Yield();
                    dialog.UpdateLayout();
                    var fields=new InstructionFields(dialog);
                    await edit(fields);
                    Require(Preferences.Isolated && dialog.IsVisible && dialog.DialogResult==null,
                        "The editor closed while changes were still pending.");
                    SwitchClick(save?fields.Save:fields.Cancel);
                    Require(!dialog.IsVisible,"A valid settings action failed to close the editor.");
                    finished.TrySetResult(true);
                } catch(Exception e) {
                    finished.TrySetException(e);
                    if(dialog.IsVisible)dialog.Close();
                }
            };
            bool accepted=dialog.ShowDialog()==true;
            Require(finished.Task.IsCompleted,"The modal editor exited before the fixture was complete.");
            await finished.Task;
            Require(accepted==save,"Unexpected settings dialog result.");
        }

        static bool InstructionVisible(FrameworkElement control,ScrollViewer view)
        {
            if(!control.IsVisible || control.ActualHeight<=0 || control.ActualWidth<=0 ||
                !control.IsArrangeValid || !view.IsAncestorOf(control))return false;
            var p=control.TranslatePoint(new Point(),view);
            return p.X>=-1 && p.Y>=-1 && p.X+control.ActualWidth<=view.ActualWidth+1 &&
                p.Y+control.ActualHeight<=view.ActualHeight+1;
        }

        async Task EditAndCancelInstructions(Preferences draft)
        {
            var old=draft.Profile();
            string original=old.CustomInstructions;
            string sample=L("先写结论，再给出依据。\n每条建议单独一行。",
                "Lead with the conclusion, then explain it.\nPut each suggestion on its own line.");
            await EditInstructionDialog(draft,true,async f=>{
                f.CheckText(original);
                Require(f.Box.AcceptsReturn && f.Box.TextWrapping==TextWrapping.Wrap &&
                    f.Box.VerticalScrollBarVisibility==ScrollBarVisibility.Auto &&
                    AutomationProperties.GetName(f.Box)==L("自定义指令","Custom instructions"),
                    "Missing localized multiline editor.");
                var view=Elements(f.Dialog).OfType<ScrollViewer>().Single(v=>v.IsAncestorOf(f.Box));
                view.ScrollToVerticalOffset(view.VerticalOffset+f.Box.TranslatePoint(new Point(),view).Y-210);
                await GuideWait(()=>view.VerticalOffset>0 && InstructionVisible(f.Box,view) &&
                    InstructionVisible(f.Count,view) && InstructionVisible(f.Clear,view),"Editor layout was clipped.");
                var limit=new string('x',1198)+"\ud83c\udf19";
                f.Box.Text=limit;
                f.CheckText(limit);
                f.Dialog.UpdateLayout();
                f.Box.ScrollToEnd();
                await GuideWait(()=>f.Box.VerticalOffset>0,"The instruction box could not scroll independently.");
                foreach(string invalid in new[]{limit+"x","sample\u202eend"}) {
                    f.Box.Text=invalid;
                    f.CheckText(invalid);
                    SwitchClick(f.Save);
                    Require(f.Dialog.IsVisible && f.Dialog.DialogResult==null && draft.Profile()==old &&
                        old.CustomInstructions==original && Elements(f.Dialog).OfType<TextBlock>().Any(t=>
                            t.IsVisible && t.Text==L("自定义指令过长或含无效字符。",
                            "Custom instructions are too long or contain invalid characters.")),
                        "Invalid instructions were accepted or rejected without feedback.");
                }
                f.Box.Text=sample.Replace("\n","\r\n");
                f.CheckText(sample);
                f.Box.ScrollToHome();
                await GuideWait(()=>f.Box.VerticalOffset==0 && InstructionVisible(f.Box,view) &&
                    InstructionVisible(f.Count,view) && InstructionVisible(f.Clear,view),"Edited instructions were clipped.");
                Ui.ToPng((FrameworkElement)f.Dialog.Content,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "settings-"+L("zh","en")+".png"),1.5);
            });
            var saved=draft.Profile();
            Require(saved!=old && saved.CustomInstructions==sample && old.CustomInstructions==original,
                "Saving failed to normalize line endings or edited the shared profile.");
            await EditInstructionDialog(draft,false,f=>{
                f.CheckText(sample);
                f.Box.Select(f.Box.Text.Length,0);
                f.Box.SelectedText="x";
                Require(f.Box.CanUndo && f.Box.Undo(),"Undo was unavailable during a normal edit.");
                f.CheckText(sample);
                SwitchClick(f.Clear);
                f.AssertCleared();
                f.Select("Ollama");
                Require(f.Pending.IsVisible,"The cleared provider was not disclosed.");
                return Task.FromResult(true);
            });
            Require(draft.Profile()==saved && saved.CustomInstructions==sample,"Cancel changed a saved profile.");
        }

        static bool SameInstructionProfile(ModelConfig actual,ModelConfig original,string text)
        {
            return actual.Provider==original.Provider && actual.Endpoint==original.Endpoint && actual.Model==original.Model &&
                actual.Key==original.Key && actual.SendImage==original.SendImage && actual.CustomInstructions==text;
        }

        async Task SwitchInstructionProfiles(Preferences draft)
        {
            var a=draft.Profile();
            var b=draft.Profiles["ollama"];
            string first=a.CustomInstructions,second=b.CustomInstructions;
            string compatible=L("兼容 OpenAI 的接口","OpenAI-compatible");
            string local=L("仅使用本地快捷指令","Local commands only");
            await EditInstructionDialog(draft,true,f=>{
                f.CheckText(first);
                f.Box.Text="Draft A";
                f.Select("Ollama");f.CheckText(second);
                f.Box.Text="Draft B";
                f.Select(compatible);f.CheckText("Draft A");
                f.Model.Text="changed-model";
                f.AssertCleared();
                Require(f.Key.Password==a.Key,"A model-only edit changed the provider key.");
                f.Model.Text=a.Model;f.AssertCleared();
                f.Box.Text="Destination A";
                f.Endpoint.Text="http://127.0.0.1:18499/v1";f.AssertCleared();
                f.Endpoint.Text=a.Endpoint;f.AssertCleared();
                Require(f.Key.Password=="","The old key returned with the endpoint.");
                f.Select(local);
                Require(!f.Box.IsVisible && f.Box.Text=="" && !f.Pending.IsVisible,
                    "Local commands inherited instructions or a draft-only reset became a saved deletion.");
                f.Select(compatible);f.AssertCleared();
                Require(f.Key.Password=="","Switching restored a cleared key.");
                f.Select("Ollama");f.CheckText("Draft B");
                Require(!f.Pending.IsVisible && f.Key.Password==b.Key && draft.Profile()==a &&
                    a.CustomInstructions==first && b.CustomInstructions==second,"A provider change leaked into the source.");
                return Task.FromResult(true);
            });
            Require(draft.Provider=="ollama" && SameInstructionProfile(draft.Profile(),b,"Draft B") &&
                draft.Profiles["compatible"]==a && a.CustomInstructions==first,
                "Saving another provider committed an automatic reset.");
            await EditInstructionDialog(draft,true,f=>{
                f.CheckText("Draft B");
                f.Select(compatible);f.CheckText(first);
                f.Endpoint.Text="http://127.0.0.1:18500/v1";
                f.Model.Text="unsaved-model";
                f.Key.Password="unsaved";
                f.Box.Text="Unsaved";
                SwitchClick(f.Clear);f.AssertCleared();
                f.Select("Ollama");f.CheckText("Draft B");
                Require(f.Pending.IsVisible && f.Pending.Text.Contains(compatible),"Missing pending deletion.");
                f.Select(compatible);f.AssertCleared();
                f.Select("Ollama");
                return Task.FromResult(true);
            });
            var cleared=draft.Profiles["compatible"];
            Require(cleared!=a && SameInstructionProfile(cleared,a,"") && a.CustomInstructions==first &&
                SameInstructionProfile(draft.Profile(),b,"Draft B"),"An explicit clear saved unrelated connection edits.");
            var active=draft.Profile();
            await EditInstructionDialog(draft,true,f=>{
                f.CheckText("Draft B");
                f.Box.SelectAll();f.Box.SelectedText="";
                f.Select(local);
                Require(!f.Box.IsVisible && f.Pending.IsVisible && f.Pending.Text.Contains("Ollama"),
                    "A manual deletion was lost when switching to local commands.");
                return Task.FromResult(true);
            });
            Require(draft.Provider=="local" && draft.Profile().CustomInstructions=="" &&
                SameInstructionProfile(draft.Profiles["ollama"],active,"") && active.CustomInstructions=="Draft B" &&
                draft.Profiles["compatible"]==cleared,"Manual deletion changed a different profile or its credentials.");
        }

        async Task InstructionSettingsLab(int id)
        {
            Require((id==1601 || id==1602) && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && !recording && !live && job==null && decision==null && !takeover.Armed,
                "Settings tests require an idle private desktop.");
            var source=new Preferences { Provider="compatible",Chinese=Ui.Chinese };
            foreach(string name in new[]{"compatible","ollama"}) {
                var profile=Planner.Defaults(name);
                profile.CustomInstructions=name=="compatible"?"Original A":"Original B";
                profile.SendImage=name=="compatible";
                profile.Key="fixture-"+name;
                source.Profiles[name]=profile;
            }
            var draft=source.SettingsDraft();
            labTimer.Start();
            if(id==1601)await EditAndCancelInstructions(draft);
            else await SwitchInstructionProfiles(draft);
            Require(Preferences.Isolated && source.Provider=="compatible" && source.Profile().CustomInstructions=="Original A" &&
                source.Profiles["ollama"].CustomInstructions=="Original B" && !recording && job==null &&
                decision==null && approvals==0 && !takeover.Armed,"The settings test mutated its source or started work.");
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Instruction settings case={0} lang={1} isolated=True saved=True",id,L("zh","en"));
        }
    }
}
