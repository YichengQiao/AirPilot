using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Classify failed captures without logging provider messages,
        // control names, values, runtime IDs or page addresses.
        static partial void OnTreeGap(string reason,int depth,bool inDocument)
        {
            Console.WriteLine("UIA gap reason={0} depth={1} in_document={2}",reason,depth,inDocument);
        }

        static partial void OnPairedRejected(Shot scene,string name,bool ready)
        {
            Frame frame;
            if(!Frames.TryGetValue(scene,out frame))return;
            var matches=scene.Nodes.Where(n=>n.Role=="field" &&
                string.Equals(name,n.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
            Console.WriteLine("Pair rejected ready={0} complete={1} tab={2} documents={3} addresses={4} "+
                "matches={5} editable={6} value_known={7} in_document={8}",
                ready,!frame.Incomplete,frame.SelectedBrowserTab>0,scene.Nodes.Count(n=>n.Role=="document"),
                frame.Pages.Count(p=>p.StartsWith("address:",StringComparison.Ordinal)),matches.Length,
                matches.Length==1 && matches[0].Enabled && matches[0].Editable,
                matches.Length==1 && matches[0].ValueHash!=null && !matches[0].ValueClipped,
                matches.Length==1 && frame.DocumentControls.Contains(matches[0].Id));
        }

        // Edge can expose a complete control tree before its rendering
        // surface has resized to the form. Require the initial control to
        // fit before starting an occlusion experiment. The live visibility
        // and ownership checks still run independently after setup.
        internal static bool FixturePaneCovers(Shot shot,Node node)
        {
            Frame frame;
            if(node==null || !Frames.TryGetValue(shot,out frame))return false;
            using(new PhysicalPixels()) {
                var root=new IntPtr(shot.Target.Handle);
                var panes=frame.Panes.Where(x=>GetAncestor(new IntPtr(x.Item2),1)==root).Take(2).ToArray();
                NativeRect a,b;
                return panes.Length==1 && GetWindowRect(root,out a) &&
                    GetWindowRect(new IntPtr(panes[0].Item2),out b) && SurfaceBounds(a,b,GuideRect(shot,node));
            }
        }

        // Inspect only the cached shape of this sample. Never log UIA names,
        // window captions, page addresses or provider identities.
        internal static string FixtureTree(Shot shot)
        {
            Frame frame;
            if(!Frames.TryGetValue(shot,out frame))return "frame=false";
            return string.Format("nodes={0} visited={1} edgeClass={2} selectedTab={3} panes={4} sensitive={5}",
                shot.Nodes.Count,frame.Visited,frame.Class=="Chrome_WidgetWin_1",frame.SelectedBrowserTab>0,
                frame.Panes.Count,shot.Sensitive);
        }
    }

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

        // Selected by the case, even if the URL changes in a mutation test.
        // The exact URL and document identity are checked by SameFixture.
        bool ReadingFixture { get; set; }

        bool LabFormReady(Shot shot)
        {
            // The picture and reading practice pages intentionally omit the form.
            if(labUrl.Contains("&practice=1") || ReadingFixture)return true;
            return shot.Nodes.Count(n=>n.Role=="field" && n.Name==L("标题","Title"))==1 &&
                shot.Nodes.Count(n=>n.Role=="field" && n.Name==L("备注","Notes"))==1 &&
                shot.Nodes.Count(n=>n.Role=="field" && n.Name==L("代号","Code"))==1 &&
                shot.Nodes.Count(n=>n.Role=="checkbox" && n.Name==L("置顶","Pin"))==1 &&
                shot.Nodes.Count(n=>n.Role=="button" && n.Name==L("检查","Check"))==2;
        }

        // Called before the first command, or by DisplayLab after moving its
        // empty test form. This only reads. It never navigates or replays input.
        async Task<Shot> WaitForFixture(Target fixture,int pointerCase=0)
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
            string last="sample=false",error="none";
            int samples=0,empty=0,multiple=0,panePending=0;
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
                        samples++;
                        if(docs.Length==0)empty++;
                        if(docs.Length>1)multiple++;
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
                        if(ready && pointerCase!=0) {
                            bool pin=pointerCase==1556;
                            string role=pin?"checkbox":"button",label=pin?L("置顶","Pin"):L("保存","Save");
                            var found=now.Nodes.Where(n=>n.Role==role && n.Name==label).Take(2).ToArray();
                            if(found.Length!=1 || !Desktop.FixturePaneCovers(now,found[0])) {
                                ready=false;
                                if(++panePending==1)Console.WriteLine("Fixture rendering pending before pointer setup.");
                            }
                        }
                        if(!ready && (samples==1 || samples%10==0)) {
                            var area=new System.Drawing.Rectangle(now.Left,now.Top,now.Width,now.Height);
                            var screen=System.Windows.Forms.Screen.FromHandle(new IntPtr(fixture.Handle));
                            Console.WriteLine("Fixture dpi={0} contained={1} intersectsWorkArea={2} documents={3} {4}",
                                LabWindowDpi(new IntPtr(fixture.Handle)),screen.Bounds.Contains(area),
                                screen.WorkingArea.IntersectsWith(area),docs.Length,Desktop.FixtureTree(now));
                            // Detailed geometry is only for the exact synthetic document.
                            if(same && doc!=null)Console.WriteLine("Fixture window={0},{1},{2},{3} document={4},{5},{6},{7}",
                                now.Left,now.Top,now.Width,now.Height,doc.X,doc.Y,doc.W,doc.H);
                        }
                        bool stable=previous!=null && !object.ReferenceEquals(previous,now) &&
                            previous.Surface==now.Surface && previous.Sensitive==now.Sensitive &&
                            previous.Left==now.Left && previous.Top==now.Top &&
                            previous.Width==now.Width && previous.Height==now.Height &&
                            SameLabNode(oldDocument,doc) && SameLabNode(oldEvents,marker);
                        if(ready && stable) { budget.Token.ThrowIfCancellationRequested();return now; }
                        last=string.Format("sample=true complete={0} runTitle={1} oneDocument={2} documentName={3} "+
                            "expectedUrl={4} alternateUrl={5} sameFixture={6} hasEventsText={7} uniqueEvents={8} "+
                            "emptyEvents={9} form={10} bounds={11} ready={12} stable={13} hasEventsName={14} documents={15}",
                            complete,runTitle,doc!=null,name,address,alternate,same,logs.Length>0,marker!=null,
                            eventsReady,form,bounds,ready,stable,now.Nodes.Any(n=>n.Name=="Events"),docs.Length);
                        previous=ready?now:null;
                        oldDocument=doc;oldEvents=marker;
                    }
                    catch(OperationCanceledException) { expired=budget.IsCancellationRequested;break; }
                    catch(TimeoutException) { budget.Cancel();expired=true;break; } // never overlap a slow UIA call
                    catch(Exception e) {
                        providerError=true;previous=null;
                        error=e.GetType().Name+"/0x"+e.HResult.ToString("X8");
                        if(!(e is InvalidOperationException || e is System.Windows.Automation.ElementNotAvailableException ||
                            e is System.Runtime.InteropServices.COMException))break;
                    }
                }
            }
            Console.WriteLine("Fixture readiness selected={0} visible={1} captured={2} timeout={3} providerError={4} "+
                "lastError={5} samples={6} noDocument={7} multipleDocuments={8} {9}",
                selected,visible,captured,expired,providerError,error,samples,empty,multiple,last);
            throw new InvalidOperationException("Dedicated fixture did not reach two stable observations.");
        }
    }
}
