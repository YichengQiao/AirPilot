using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    public static partial class Desktop
    {
        static bool PairedBrowser(Shot scene)
        {
            return string.Equals(scene.Target.Name,"msedge",StringComparison.OrdinalIgnoreCase) ||
                string.Equals(scene.Target.Name,"chrome",StringComparison.OrdinalIgnoreCase);
        }

        // A window title can stay the same while Edge replaces the document.
        // Never start a review against a toolbar, an orphaned renderer or a
        // partial tree. Use only this capture, including at the write guard.
        internal static bool PairedPageReady(Shot scene)
        {
            Frame frame;
            if(!Frames.TryGetValue(scene,out frame) || frame.Incomplete)return false;
            if(!PairedBrowser(scene))return true;
            if(frame.SelectedBrowserTab<=0 || frame.NoArtwork || frame.Caption!=scene.Target.Title)return false;
            var tab=scene.Nodes.FirstOrDefault(n=>n.Id==frame.SelectedBrowserTab && n.Role=="tabitem");
            if(tab==null || string.IsNullOrEmpty(tab.RuntimeKey) || !frame.Pages.Contains("tab:"+tab.RuntimeKey))return false;
            var docs=scene.Nodes.Where(n=>n.Role=="document").Take(2).ToArray();
            if(docs.Length!=1 || frame.Pages.Count(p=>p.StartsWith("doc:",StringComparison.Ordinal))!=1)return false;
            var doc=docs[0];
            return !doc.Editable && !doc.ValueClipped && !string.IsNullOrEmpty(doc.RuntimeKey) &&
                DriveOrigin(doc.Value)!=null && doc.ValueHash==Convert.ToBase64String(Digest(doc.Value)) &&
                frame.Pages.Contains("doc:"+doc.RuntimeKey) && frame.Pages.Contains("address:"+doc.ValueHash);
        }

        internal static bool PairedControl(Shot scene,Node field,bool reading=false)
        {
            return TransferField(scene,field,reading) && (!PairedBrowser(scene) || TrailCandidate(scene,field.Id));
        }

        static partial void OnPairedScene(Shot scene);
        static partial void OnPairedRejected(Shot scene,string name,bool ready);
        internal static Step BindArrival(Shot scene,PairedCommand command)
        {
            OnPairedScene(scene);
            return command.Bind(scene);
        }
        internal static bool CheckRejectedPage(Shot scene,string name)
        {
            bool ready=PairedPageReady(scene);
            OnPairedRejected(scene,name,ready);
            return ready;
        }
    }

    internal sealed partial class Cockpit
    {
        // Only a manual choice can create a pair. It stores two descriptions
        // of windows, never a tree, permission to edit, or a recording route.
        sealed class ListeningPair
        {
            internal Target Here,There;
            internal int Generation;
            internal FrameworkElement Card;
            internal PairedField Field;
        }
        ListeningPair windowPair;
        // A preview can keep a field name and the identity of this arrival.
        // It cannot replay the switch or the old request after another return.
        internal sealed class PairedField
        {
            internal readonly string Name;
            internal PairedField(string name) { Name=name; }
        }

        bool AtPairedField(PairedField field)
        {
            return field!=null && windowPair!=null && windowPair.Field==field &&
                voiceGeneration==windowPair.Generation && SameWindowChoice(target,windowPair.Here);
        }

        // The navigation phrase has already been retired. Check the same
        // recording and onset, never re-enable its old approval or context.
        internal sealed class PairedWork
        {
            internal PairedCommand Command;
            internal PairedField Field;
            internal int ArrivalPhrase,Sound;
            internal Func<bool> Current;
            internal bool Spoken;
            internal Func<bool> CanWrite;

            internal void Check(CancellationToken stop)
            {
                if(stop.IsCancellationRequested || !Current())throw new OperationCanceledException(stop);
            }

            internal bool Matches(Shot scene,Step step)
            {
                if(step==null || step.Op!=(Command!=null && Command.Value==null?"highlight":"set") ||
                    !Desktop.PairedPageReady(scene))return false;
                var node=PairedCommand.FindField(scene,Field.Name);
                return node!=null && node.Id==step.Id && Desktop.PairedControl(scene,node);
            }
        }

        // A spoken correction and a click on Review are new dispatches. Bind
        // each to its own draft, audio generation and selection. A retired
        // navigation phrase is only an ordinal for the next utterance.
        PairedWork BindPairedWork(PairedField field,int sound,int phrase,PairedCommand command=null,int arrival=0)
        {
            if(!AtPairedField(field))return null;
            var arrived=windowPair;
            var destination=target;
            var route=commandRoute;
            long draft=draftChangedAt;
            int selection=selectionGeneration,sequence=dispatchSequence;
            return new PairedWork { Field=field,Command=command,Sound=sound,ArrivalPhrase=arrival,Spoken=arrival>0 || phrase>0,
                CanWrite=()=>{
                    // Runs on the native worker. Do not read UI controls here.
                    Desktop.CheckCopySource(arrived.Here);
                    return Interlocked.Read(ref draftChangedAt)==draft && voice.OnsetVersion==sound && voice.CommandSession(phrase);
                },
                Current=()=>windowPair==arrived && target==destination && selection==selectionGeneration &&
                    sequence==dispatchSequence && voiceGeneration==arrived.Generation && recording && live &&
                    !quitting && !picker && commandRoute==route && draftChangedAt==draft &&
                    voice.OnsetVersion==sound && voice.CommandSession(phrase) };
        }

        static bool SameWindowChoice(Target a,Target b)
        {
            return a!=null && b!=null && a.Handle==b.Handle && a.Pid==b.Pid && a.Born==b.Born &&
                a.Name==b.Name && a.Title==b.Title;
        }

        void ForgetWindowPair()
        {
            RetireTranscriptEdit();
            if(typedEdit!=null && typedEdit.Pair!=null)ForgetTypedEdit();
            var pair=windowPair;
            windowPair=null;
            if(spokenPreview!=null && spokenPreview.Edit!=null && spokenPreview.Edit.Pair!=null)RetireSpokenPreview();
            if(pair!=null && pair.Card!=null && feed.Children.Contains(pair.Card)) {
                feed.Children.Remove(pair.Card);
                if(feed.Children.Count==0 && !quitting && job==null)Welcome();
            }
        }

        void ShowWindowPair()
        {
            var pair=windowPair;
            feed.Children.Clear();
            var group=new StackPanel();
            group.Children.Add(Ui.Txt(L("当前窗口","Listening here"),13,Ui.Mint,true));
            group.Children.Add(Ui.Wrap(WindowTitle(pair.Here),15,Ui.Ink).Margin(0,5,0,2));
            group.Children.Add(Ui.Wrap(WindowId(pair.Here),12,Ui.Muted));
            group.Children.Add(Ui.Wrap(L("说「切回上一个窗口」即可返回","Say “Switch back to the previous window” to return to"),
                13,Ui.Soft).Margin(0,15,0,4));
            group.Children.Add(Ui.Wrap(WindowTitle(pair.There),14,Ui.Ink));
            group.Children.Add(Ui.Wrap(WindowId(pair.There),12,Ui.Muted).Margin(0,2,0,12));
            group.Children.Add(Ui.Wrap(L("也可说「把代号复制到配对窗口的备注」。核对后再写入，仍在当前窗口聆听。停止聆听即解除配对。",
                "Try “Copy Code into Notes in the paired window”. Review before writing. Listening stays here. Stop listening to unpair."),12,Ui.Soft));
            var end=Ui.Btn(L("解除配对","Unpair windows"),()=>{
                if(windowPair!=pair)return;
                CancelTask();
                ForgetWindowPair();
                Refresh();
                Notice(L("已解除配对，仍在当前窗口聆听。","Windows unpaired. Still listening here."));
            },Ui.Line,Ui.Ink,30,12);
            end.HorizontalAlignment=HorizontalAlignment.Left;
            group.Children.Add(end.Margin(0,10,0,0));
            var card=Ui.Box(group,Ui.Panel,12,"#385653");
            card.Padding=new Thickness(14,12,14,12);
            pair.Card=card;
            feed.Children.Add(card.Margin(0,5,0,4));
            Refresh();
            Bottom();
        }

        bool HandleWindowReturn(string text,bool typed,int phrase)
        {
            bool allow;
            PairedCommand command;
            if(!WindowReturn.Parse(text,out allow,out command))return false;
            if(!typed && !voice.CommandSession(phrase))return true;
            if(typed) {
                input.Clear();
                // A rejected navigation request still supersedes a pending
                // edit. Do not leave an old confirmation button armed.
                if(job!=null)CancelTask();
            }
            if(!allow) {
                Notice(L("未切换。请说「切回上一个窗口」，也可接「然后高亮备注」或「然后在备注填入蓝色」。",
                    "No switch. Say “Switch back to the previous window”, optionally followed by “and highlight Notes” or “and fill Notes with Blue”."),true);
                if(!typed)OfferTranscriptEdit(text,phrase);
                return true;
            }
            if(windowPair==null || !recording || !live || heldMic || commandRoute==null ||
                quitting || LiveInputActive || !voice.CommandSession(phrase)) {
                Notice(L("请先配对两个窗口。持续聆听时打开窗口列表，勾选配对后选择另一个窗口。",
                    "Pair two windows first. While listening, open the window list, check the pairing option and choose another window."),true);
                return true;
            }
            ReturnToWindow(windowPair,phrase,command,text);
            return true;
        }

        async void ReturnToWindow(ListeningPair pair,int phrase,PairedCommand command,string text)
        {
            int sound=voice.OnsetVersion;
            long draft=draftChangedAt;
            int sequence=++dispatchSequence;
            var from=target;
            int selection=++selectionGeneration;
            var route=commandRoute;
            hintGeneration++;
            previous=null;
            lastTyped="";
            TakeChoices();
            EndListeningViews();
            CancelTask();
            // Block a stale approval immediately. Let its own cleanup finish
            // while audio continues. Any newer command supersedes this one.
            Func<bool> current=()=>windowPair==pair && target==from && selection==selectionGeneration &&
                sequence==dispatchSequence && voiceGeneration==pair.Generation && recording && live &&
                !quitting && !picker && commandRoute==route && input.Text.Length==0 && draftChangedAt==draft &&
                voice.OnsetVersion==sound && voice.CommandSession(phrase);
            try {
                for(int wait=0;wait<160 && (job!=null || speechRead!=null);wait++) {
                    await Task.Delay(25);
                    if(!current())return;
                }
                if(!current())return;
                if(job!=null || decision!=null || speechRead!=null || takeover.Armed || LiveInputActive) {
                    Notice(L("上一个窗口仍在结束操作，请稍后再切回。",
                        "The previous task is still stopping. Try switching again shortly."),true);
                    return;
                }
                // Never choose a replacement by name or enumerate other apps.
                // Use a fresh Target instance even on a round trip, so a late
                // callback holding the original reference cannot become valid.
                var next=WindowChoice(pair.There);
                if(next==null || !SameWindowChoice(from,pair.Here) || from.Handle==next.Handle)
                    throw new InvalidOperationException();
                Desktop.CheckCopySource(pair.Here);
                Desktop.CheckCopySource(next);
                if(!current() || !voice.RetireCommands(sound,phrase))return;
                previous=null;
                target=next;
            } catch(Exception) {
                if(windowPair!=pair)return;
                ForgetWindowPair();
                Refresh();
                Notice(L("窗口已变化，配对已解除。请重新选择窗口。",
                    "A window changed. Pairing ended. Choose the windows again."),true);
                return;
            }
            var arrived=windowPair=new ListeningPair { Here=pair.There,There=pair.Here,Generation=voiceGeneration };
            var destination=target;
            ShowWindowPair();
            if(command==null)return;
            if(selection!=selectionGeneration || sequence!=dispatchSequence || draftChangedAt!=draft ||
                commandRoute!=route || windowPair!=arrived || target!=destination)return;
            arrived.Field=new PairedField(command.Name);
            var work=BindPairedWork(arrived.Field,sound,0,command,phrase);
            if(work==null || !work.Current() || job!=null)return;
            // No replay or history. Keep the two identities and Unpair button
            // on screen while the user checks the destination and new value.
            Notice(text);
            using(var owner=new CancellationTokenSource(TimeSpan.FromMinutes(2))) {
                job=spokenReviewJob=owner;
                Refresh();
                try {
                    await ProcessTask(destination,command.Request,mode,owner.Token,paired:work);
                } catch(OperationCanceledException) { previous=null; ReportInterruption(false); }
                catch(Exception e) {
                    previous=null;
                    if(windowPair==arrived) {
                        try { Desktop.CheckCopySource(arrived.Here); }
                        catch(InvalidOperationException) {
                            ForgetWindowPair();
                            Notice(L("窗口已变化，配对已解除。请重新选择窗口。",
                                "A window changed. Pairing ended. Choose the windows again."),true);
                            return;
                        }
                    }
                    Notice(Short(e.Message,380),true);
                }
                finally {
                    takeover.Disarm();
                    if(spokenReviewJob==owner)spokenReviewJob=null;
                    job=null;
                    Refresh();
                    if(IsActive)input.Focus();
                }
            }
        }
    }
}
