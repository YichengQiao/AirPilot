using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // The interrupted card hands off identities and digests only. Never
        // keep its UIA elements, field values, approval or cancellation source.
        sealed class CopyOffer
        {
            internal Target From,To;
            internal string Source,SourceStamp,DestinationStamp;
            internal int Generation,Sequence,Sound;
            internal long Shown,Expires;
            internal ListeningPair Pair;
            internal long Draft;

            internal bool Current
            {
                get { return Stopwatch.GetTimestamp()<Expires; }
            }

            internal int RemainingMs
            {
                get { return (int)Math.Max(0,(Expires-Stopwatch.GetTimestamp())*1000/Stopwatch.Frequency); }
            }

            internal void Loaded()
            {
                if(Shown==0)Shown=Stopwatch.GetTimestamp();
            }
        }
        CopyOffer copyOffer;

        CopyOffer PendingCopy(long detected=0)
        {
            var offer=copyOffer;
            if(offer==null || offer.Shown==0 || !offer.Current || offer.Generation!=voiceGeneration || offer.Sequence!=dispatchSequence ||
                quitting || job==null || job.IsCancellationRequested || decision==null || decision.Task.IsCompleted ||
                mode!="background" || target==null || target.Handle!=offer.From.Handle || target.Pid!=offer.From.Pid ||
                target.Born!=offer.From.Born || target.Title!=offer.From.Title)return null;
            if(detected!=0 ? detected<offer.Shown : voice.OnsetVersion!=offer.Sound)return null;
            if(offer.Pair!=null && (windowPair!=offer.Pair || !ListeningForCommands ||
                (detected!=0 && (offer.Draft!=draftChangedAt || voice.OnsetVersion!=offer.Sound+1))))return null;
            return offer;
        }

        async Task RedirectCopy(CopyOffer offer,string destination,string actionMode,Desktop.SpeechView onset,
            CancellationToken stop,int soundAtDispatch,int phrase)
        {
            if(offer==null || destination==null || actionMode!="background" || !offer.Current ||
                offer.Generation!=voiceGeneration || (onset!=null && !onset.SameChoices(offer.SourceStamp))) {
                Notice(L("请重新发起跨窗口复制。","Start a new cross-window copy."),true);
                return;
            }
            if(offer.Pair!=null) {
                var lease=BindCopyPair(offer.Pair,soundAtDispatch,phrase);
                if(lease==null || !lease.Current() || (phrase!=0 && (offer.Draft!=lease.Draft || onset==null)) ||
                    !SameWindowChoice(offer.From,offer.Pair.Here) || !SameWindowChoice(offer.To,offer.Pair.There)) {
                    Notice(L("请重新发起跨窗口复制。","Start a new cross-window copy."),true);
                    return;
                }
                spokenReviewJob=job;
                ShowWindowPair();
                await ReviewPairedCopy(new TransferRequest { Paired=true,Outbound=true,Source=offer.Source,
                    Destination=destination,Kind=TransferKind.Replace },lease,onset,stop,offer);
                return;
            }
            int sound=voice.OnsetVersion;
            status.Text=L("正在核对原窗口和新字段…","Checking both windows and the new field…");
            var from=await Snapshot(offer.From,false,stop,true);
            var field=NamedTransferField(from,offer.Source,true);
            if(field==null || !Desktop.ReviewableCopyText(field.Value) || !offer.Current ||
                Desktop.ChoiceStamp(from)!=offer.SourceStamp || voice.OnsetVersion!=sound) {
                Notice(L("来源已变化或请求已过期，未复制。","Source changed or request expired. Nothing copied."),true);
                return;
            }
            Shot to;
            try { to=await Snapshot(offer.To,false,stop,true); }
            catch(InvalidOperationException) {
                Notice(L("无法核实原目标窗口，未复制。","Could not verify the original destination. Nothing copied."),true);
                return;
            }
            var dest=NamedTransferField(to,destination,false);
            if(dest==null || !DictationLine.VisibleLine(dest.Name,180) || !offer.Current ||
                Desktop.ChoiceStamp(to)!=offer.DestinationStamp || voice.OnsetVersion!=sound) {
                Notice(L("无法核实原窗口和唯一目标字段，请重新发起复制。",
                    "Could not verify the original window and a unique field. Start a new copy."),true);
                return;
            }
            var direction=new TransferRequest { Outbound=true,Source=offer.Source,Destination=destination,
                Kind=TransferKind.Replace };
            status.Text=L("已更改目标字段 · 请重新确认","Destination revised · review again");
            await ReviewTransfer(from,field,to,dest,TransferKind.Replace,actionMode,stop,false,direction,offer);
        }
    }
}
