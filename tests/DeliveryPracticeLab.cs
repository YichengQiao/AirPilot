using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // This is the standalone practice page. It intentionally has none of
        // the subject, notes, code or save-count controls of the general lab.
        bool DeliveryPage(Shot scene,string log)
        {
            if(!SameFixture(scene) || !Desktop.CompleteControlTree(scene) || string.IsNullOrEmpty(scene.Surface) ||
                scene.Nodes.Count(n=>n.Role=="document")!=1)return false;
            var doc=scene.Nodes.Single(n=>n.Role=="document");
            return !doc.ValueClipped && doc.ValueHash!=null && doc.Name=="AirPilot Lab "+labRun && doc.Value==labUrl &&
                scene.Nodes.Where(n=>n.Role=="text" && n.Name.StartsWith("Events",StringComparison.Ordinal))
                    .Select(n=>n.Name).SequenceEqual(new[]{"Events"+log});
        }

        async Task<Shot> WaitDeliveryPage(Target fixture)
        {
            // Only startup may wait for another sample. Once the first command
            // starts, a changed target, incomplete read or extra event fails.
            Shot prior=null;
            using(var budget=new CancellationTokenSource(12000)) {
                for(int i=0;i<48;i++) {
                    await Task.Delay(150,budget.Token);
                    Require(target==fixture && Desktop.Current(fixture),"Practice window changed during startup.");
                    Shot now;
                    try { now=await Snapshot(fixture,false,budget.Token,copySource:true); }
                    catch(System.Windows.Automation.ElementNotAvailableException) { prior=null;continue; }
                    catch(System.Runtime.InteropServices.COMException) { prior=null;continue; }
                    catch(InvalidOperationException) { prior=null;continue; }
                    int x,y,w,h;
                    if(!DeliveryPage(now,"") || now.Nodes.Any(n=>n.Role=="field" && n.Name==DeliveryName) ||
                        !Desktop.Bounds(fixture,out x,out y,out w,out h) || now.Left!=x || now.Top!=y ||
                        now.Width!=w || now.Height!=h) { prior=null;continue; }
                    if(prior!=null && prior.Surface==now.Surface && prior.Sensitive==now.Sensitive &&
                        prior.Left==x && prior.Top==y && prior.Width==w && prior.Height==h &&
                        SameLabNode(prior.Nodes.Single(n=>n.Role=="document"),now.Nodes.Single(n=>n.Role=="document")) &&
                        SameLabNode(One(prior,"text","Events"),One(now,"text","Events")))return now;
                    prior=now;
                }
            }
            throw new InvalidOperationException("The standalone delivery page never settled.");
        }

        async Task<Shot> ReadDeliveryPage(Shot first,string value)
        {
            string log=value==null?"":value==""?" scrolled":" scrolled delivery";
            var now=await Snapshot(target,false,CancellationToken.None,copySource:true);
            Require(DeliveryPage(now,log) && now.Surface==first.Surface && now.Sensitive==first.Sensitive &&
                SameLabNode(first.Nodes.Single(n=>n.Role=="document"),now.Nodes.Single(n=>n.Role=="document")),
                "Unexpected document, event order or page identity.");
            var fields=now.Nodes.Where(n=>n.Role=="field" && n.Name==DeliveryName).ToArray();
            Require(value==null?fields.Length==0:fields.Length==1 && fields[0].RuntimeKey==deliveryKey &&
                fields[0].Enabled && fields[0].Editable && !fields[0].ValueClipped &&
                fields[0].ValueHash!=null && fields[0].Value==value,"Unexpected delivery field or readback.");
            await Task.Run(()=>DeliveryProbe(now.Target,false,deliveryKey,value,grouped:true));
            events="Events"+log;
            return now;
        }

        async Task SaveDeliveryView(Shot scene,bool following)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && SameFixture(scene),
                "Practice views require the isolated page.");
            FixtureDesktop.CheckWindow(new IntPtr(scene.Target.Handle),scene.Target.Pid);
            string path=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "delivery-"+(following?"guide-":"start-")+L("zh","en"));
            frame.UpdateLayout();
            Ui.ToPng(frame,path+".png",1.5);
            if(following) {
                Require(CurrentGuide()!=null && overlay.IsVisible && overlay.Painted,"Missing painted practice guide.");
                Ui.ToPng(overlay,path+"-overlay.png",1);
            }
            // Keep the normal window capture policy, including protected Edge
            // compositor panes. Never use a desktop capture as a fallback.
            bool saved=false;
            if(!scene.Sensitive) {
                var picture=await Snapshot(scene.Target,true,CancellationToken.None,
                    beforeRead:()=>Desktop.CheckCopySource(scene.Target));
                if(picture.Jpeg!=null && !picture.Sensitive && picture.Surface==scene.Surface &&
                    DeliveryPage(picture,following?" scrolled":"")) {
                    File.WriteAllBytes(path+"-app.jpg",picture.Jpeg);
                    saved=true;
                }
            }
            Console.WriteLine("Delivery practice view following={0} window_image={1}",following,saved);
        }

        async Task DeliveryPracticeLab(Target fixture)
        {
            Guid run;
            int cut=labUrl.IndexOf('?');
            Uri page;
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && mode=="background" &&
                prefs.Provider=="local" && shortcuts==null && !recording && !live && !takeover.Armed &&
                approvals==0 && cancellations==0 && job==null && decision==null && tracking==null &&
                target==fixture && fixture.Name=="msedge" && fixture.Title.Contains(labRun) &&
                Guid.TryParseExact(labRun,"N",out run) && run.ToString("N")==labRun &&
                cut>0 && Uri.TryCreate(labUrl.Substring(0,cut),UriKind.Absolute,out page) &&
                page.IsFile && !page.IsUnc && page.AbsoluteUri==labUrl.Substring(0,cut) &&
                Path.GetFileName(page.LocalPath)=="delivery.html" &&
                labUrl.Substring(cut+1).Split('&').Where(p=>p.StartsWith("run=",StringComparison.Ordinal))
                    .SequenceEqual(new[]{"run="+labRun}),"Expected the isolated delivery practice fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(fixture.Handle),fixture.Pid);
            var first=await WaitDeliveryPage(fixture);
            deliveryKey=await Task.Run(()=>DeliveryProbe(fixture,false,grouped:true));
            await SaveDeliveryView(first,false);

            await SendLab(L("滚动列表，找到送货备注","Scroll the list to Delivery notes"));
            var scroll=decision;
            // Create the ScrollViewer's visual children before reading the
            // approval details, which may wrap onto a second line.
            feed.UpdateLayout();
            Require(scroll!=null && !scroll.Task.IsCompleted && job!=null && proposal!=null && proposal.Op=="reveal" &&
                proposal.Text==DeliveryName && DeliveryPage(reviewing,"") && tracking==null && approvals==0 &&
                LabNotices().Contains(L("送货安排","Delivery options")),
                "Missing the scroll-only review / "+LabNotices());
            firstReview=labTimer.ElapsedMilliseconds;
            await ReadDeliveryPage(first,null);
            await Review("reveal",DeliveryName,DeliveryName);
            Require(scroll.Task.Result && job==null && decision==null && approvals==1 && !takeover.Armed,
                "Scrolling authorized an additional action.");
            var shown=await ReadDeliveryPage(first,"");
            await VerifyGuide(shown,One(shown,"field",DeliveryName));
            var guide=tracking;
            await SaveDeliveryView(shown,true);
            Require(CurrentGuide()==guide && !guide.Stale,"The practice marker expired before the follow-up.");

            await SendLab(L("在这里填入 Blue","Fill this with Blue"));
            Require(decision!=null && decision!=scroll && !decision.Task.IsCompleted && approvals==1 && tracking==null &&
                proposalAnchor==guide.Anchor && proposal!=null && proposal.Op=="set" && proposal.Text=="Blue" &&
                DeliveryPage(reviewing," scrolled") && Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey,
                "Missing the independent edit review for the same field / "+LabNotices());
            await ReadDeliveryPage(first,"");
            await Review("set",DeliveryName,"Blue");
            await Task.Delay(650);
            await ReadDeliveryPage(first,"Blue");
            Require(job==null && decision==null && approvals==2 && cancellations==0 && !takeover.Armed &&
                !recording && !live && target==fixture && previous!=null && previous.RuntimeKey==deliveryKey &&
                previous.Text=="Blue" && LabNotices().Contains(L("已读回并核对文字","Text verified")),
                "The standalone practice edit was not independently verified.");
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Delivery practice case=552 lang={0} approvals={1} events=[{2}]",L("zh","en"),approvals,events);
        }
    }
}
