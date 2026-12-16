using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // One UIA read at a time. A stalled application must not result in an
        // unbounded queue of screenshots or a new thread for every keystroke.
        readonly SemaphoreSlim draftRead = new SemaphoreSlim(1,1);
        CancellationTokenSource pendingDraft;
        Overlay draftOverlay;
        bool suppressDraft;

        void CancelDraft()
        {
            var old = pendingDraft;
            pendingDraft = null;
            if (old!=null) old.Cancel();
            if (draftOverlay!=null && overlay==draftOverlay) Unmark();
            draftOverlay=null;
        }

        // While the request is unfinished, only resolve local control names.
        // Never capture pixels, prompt a model, persist text or call Execute.
        async void DraftChanged()
        {
            CancelDraft();
            if (suppressDraft || target==null || !IsVisible || picker || quitting || job!=null ||
                (mode!="preview" && mode!="guide") || OwnedWindows.Count>0) return;
            string text=input.Text.Trim();
            if (text.Length<3 || text.Length>4000) return;
            var selected=target;
            var source=new CancellationTokenSource();
            source.CancelAfter(2500);
            pendingDraft=source;
            var token=source.Token;
            try
            {
                await Task.Delay(recording?150:270,token);
                string[] clauses=LocalSequence.Split(text);
                if (clauses.Length>LocalSequence.Limit || Local.StopWord(text)) return;
                await draftRead.WaitAsync(token);
                Shot scene;
                try {
                    scene=await Task.Run(()=>Desktop.Capture(selected,false,token),token);
                } finally { draftRead.Release(); }
                token.ThrowIfCancellationRequested();
                if (selected!=target || pendingDraft!=source || job!=null || picker || quitting || !IsVisible ||
                    OwnedWindows.Count>0 || selected.Title!=scene.Target.Title || scene.Sensitive) return;
                Step[] steps;
                if (clauses.Length==1)
                {
                    var step=Local.Parse(scene,text,previous);
                    if(step==null || step.Id==0 || Rules.Restricted(step,Rules.Bound(scene,step)))return;
                    Rules.Validate(scene,step);
                    steps=new[]{step};
                }
                else
                {
                    int bad;
                    steps=LocalSequence.Bind(scene,clauses,previous,out bad);
                    if(steps==null)return;
                }
                // Keep the draft marker free of proposed field contents. Partial
                // speech is tentative, even when a unique control already exists.
                if (steps.Length==1)
                {
                    var n=Rules.Bound(scene,steps[0]);
                    Mark(scene,steps[0],L("预览 · ","Preview · ")+(n.Name.Length==0?"#"+n.Id:n.Name),4500);
                }
                else MarkList(scene,steps,4500);
                draftOverlay=overlay;
                status.Text=recording?L("边听边预览 · 尚未执行","Listening · preview only"):
                    L("本机预览 · Enter 提交","Local preview · Enter to submit");
            }
            catch (OperationCanceledException) { }
            catch (Exception) {
                // A draft is best effort. An explicit submission runs the full
                // capture path again, with user-visible diagnostics on failure.
            }
            finally
            {
                if (pendingDraft==source) pendingDraft=null;
                source.Dispose();
            }
        }
    }
}
