// BrowserLab case 216. Drive only the isolated fixture, with synthetic phrase
// boundaries so timing does not depend on a microphone or speech recognizer.
using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static bool SampledEdit(Desktop.SpeechView baseline,Node original)
        {
            // Compare to the original node, not the changed DOM. This becomes
            // true only when a subsequent sample has recorded a difference.
            bool changed,restored;
            return baseline.Known(original,out changed,out restored) && changed && restored;
        }

        async Task ListeningLab(Shot first)
        {
            Require(Preferences.Isolated && SameFixture(first) && prefs.Provider=="local" &&
                !recording && job==null && input.Text.Length==0,"Unexpected listening lab environment.");
            string title=L("标题","Title");
            var original=One(first,"field",title);
            var edit=new Step { Op="set",Id=original.Id,Text="Transient" };
            var watch=L("等标题变化后，读出新值","Watch Title to change");
            var write=L("在标题填入草稿","Fill Title with Draft");
            Func<string,bool> reports=text=>Elements(feed).OfType<TextBlock>().Any(t=>t.Text.Contains(text));
            recording=live=true;
            try {
                SpeechBegan(1);
                var read=speechRead;
                var hint=ReadSpeechHint(target);
                Require(read!=null && speechRead==read && object.ReferenceEquals(await hint,await read) &&
                    SameFixture(await hint) && (await hint).Jpeg==null,"Partial did not share the onset read.");
                var a=await heardViews[1];
                SpeechBegan(2);
                var b=await heardViews[2];
                Require(a!=null && b!=null && a.Unchanged(first,edit) && b.Unchanged(first,edit),
                    "Missing or incorrect phrase baselines.");
                string preview=L("高亮标题","Highlight Title");
                HearPartial(preview);
                for(int i=0;i<160 && readingHint;i++)await Task.Delay(20);
                Require(overlay!=null && overlay.SpeechHint,"Missing live pointer before fixture edit.");
                await CheckHighlight(first,original);
                var result=await Task.Run(()=>Desktop.Execute(first,edit,false,CancellationToken.None));
                Require(result.Verified,"Fixture edit failed.");
                var latency=Stopwatch.StartNew();
                while(latency.ElapsedMilliseconds<5000 && !(SampledEdit(a,original) && SampledEdit(b,original)))
                    await Task.Delay(20);
                Require(SampledEdit(a,original) && SampledEdit(b,original),"Sampler missed the fixture edit.");
                Require(overlay==null,"A stale live pointer survived a field edit.");
                Console.WriteLine("Both active phrases observed the change in {0} ms",latency.ElapsedMilliseconds);
                var temporary=await InspectLab("Transient",""," subject");
                var restore=new Step { Op="set",Id=One(temporary,"field",title).Id,Text=original.Value };
                result=await Task.Run(()=>Desktop.Execute(temporary,restore,false,CancellationToken.None));
                Require(result.Verified,"Fixture restoration failed.");
                var restored=await InspectLab("",""," subject subject");
                Require(Rules.SameControl(original,One(restored,"field",title)) && !a.Unchanged(restored,edit),
                    "Restoration lost the original control identity or change history.");
                HearPartial(preview);
                for(int i=0;i<160 && readingHint;i++)await Task.Delay(20);
                Require(!readingHint && overlay==null && !CanHint(restored,original),
                    "A late hypothesis repainted a field that had changed and reverted.");
                labTimer.Start();
                Dispatch(watch,null,0,TakeSpeechView(1));
                await WaitLab();
                elapsed=labTimer.ElapsedMilliseconds;
                Require(job==null && decision==null && overlay!=null && heardViews.ContainsKey(2) &&
                    reports(L("现已恢复原值","returned to its original value")) && !reports("Transient") &&
                    !reports("  →  "),"Restored value was treated as a new reading or watch timed out.");
                await CheckHighlight(restored,One(restored,"field",title));
                Dispatch(write,null,0,TakeSpeechView(2));
                await WaitLab();
                Require(job==null && decision==null && overlay==null && heardViews.Count==0 && sampling==null &&
                    reports(L("说话期间目标字段已变化","target field changed during speech")),
                    "The restored edit reached approval or a sampler survived both finals.");

                SpeechBegan(3);
                var old=heardViews[3];
                var session=listeningViews.Token;
                Stop();
                recording=live=true;
                SpeechBegan(3);
                var fresh=await heardViews[3];
                Require(session.IsCancellationRequested && await old==null && fresh!=null &&
                    fresh.Unchanged(restored,edit) && heardViews.Count==1 && sampling!=null,
                    "Restart inherited a canceled read, restored edit or sampler.");
                Require(DropSpeechView(3) && !DropSpeechView(3) && sampling==null && heardViews.Count==0,
                    "Unrecognized phrase left an active sampler.");
                await Task.Delay(500);
                Require(speechRead==null && sampling==null,"Idle listening continued to read the window.");
                await InspectLab("",""," subject subject");
            } finally { Stop(); }
        }
    }
}
