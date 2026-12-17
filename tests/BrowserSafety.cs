// Parity 27–30. Only the two local documents bearing this run's random marker
// may be selected. Switching tabs is a test action, never a Cockpit.Select call.
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal ProcessStartInfo labSafetyStart;
        string OtherLabUrl { get { return labUrl.Replace("&id=A&","&id=B&"); } }

        bool SafetyDocument(Shot s,string url)
        {
            return s.Target.Title.Contains(labRun) && s.Nodes.Count(n=>n.Role=="document" &&
                n.Name=="AirPilot Lab "+labRun && n.Value==url)==1;
        }

        // Edge publishes the selected tab before publishing its new UIA document.
        // Retry only the read, never the selection, edit or approval.
        async Task<Shot> SafetyPage(Target window,string url,string notes)
        {
            for(int i=0;i<40;i++) {
                if(i!=0) await Task.Delay(100);
                Shot s;
                try { s=await Snapshot(window,false,CancellationToken.None); }
                catch(InvalidOperationException ex) {
                    if(!(ex.InnerException is IndexOutOfRangeException) ||
                        ex.InnerException.Source!="UIAutomationClient") throw;
                    continue;
                }
                if(!SafetyDocument(s,url) || !s.Nodes.Any(n=>n.Role=="text" && n.Name.StartsWith("Events")))continue;
                var log=s.Nodes.Single(n=>n.Role=="text" && n.Name.StartsWith("Events")).Name;
                Require(log==(notes==""?"Events":"Events notes") &&
                    One(s,"field",L("标题","Title")).Value=="" &&
                    One(s,"field",L("备注","Notes")).Value==notes &&
                    One(s,"field",L("代号","Code")).Value=="K7" &&
                    One(s,"checkbox",L("置顶","Pin")).Value=="Off" &&
                    s.Nodes.Any(n=>n.Role=="text" && n.Name=="0"),
                    "Unexpected change on page "+(url==labUrl?"A":"B")+" / "+log);
                return s;
            }
            throw new Exception("The isolated document did not become available.");
        }

        async Task<Shot> SwitchSafetyTab(Shot from,bool toB,string notes)
        {
            string marker="AirPilot Lab "+labRun;
            var tabs=from.Nodes.Where(n=>n.Role=="tabitem").ToArray();
            Require(from.Target.Handle==target.Handle && from.Target.Pid==target.Pid && from.Target.Born==target.Born &&
                SafetyDocument(from,toB?labUrl:OtherLabUrl) && tabs.Length==2 && tabs.All(n=>
                n.Enabled && n.Name.StartsWith(marker,StringComparison.Ordinal) &&
                (n.Name.Length==marker.Length || !char.IsLetterOrDigit(n.Name[marker.Length]))),
                "Expected exactly two same-title fixture tabs.");
            var select=new Step { Op="click",Id=tabs[toB?1:0].Id };
            await Task.Run(()=>Desktop.Execute(from,select,false,CancellationToken.None));
            var after=await SafetyPage(target,toB?OtherLabUrl:labUrl,notes);
            Require(after.Target.Title==from.Target.Title && after.Surface!=from.Surface,
                "Expected a new document in the same window with the same caption.");
            return after;
        }

        async Task StartSafetyRequest(bool notes)
        {
            await SendLab(notes?L("在备注填入 April","Fill Notes with April"):
                L("在标题填入 Alpha","Fill Title with Alpha"));
            firstReview=labTimer.ElapsedMilliseconds;
            Require(decision!=null && SameFixture(reviewing) && proposal!=null && proposal.Op=="set" &&
                proposal.Text==(notes?"April":"Alpha") &&
                Rules.Bound(reviewing,proposal)==One(reviewing,"field",notes?L("备注","Notes"):L("标题","Title")),
                "Missing original review on A / "+LabNotices());
            await InspectLab("","","");
        }

        void SafetyRefused(string reason)
        {
            feed.UpdateLayout();
            Require(job==null && decision==null && proposal==null && reviewing==null && overlay==null &&
                previous==null && approvals==1 && cancellations==0 && LabNotices().Contains(reason),
                "Expected explicit refusal / "+LabNotices());
            elapsed=labTimer.ElapsedMilliseconds;
        }

        async Task SafetyTabs(Shot first,bool followUp)
        {
            string notes=followUp?"April":"";
            if(followUp) {
                // Preload B independently so text equality cannot identify the old field.
                var b=await SwitchSafetyTab(first,true,"");
                var setup=new Step { Op="set",Id=One(b,"field",L("备注","Notes")).Id,Text=notes };
                var receipt=await Task.Run(()=>Desktop.Execute(b,setup,false,CancellationToken.None));
                Require(receipt.Verified,"Could not prepare notes on B.");
                await SwitchSafetyTab(await SafetyPage(target,OtherLabUrl,notes),false,"");
            }
            await StartSafetyRequest(followUp);
            if(followUp) {
                await Review("set",L("备注","Notes"),notes);
                var a=await InspectLab("",notes," notes");
                Require(previous!=null && previous.Surface==a.Surface,"Missing verified context on A.");
                await SwitchSafetyTab(a,true,notes);
                Require(previous!=null && previous.Surface==a.Surface,"The fixture cleared the follow-up context.");
                await SendLab(L("改成 May","Change to May"));
                SafetyRefused(L("找不到仍然有效的上一步，请明确指定目标。","No matching previous step. Name the target again."));
            } else {
                await SwitchSafetyTab(reviewing,true,"");
                await Review("set",L("标题","Title"),"Alpha");
                SafetyRefused(L("窗口或控件已变化，请重新预览。","Target changed. Preview again."));
            }
            await SafetyPage(target,OtherLabUrl,notes);
            await Task.Delay(5000);
            var current=await SafetyPage(target,OtherLabUrl,notes);
            await SwitchSafetyTab(current,false,notes);
            await InspectLab("",notes,followUp?" notes":"");
            events="A="+events+" B="+(followUp?"Events notes":"Events");
        }

        Process StartSafetyWindow()
        {
            // Keep B under BrowserLab's prevalidated run directory. Inherit the same
            // unusable proxy and all isolation flags, but never reuse A's profile.
            string root=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,labRun);
            string peer=Path.Combine(root,"peer-"+Guid.NewGuid().ToString("N"));
            string profile="--user-data-dir=\""+root+"\"";
            Require(labSafetyStart!=null && labSafetyStart.Arguments.StartsWith(profile+" ",StringComparison.OrdinalIgnoreCase) &&
                labSafetyStart.Arguments.Contains("--proxy-server=http://127.0.0.1:") &&
                labSafetyStart.Arguments.EndsWith("--new-window \""+labUrl+"\"",StringComparison.Ordinal) &&
                Directory.Exists(root) && !Directory.Exists(peer),"Unexpected Edge launch parameters.");
            string args="--user-data-dir=\""+peer+"\""+labSafetyStart.Arguments.Substring(profile.Length)
                .Replace("\""+labUrl+"\"","\""+OtherLabUrl+"\"");
            return Process.Start(new ProcessStartInfo(labSafetyStart.FileName,args){UseShellExecute=false});
        }

        async Task SafetyClosedWindow(Shot first)
        {
            using(var peer=StartSafetyWindow()) {
                try {
                    Target b=null;
                    for(int i=0;i<100;i++) {
                        await Task.Delay(120);
                        peer.Refresh();
                        if(peer.HasExited)break;
                        if(peer.MainWindowTitle!=first.Target.Title)continue;
                        var window=new Target { Pid=peer.Id, Born=peer.StartTime.ToUniversalTime().Ticks,
                            Handle=peer.MainWindowHandle.ToInt64(), Name=peer.ProcessName, Title=peer.MainWindowTitle };
                        if(Desktop.Current(window)) { b=window; break; }
                    }
                    Require(b!=null && b.Pid!=target.Pid && b.Handle!=target.Handle,"Missing separate same-title window.");
                    var second=await SafetyPage(b,OtherLabUrl,"");
                    await StartSafetyRequest(false);
                    Require(reviewing.Target.Title==second.Target.Title,"The window captions differ.");
                    using(var original=Process.GetProcessById(target.Pid)) {
                        Require(Desktop.Current(target) && original.MainWindowHandle.ToInt64()==target.Handle &&
                            original.StartTime.ToUniversalTime().Ticks==target.Born &&
                            original.MainWindowTitle==reviewing.Target.Title && original.CloseMainWindow(),
                            "Could not close the dedicated A window.");
                        Require(await Task.Run(()=>original.WaitForExit(5000)) && !Desktop.Current(target),"A is still open.");
                    }
                    await Review("set",L("标题","Title"),"Alpha");
                    SafetyRefused("Select a visible application window.");
                    await SafetyPage(b,OtherLabUrl,"");
                    await Task.Delay(5000);
                    await SafetyPage(b,OtherLabUrl,"");
                    events="A=closed B=Events";
                } finally {
                    if(!peer.HasExited)peer.CloseMainWindow();
                    if(!peer.WaitForExit(5000)) {
                        peer.Kill();
                        if(!peer.WaitForExit(3000))throw new Exception("Dedicated B process is still running.");
                    }
                }
            }
        }

        internal async Task BrowserSafety(Shot first,int id)
        {
            Require(SameFixture(first) && new Uri(labUrl).IsFile && OtherLabUrl!=labUrl &&
                prefs.Provider=="local" && mode=="background","Expected the dedicated local page A.");
            switch(id) {
                case 27:
                    await StartSafetyRequest(false);
                    await ChangeLabTitle(reviewing,"Beta");
                    await InspectLab("Beta",""," subject");
                    await Review("set",L("标题","Title"),"Alpha");
                    SafetyRefused(L("窗口或控件已变化，请重新预览。","Target changed. Preview again."));
                    await Task.Delay(5000);
                    await InspectLab("Beta",""," subject");
                    break;
                case 28: case 30:
                    await SafetyTabs(first,id==30);
                    break;
                case 29:
                    await SafetyClosedWindow(first);
                    break;
                default: throw new ArgumentOutOfRangeException("id");
            }
            Require(job==null && decision==null && approvals==1 && cancellations==0,"Unexpected late activity.");
        }
    }
}
