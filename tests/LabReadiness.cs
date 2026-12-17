using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // UIA ordinals can change when Edge finishes drawing its toolbar.
        // Bind the document and its event marker by their provider identities.
        static bool SameLabNode(Node before,Node after)
        {
            return before!=null && after!=null && !string.IsNullOrEmpty(before.RuntimeKey) &&
                before.RuntimeKey==after.RuntimeKey && before.Role==after.Role &&
                before.Name==after.Name && before.ValueHash==after.ValueHash &&
                before.X==after.X && before.Y==after.Y && before.W==after.W && before.H==after.H &&
                after.W>0 && after.H>0;
        }

        bool LabFormReady(Shot shot)
        {
            // The picture and reading practice pages intentionally omit the form.
            if(labUrl.Contains("&practice=1") || labUrl.Contains("&scrollVoice=815"))return true;
            return shot.Nodes.Count(n=>n.Role=="field" && n.Name==L("标题","Title"))==1 &&
                shot.Nodes.Count(n=>n.Role=="field" && n.Name==L("备注","Notes"))==1 &&
                shot.Nodes.Count(n=>n.Role=="field" && n.Name==L("代号","Code"))==1 &&
                shot.Nodes.Count(n=>n.Role=="checkbox" && n.Name==L("置顶","Pin"))==1 &&
                shot.Nodes.Count(n=>n.Role=="button" && n.Name==L("检查","Check"))==2;
        }

        // Called before the first command, or by DisplayLab after moving its
        // empty test form. This only reads. It never navigates or replays input.
        async Task WaitForFixture(Target fixture)
        {
            Guid run;
            Uri page;
            // .NET Framework can treat '?' as part of the local file path.
            // BrowserLab appends its query after escaping that path.
            int cut=string.IsNullOrEmpty(labUrl)?-1:labUrl.IndexOf('?');
            bool local=cut>0 && Uri.TryCreate(labUrl.Substring(0,cut),UriKind.Absolute,out page) &&
                page.IsFile && !page.IsUnc && labUrl.Substring(0,cut)==page.AbsoluteUri;
            bool markerOk=Guid.TryParseExact(labRun,"N",out run) && run.ToString("N")==labRun &&
                cut>0 && labUrl.Substring(cut+1).Split('&').Where(p=>p.StartsWith("run=",StringComparison.Ordinal))
                    .SequenceEqual(new[]{"run="+labRun});
            bool identity=fixture!=null && target==fixture && string.Equals(fixture.Name,"msedge",StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrEmpty(fixture.Title) && fixture.Title.Contains(labRun);
            if(!identity || !local || !markerOk)
                throw new InvalidOperationException(string.Format("Fixture identity={0} localFile={1} marker={2}",identity,local,markerOk));

            Shot previous=null;
            Node oldDocument=null,oldEvents=null;
            bool selected=false,visible=false,captured=false,expired=false,providerError=false;
            string last="sample=false";
            using(var budget=new CancellationTokenSource(12000)) {
                for(int attempt=0;attempt<48;attempt++) {
                    try {
                        await Task.Delay(150,budget.Token);
                        selected=target==fixture;
                        if(!selected)break;
                        visible=Desktop.Current(fixture);
                        if(!visible) { previous=null;continue; }
                        // Verify the original process and caption before UIA reads
                        // any controls, as well as on the way out of the capture.
                        var now=await Snapshot(fixture,false,budget.Token,copySource:true);
                        budget.Token.ThrowIfCancellationRequested();
                        selected=target==fixture;
                        if(!selected)break;
                        captured=true;
                        var docs=now.Nodes.Where(n=>n.Role=="document").ToArray();
                        var logs=now.Nodes.Where(n=>n.Role=="text" && n.Name.StartsWith("Events",StringComparison.Ordinal)).ToArray();
                        var doc=docs.Length==1?docs[0]:null;
                        var marker=logs.Length==1?logs[0]:null;
                        bool complete=Desktop.CompleteControlTree(now);
                        bool runTitle=now.Target.Title.Contains(labRun);
                        bool name=docs.Any(n=>n.Name=="AirPilot Lab "+labRun);
                        bool address=docs.Any(n=>n.Value==labUrl);
                        bool alternate=docs.Any(n=>n.Value==labUrl.Replace("&id=A&","&id=B&"));
                        bool same=SameFixture(now);
                        bool eventsReady=marker!=null && marker.Name=="Events";
                        bool form=LabFormReady(now);
                        int left,top,width,height;
                        bool bounds=Desktop.Bounds(fixture,out left,out top,out width,out height) &&
                            now.Left==left && now.Top==top && now.Width==width && now.Height==height;
                        bool ready=complete && same && bounds && doc!=null && !doc.ValueClipped &&
                            doc.ValueHash!=null && eventsReady && form && !string.IsNullOrEmpty(now.Surface);
                        if(same && doc!=null && !ready && (attempt==0 || attempt%10==9)) {
                            // Only geometry for this exact, synthetic page.
                            // In particular, a clipped UIA document can still
                            // have the right URL and report a complete tree.
                            var area=new System.Drawing.Rectangle(now.Left,now.Top,now.Width,now.Height);
                            var screen=System.Windows.Forms.Screen.FromHandle(new IntPtr(fixture.Handle));
                            Console.WriteLine("Fixture geometry dpi={0} window={1},{2},{3},{4} document={5},{6},{7},{8} contained={9}",
                                LabWindowDpi(new IntPtr(fixture.Handle)),now.Left,now.Top,now.Width,now.Height,
                                doc.X,doc.Y,doc.W,doc.H,screen.Bounds.Contains(area));
                        }
                        bool stable=previous!=null && !object.ReferenceEquals(previous,now) &&
                            previous.Surface==now.Surface && previous.Sensitive==now.Sensitive &&
                            previous.Left==now.Left && previous.Top==now.Top &&
                            previous.Width==now.Width && previous.Height==now.Height &&
                            SameLabNode(oldDocument,doc) && SameLabNode(oldEvents,marker);
                        if(ready && stable) { budget.Token.ThrowIfCancellationRequested();return; }
                        last=string.Format("sample=true complete={0} runTitle={1} oneDocument={2} documentName={3} "+
                            "expectedUrl={4} alternateUrl={5} sameFixture={6} hasEventsText={7} uniqueEvents={8} "+
                            "emptyEvents={9} form={10} bounds={11} ready={12} stable={13} hasEventsName={14}",
                            complete,runTitle,doc!=null,name,address,alternate,same,logs.Length>0,marker!=null,
                            eventsReady,form,bounds,ready,stable,now.Nodes.Any(n=>n.Name=="Events"));
                        previous=ready?now:null;
                        oldDocument=doc;oldEvents=marker;
                    }
                    catch(OperationCanceledException) { expired=budget.IsCancellationRequested;break; }
                    catch(TimeoutException) { budget.Cancel();expired=true;break; } // never overlap a slow UIA call
                    catch(Exception e) {
                        providerError=true;previous=null;
                        if(!(e is InvalidOperationException || e is System.Windows.Automation.ElementNotAvailableException ||
                            e is System.Runtime.InteropServices.COMException))break;
                    }
                }
            }
            Console.WriteLine("Fixture readiness selected={0} visible={1} captured={2} timeout={3} providerError={4} {5}",
                selected,visible,captured,expired,providerError,last);
            throw new InvalidOperationException("Dedicated fixture did not reach two stable observations.");
        }
    }
}
