// Check the permission delegate only. No hooks, foreground activation or input sender.
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        internal bool PointerLabSource(SpokenDesktop source) { return record==source.Capture; }
    }

    internal sealed partial class Cockpit
    {
        static void DenyPointer(Action check,string reason)
        {
            try { check(); }
            catch(OperationCanceledException) { return; }
            throw new Exception("Stale pointer authority accepted after "+reason);
        }

        internal async Task PointerAuthorityLab(int id)
        {
            Require((id==1703 || id==1704) && FixtureDesktop.PrivateWorker && Preferences.Isolated && demo &&
                shortcuts==null && target==null && job==null && decision==null && !takeover.Armed &&
                !recording && !live && !LiveInputActive && voice.CaptureReleased && labSpeech!=null &&
                voice.PointerLabSource(labSpeech),"Expected an idle private panel and synthetic source.");
            labTimer.Start();
            using(var first=new CancellationTokenSource())
            using(var next=new CancellationTokenSource())
            try {
                if(id==1703) {
                    int sound=voice.OnsetVersion;
                    takeover.Arm(first);
                    var check=DriveAuthority(first,first.Token,sound,false,0);
                    takeover.Observe(false,512,Desktop.InputTag);
                    takeover.Observe(true,256,Desktop.InputTag);
                    check();
                    DenyPointer(DriveAuthority(first,next.Token,sound,false,0),"token mismatch");
                    var cancel=takeover.Revoke();
                    Require(cancel!=null && !first.IsCancellationRequested,"Expected a detached, live token.");
                    DenyPointer(check,"detach before cancellation");
                    takeover.Arm(next);
                    DenyPointer(check,"owner replacement");
                    cancel();
                    var current=DriveAuthority(next,next.Token,sound,false,0);
                    current();
                    Require(first.IsCancellationRequested && !next.IsCancellationRequested,"Late cancel crossed owners.");
                    takeover.Observe(false,512,0);
                    DenyPointer(current,"simulated mouse movement");
                    Require(next.IsCancellationRequested && !takeover.Armed,"Mouse signal did not cancel.");
                    using(var keys=new CancellationTokenSource()) {
                        takeover.Arm(keys);
                        var armed=DriveAuthority(keys,keys.Token,sound,false,0);
                        armed();
                        takeover.Observe(true,256,0);
                        DenyPointer(armed,"simulated key down");
                        Require(keys.IsCancellationRequested && !takeover.Armed,"Keyboard signal did not cancel.");
                    }
                } else await PointerSpeechAuthority(first,next);
            } finally { takeover.Disarm(); }
            Require(job==null && decision==null && approvals==0 && !recording && !live &&
                !takeover.Armed && voice.CaptureReleased,"Pointer check leaked work or an input lease.");
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Pointer authority case={0} lang={1} synthetic=True input=False",id,L("zh","en"));
        }

        async Task PointerSpeechAuthority(CancellationTokenSource first,CancellationTokenSource next)
        {
            Require(prefs.Bilingual && !prefs.PreferWindowsSpeech && prefs.SpeechKey=="" &&
                prefs.SpeechEndpoint==(Ui.Chinese?Preferences.MixedVoiceUrl:Preferences.LocalVoiceUrl) &&
                voice.RevokeInput!=null && labSpeech.KeepAlive,"Expected the bilingual command fixture.");
            bool cn=Ui.Chinese;
            var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(cn,cn?"改成金色":"Change to Gold"));
            // Only exercise onset. No previews, artificial silence or complete
            // 650 ms boundary. Cancel the clip before starting an empty session.
            Array.Resize(ref pcm,Math.Min(pcm.Length,600*32));
            var held=new ConcurrentQueue<Action>();
            var post=voice.Post;
            var route=new VoiceRoute(prefs,true);
            route.Apply(voice);
            voice.WhisperPartials=false;
            labSpeech.KeepAlive=false;
            voice.Post=held.Enqueue;
            try {
                commandRoute=route;
                live=recording=true;
                voice.Start(true);
                int sound=voice.OnsetVersion;
                takeover.Arm(first);
                var previous=DriveAuthority(first,first.Token,sound,true,0);
                previous();
                labSpeech.Say(pcm);
                await GuideWait(()=>first.IsCancellationRequested && !held.IsEmpty,"No capture-thread interruption.");
                Require(voice.CommandSession(1) && voice.OnsetVersion==sound+1 && !takeover.Armed &&
                    !PendingSpeech && held.Count==1,"Onset needed UI delivery or the clip reached a decoder.");
                DenyPointer(previous,"onset before UI delivery");
                takeover.Arm(next);
                DenyPointer(DriveAuthority(next,next.Token,sound,true,0),"stale sound version");
                DenyPointer(DriveAuthority(next,next.Token,sound+1,true,2),"wrong phrase");
                DriveAuthority(next,next.Token,sound+1,true,1)();
                voice.Cancel();
                await GuideWait(()=>voice.CaptureReleased,"The synthetic source did not retire.");

                // Starting a new generation retires both queued callbacks. No
                // speech occurs this time, so only the session lifetime changes.
                voice.Start(true);
                await GuideWait(()=>!voice.CaptureReleased,"Silent session did not start.");
                var current=DriveAuthority(next,next.Token,sound+1,true,0);
                current();
                int queued=held.Count;
                voice.Finish();
                await GuideWait(()=>voice.CaptureReleased && held.Count>queued,"No queued natural stop.");
                Require(live && recording && takeover.Owns(next) && !next.IsCancellationRequested &&
                    voice.OnsetVersion==sound+1 && !voice.CommandSession(),"Stop was not isolated from cancellation.");
                await Task.Run(()=>DenyPointer(current,"capture ended before UI delivery"));
                Action callback;
                while(held.TryDequeue(out callback))callback();
                Require(!recording && !live && next.IsCancellationRequested && !takeover.Armed,
                    "The delayed Stopped callback did not release its owner.");
            } finally {
                voice.Cancel();
                voice.Post=post;
                labSpeech.KeepAlive=true;
                route.Apply(voice);
                commandRoute=null;
                live=recording=false;
            }
        }
    }
}
