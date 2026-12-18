using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace AirPilot
{
    internal static class SpeechAudio
    {
        internal const int BytesPerSecond = 32000;
        internal const int MaxSeconds = 60;

        internal static long MeanSquare(byte[] pcm)
        {
            long energy = 0;
            for (int i = 0; i < pcm.Length - 1; i += 2)
            {
                int v = (short)(pcm[i] | pcm[i + 1] << 8);
                energy += v * v;
            }
            return pcm.Length < 2 ? 0 : energy / (pcm.Length / 2);
        }

        // Inspect one complete recording only. The natural 650 ms endpoint
        // and any softer samples in the internal pause remain in the copies.
        internal static bool SplitAtPause(byte[] pcm,out byte[] left,out byte[] right)
        {
            left=right=null;
            const int frame=BytesPerSecond/20, tail=13, minimum=7;
            if(pcm==null || pcm.Length>8*BytesPerSecond || pcm.Length%frame!=0)return false;
            var block=new byte[frame];
            int voiced=0,quiet=0,split=0,padding=0;
            for(int offset=0;offset<pcm.Length;offset+=frame) {
                Buffer.BlockCopy(pcm,offset,block,0,frame);
                // Replay the command detector's decision without rewriting
                // any samples. Low steady background can exceed 180 RMS in
                // both the internal pause and the real 650 ms ending.
                if(!SpeechSegments.CommandVoiced(block,MeanSquare(block))) { quiet++;continue; }
                // Leading quiet and single-frame gaps are not candidates.
                // Count actual voiced frames on each side, not elapsed time.
                if(voiced>0 && quiet>=2) {
                    if(split!=0 || quiet>=tail || voiced<minimum)return false;
                    split=offset;
                    padding=(tail-quiet)*frame;
                    voiced=0;
                }
                voiced++;
                quiet=0;
            }
            if(split==0 || voiced<minimum || quiet<tail)return false;
            left=new byte[split+padding];
            right=new byte[4*frame+pcm.Length-split];
            Buffer.BlockCopy(pcm,0,left,0,split);
            Buffer.BlockCopy(pcm,split,right,4*frame,pcm.Length-split);
            return true;
        }

        static VoiceProblem WaveError()
        {
            return new VoiceProblem("WAV · 16-bit PCM mono/stereo, 8–96 kHz, ≤60s · 请使用 60 秒以内的 PCM 音频");
        }

        // Decode only the selected PCM chunk. Never forward WAV tags, embedded
        // paths or other chunks to the local transcription endpoint.
        internal static byte[] ReadFile(string path)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new BinaryReader(input))
            {
                if (input.Length < 44 || input.Length > 24 * 1024 * 1024 || reader.ReadInt32() != 0x46464952)
                    throw WaveError();
                long end = (long)reader.ReadUInt32() + 8;
                if (end > input.Length || reader.ReadInt32() != 0x45564157) throw WaveError();
                int channels = 0, rate = 0;
                while (input.Position + 8 <= end)
                {
                    int tag = reader.ReadInt32();
                    int size = reader.ReadInt32();
                    long next = input.Position + size;
                    if (size < 0 || next > end) throw WaveError();
                    if (tag == 0x20746d66) // fmt
                    {
                        if (size < 16 || reader.ReadUInt16() != 1) throw WaveError();
                        channels = reader.ReadUInt16();
                        rate = reader.ReadInt32();
                        if (channels < 1 || channels > 2 || rate < 8000 || rate > 96000 ||
                            reader.ReadInt32() != rate * 2 * channels ||
                            reader.ReadUInt16() != 2 * channels || reader.ReadUInt16() != 16) throw WaveError();
                    }
                    else if (tag == 0x61746164) // data
                    {
                        if (channels == 0 || size == 0 || size % (2 * channels) != 0) throw WaveError();
                        int count = size / (2 * channels);
                        if (count > MaxSeconds * rate) throw WaveError();
                        var raw = reader.ReadBytes(size);
                        if (raw.Length != size) throw WaveError();
                        if (rate == 16000 && channels == 1) return raw;
                        var mono = new short[count];
                        for (int i = 0; i < count; i++)
                        {
                            int offset = i * channels * 2;
                            int sample = BitConverter.ToInt16(raw, offset);
                            if (channels == 2) sample = (sample + BitConverter.ToInt16(raw, offset + 2)) / 2;
                            mono[i] = (short)sample;
                        }
                        var pcm = new short[(int)((long)count * 16000 / rate)];
                        for (int i = 0; i < pcm.Length; i++)
                        {
                            double start = i * (rate / 16000.0);
                            int a = (int)start;
                            int b = Math.Min(count - 1, a + 1);
                            pcm[i] = (short)(mono[a] + (mono[b] - mono[a]) * (start - a));
                        }
                        var output = new byte[pcm.Length * 2];
                        Buffer.BlockCopy(pcm, 0, output, 0, output.Length);
                        return output;
                    }
                    input.Position = next + (size & 1);
                }
                throw WaveError();
            }
        }

        internal static byte[] Wave(byte[] pcm)
        {
            using (var stream = new MemoryStream(44 + pcm.Length))
            using (var w = new BinaryWriter(stream, Encoding.ASCII))
            {
                w.Write(0x46464952); w.Write(pcm.Length + 36); w.Write(0x45564157);
                w.Write(0x20746d66); w.Write(16); w.Write((short)1); w.Write((short)1);
                w.Write(16000); w.Write(BytesPerSecond); w.Write((short)2); w.Write((short)16);
                w.Write(0x61746164); w.Write(pcm.Length); w.Write(pcm);
                return stream.ToArray();
            }
        }
    }

    // SAPI probes Length and Seek(0, Current) even on a forward-only input.
    // A short read is EOF, so combine the 50 ms capture blocks until Read is full.
    internal sealed class SpeechStream : Stream
    {
        readonly BlockingCollection<byte[]> blocks = new BlockingCollection<byte[]>(200);
        byte[] current;
        int index;
        long position;
        internal void Add(byte[] block)
        {
            if (!blocks.TryAdd(block)) throw new VoiceProblem("Speech engine stalled · 语音引擎无响应，请重试");
        }
        internal void End()
        {
            blocks.TryAdd(new byte[SpeechAudio.BytesPerSecond / 2]);
            blocks.CompleteAdding();
        }
        public override int Read(byte[] buffer, int offset, int count)
        {
            int copied = 0;
            while (count > 0)
            {
                if (current == null || index == current.Length)
                {
                    index = 0;
                    if (!blocks.TryTake(out current, Timeout.Infinite)) break;
                }
                int n = Math.Min(current.Length - index, count);
                Buffer.BlockCopy(current, index, buffer, offset, n);
                index += n; count -= n; offset += n; copied += n;
            }
            position += copied;
            return copied;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing) blocks.Dispose();
            base.Dispose(disposing);
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            if (origin == SeekOrigin.Current && offset == 0) return position;
            throw new NotSupportedException();
        }
        public override bool CanRead { get { return true; } }
        public override bool CanSeek { get { return false; } }
        public override bool CanWrite { get { return false; } }
        public override long Length { get { return Int64.MaxValue; } }
        public override long Position { get { return position; } set { throw new NotSupportedException(); } }
        public override void Write(byte[] b, int o, int n) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); }
        public override void Flush() { }
    }

    // For Whisper, avoid posting silence. In continuous mode keep ~250 ms
    // pre-roll and end a phrase after 650 ms of quiet or 25 s of speech.
    internal sealed class SpeechSegments : IDisposable
    {
        readonly bool live;
        readonly Action<byte[]> emit, preview;
        internal event Action<long> Started;
        internal event Action<long> FramePower;
        // A noise gate can supply digital silence after speech. This copy
        // never closes the phrase. Only the real 650 ms boundary can do so.
        internal event Action<byte[]> QuietTail;
        // A checkbox command must retain its beginning, including a possible
        // negation. Stop offering hypotheses once they would omit that prefix.
        internal event Action PrefixLimitReached;
        // Byte offset within this phrase, before any decoder padding. A
        // quiet-tail preview carries the same offset as its last loud frame.
        internal int LastVoiced { get; private set; }
        long firstLoudAt, lastFrameAt=Stopwatch.GetTimestamp();
        readonly MemoryStream speech = new MemoryStream();
        readonly Queue<byte[]> lead = new Queue<byte[]>();
        int voiced, silence;
        bool speaking, openingScroll;
        int tailOffers, resumedVoice, missingLead;
        readonly bool padCommandLead,fineScroll;
        readonly ScrollOnset scrollOnset;
        const int EndSilence=650*32;
        const int RollingBytes=6*SpeechAudio.BytesPerSecond, DictationBytes=12*SpeechAudio.BytesPerSecond;
        readonly int firstPreview, previewInterval, secondInterval, scrollBurst, fullPreviewInterval;
        readonly bool fastPreview,shortFrames,quickToggle,screenBackground;
        int nextPreview, quietPreview, pairedHints;

        internal SpeechSegments(bool live, Action<byte[]> emit, Action<byte[]> preview = null, Action started = null,
              bool fastPreview = false, bool scrollControl = false, bool independentDictation = false,
              bool shareDecoder = false, bool fullDictation = false, bool shortFrames = false, bool toggleControl = false,
              bool screenBackground = false, bool padCommandLead = false, bool nativeScroll = false,
              bool nativeEnglishDictation = false)
        {
            this.live = live;
            this.emit = emit;
            this.preview = preview;
            if(started!=null)Started+=delegate { started(); };
            this.fastPreview = fastPreview;
            this.screenBackground=screenBackground && live && !scrollControl && !fullDictation && !toggleControl;
            this.padCommandLead=padCommandLead && this.screenBackground;
            quickToggle=toggleControl && fastPreview && scrollControl && shortFrames;
            fineScroll=nativeScroll && !toggleControl && shortFrames && fastPreview && scrollControl;
            if(fineScroll)scrollOnset=new ScrollOnset();
            this.shortFrames=quickToggle || (shortFrames && fastPreview && scrollControl && (!shareDecoder || fineScroll));
            // The separate local hint decoder can overlap the first two
            // dictation hypotheses with the start of the phrase. Return to
            // normal cadence afterwards. Shared final decoders keep priority.
            bool early=fastPreview && independentDictation && !scrollControl;
            firstPreview = SpeechAudio.BytesPerSecond * (early ? 4 : fastPreview ? 5 : 7) / 10;
            nextPreview = this.shortFrames ? SpeechAudio.BytesPerSecond*4/10 : firstPreview;
            // Look for two matching directions early. Back off sooner when
            // the same local decoder also has to handle the final audio.
            scrollBurst = fastPreview && scrollControl ? SpeechAudio.BytesPerSecond * (shareDecoder && !fineScroll ? 1 : 2) : 0;
            openingScroll=scrollBurst>0;
            pairedHints=openingScroll && shareDecoder && !fineScroll?4:0;
            previewInterval = SpeechAudio.BytesPerSecond * (fastPreview ? (scrollControl && !shareDecoder ? 2 : 3) : 8) / 10;
            secondInterval=early?SpeechAudio.BytesPerSecond/5:previewInterval;
            // A stable dictation draft must still start at the beginning of
            // the phrase. Slow down as the prefix grows, especially when
            // previews and the final utterance share one decoder.
            if(live && fastPreview && fullDictation && !scrollControl)
                // English punctuation can oscillate for seconds. Give the local
                // worker more chances to establish three exact matches without
                // increasing the six-second cap on ordinary rolling previews.
                fullPreviewInterval=SpeechAudio.BytesPerSecond*(nativeEnglishDictation?15:shareDecoder?20:12)/20;
            quietPreview=firstPreview;
        }
        // A separate local recognizer can consume a quick pair per 200 ms
        // cycle. Space out the intermediate preview and use the next real
        // capture block for the pair. Don't replay missed deadlines.
        int NextScrollSample(int length)
        {
            const int frame=SpeechAudio.BytesPerSecond/40, cycle=8*frame;
            int phase=(length+cycle/2)%cycle;
            // During the first half-second of direction recognition, split
            // the two 100 ms gaps. The native queue can discard either hint
            // if it falls behind. Only fresh voiced audio can count twice.
            if(fineScroll && length>=20*frame && length<38*frame && phase>=3*frame && phase<5*frame)
                return 5*frame-phase;
            int next=phase<3*frame?3*frame:phase<7*frame?7*frame:cycle;
            return next-phase;
        }
        static int QuietLead(byte[] data)
        {
            // Drop 100 ms only if the first 150 ms are near silence.
            const int block=SpeechAudio.BytesPerSecond/20;
            for(int i=0;i<3*block;i+=2) {
                int sample=(short)(data[i] | data[i+1]<<8);
                if(sample>10 || sample< -10)return 0;
            }
            return 2*block;
        }
        // A 50 ms frame spans exactly 2.5 or 3 mains cycles. The sine and
        // cosine projections are orthogonal, regardless of starting phase.
        // Require almost all energy to be explained by that one frequency.
        static bool MainsHum(byte[] pcm,long energy,int hz)
        {
            double step=2*Math.PI*hz/16000, c=Math.Cos(step),s=Math.Sin(step);
            double x=1,y=0,re=0,im=0;
            for(int i=0;i<pcm.Length;i+=2) {
                int sample=(short)(pcm[i] | pcm[i+1]<<8);
                re+=sample*x;
                im+=sample*y;
                double next=x*c-y*s;
                y=x*s+y*c;
                x=next;
            }
            return 2*(re*re+im*im)>=0.94*800*energy;
        }

        // No calibration interval or moving threshold. Only classify a
        // complete, low-energy command frame. A structured sound, including
        // weak voiced speech, must retain the usual interruption path.
        internal static bool CommandVoiced(byte[] pcm,long power)
        {
            return power>=180*180 && !SteadyNoiseHz(pcm,power).HasValue;
        }
        // Zero denotes white noise. A weak or ambiguous signal has no match.
        internal static int? SteadyNoiseHz(byte[] pcm,long power)
        {
            if(pcm.Length!=1600 || power<180*180 || power>280*280)return null;
            long energy=power*800, adjacent=0, block=0;
            int previous=0;
            bool steady=true;
            for(int i=0;i<pcm.Length;i+=2) {
                int sample=(short)(pcm[i] | pcm[i+1]<<8);
                adjacent+=sample*previous;
                previous=sample;
                block+=sample*sample;
                if(sample*sample>25*power)return null;
                if((i+2)%400==0) {
                    if(4*block<0.5*energy || 4*block>1.6*energy)steady=false;
                    block=0;
                }
            }
            if(adjacent>0.9*energy) {
                if(MainsHum(pcm,energy,50))return 50;
                if(MainsHum(pcm,energy,60))return 60;
                return null;
            }
            // White noise has similar energy in all four quarters and
            // negligible correlation at several short sample offsets.
            if(!steady || Math.Abs(adjacent)>0.18*energy)return null;
            for(int lag=2;lag<=32;lag*=2) {
                long correlation=0;
                for(int i=2*lag;i<pcm.Length;i+=2)
                    correlation+=(short)(pcm[i] | pcm[i+1]<<8)*(short)(pcm[i-2*lag] | pcm[i-2*lag+1]<<8);
                if(Math.Abs(correlation)>0.18*energy)return null;
            }
            return 0;
        }
        // A soft 25 ms syllable boundary can split a pair of otherwise
        // voiced 50 ms blocks. Keep the original energy test for onset only.
        // Require loud endpoints spanning at least 100 ms. When the fourth
        // block is soft, allow one more block to confirm the onset. Never
        // assign voiced progress or a direction vote to the soft block.
        sealed class ScrollOnset
        {
            readonly long[] powers=new long[5],times=new long[5];
            const long threshold=180*180;
            int count;
            internal bool Add(long power,long at,ref long onset)
            {
                if(count==powers.Length) {
                    Array.Copy(powers,1,powers,0,4);
                    Array.Copy(times,1,times,0,4);
                    count--;
                }
                times[count]=at;
                powers[count++]=power;
                if(power<threshold)return false;
                for(int i=0;i+4<=count;i++) {
                    if(powers[i]<threshold || powers[i]+powers[i+1]<2*threshold ||
                        powers[i+2]+powers[i+3]<2*threshold)continue;
                    onset=times[i];
                    count=0;
                    return true;
                }
                return false;
            }
        }
        internal void Add(byte[] pcm)
        {
            AddAt(pcm,Stopwatch.GetTimestamp());
        }
        internal void AddAt(byte[] pcm,long receivedAt)
        {
            long power = SpeechAudio.MeanSquare(pcm);
            var measured = FramePower;
            if (measured != null) measured(power);
            bool loud = screenBackground ? CommandVoiced(pcm,power) : power >= 180 * 180;
            if (!live)
            {
                speech.Write(pcm, 0, pcm.Length);
                speaking |= loud;
                return;
            }
            long prior=lastFrameAt;
            lastFrameAt=Math.Max(prior,receivedAt);
            if (!speaking)
            {
                lead.Enqueue(pcm);
                if (lead.Count > (shortFrames?12:6)) lead.Dequeue();
                // Don't backdate a frame past the preceding delivery or
                // the beginning of this capture session.
                long at=Math.Max(prior,receivedAt-(long)pcm.Length*Stopwatch.Frequency/SpeechAudio.BytesPerSecond);
                if(fineScroll) {
                    if(!scrollOnset.Add(power,at,ref firstLoudAt))return;
                } else {
                    voiced=loud?voiced+1:0;
                    if(voiced==1)firstLoudAt=at;
                    if(voiced<(shortFrames?4:2))return;
                }
                speaking = true;
                var started=Started;
                if(started!=null)started(firstLoudAt);
                // A command may start before four 50 ms pre-roll frames
                // have accumulated. Restore that context for the native
                // English final only. Never delay or pad live input or hints.
                if(padCommandLead && pcm.Length==1600)missingLead=(6-lead.Count)*1600;
                while (lead.Count > 0)
                {
                    byte[] chunk = lead.Dequeue();
                    speech.Write(chunk, 0, chunk.Length);
                }
            }
            else speech.Write(pcm, 0, pcm.Length);
            if(loud) {
                LastVoiced=(int)speech.Length;
                if(tailOffers==1)resumedVoice+=pcm.Length;
            }
            silence = loud ? 0 : silence + pcm.Length;
            if (silence >= EndSilence || speech.Length >= SpeechAudio.BytesPerSecond * 25)
            {
                emit(FinalAudio());
                missingLead=0;
                speech.SetLength(0);
                LastVoiced=0;
                tailOffers=resumedVoice=0;
                speaking = false;
                openingScroll=false;
                voiced = silence = 0;
                nextPreview = quietPreview = firstPreview;
            }
            else if(speech.Length>RollingBytes && PrefixLimitReached!=null)
            {
                if(speech.Length-pcm.Length<=RollingBytes)PrefixLimitReached();
            }
            else if (preview != null && ((loud && speech.Length >= nextPreview) ||
                // Decode a short word as soon as the first 50 ms of quiet
                // arrive. Keep the 100 ms opportunity if that was too early.
                (fastPreview && (silence == SpeechAudio.BytesPerSecond / 20 || silence == SpeechAudio.BytesPerSecond / 10) &&
                 speech.Length >= quietPreview)))
            {
                int length = (int)speech.Length;
                bool extended=fullPreviewInterval>0 && length>RollingBytes;
                // Never send a clipped suffix as a new dictation prefix.
                // Leave quiet and over-budget audio for the full final.
                if(extended && (!loud || length>DictationBytes))return;
                // After a one-second burst, ease the shared decoder back to
                // its 300 ms interval with two pairs of fresh samples. A
                // 150 ms gap between pairs leaves the decoder time to drain.
                bool opening=openingScroll && (length<SpeechAudio.BytesPerSecond ||
                    (length==SpeechAudio.BytesPerSecond && pairedHints==0));
                int interval;
                bool quick=quickToggle && length<SpeechAudio.BytesPerSecond*2;
                if(quick) {
                    // Bound the burst. The queue retains only the latest
                    // prefix, so a busy decoder never plays back a backlog.
                    interval=SpeechAudio.BytesPerSecond/(length<SpeechAudio.BytesPerSecond*3/5 ||
                        length>=SpeechAudio.BytesPerSecond*8/5?10:20);
                }
                else if(extended)interval=fullPreviewInterval;
                else if(shortFrames && opening)interval=length<firstPreview?firstPreview-length:NextScrollSample(length);
                else if(opening) {
                    // The independent decoder can check the next fresh
                    // 50 ms frame during the brief opening direction. Keep
                    // the shared decoder and all subsequent phrases paced.
                    bool dense=scrollBurst>SpeechAudio.BytesPerSecond &&
                        length>=SpeechAudio.BytesPerSecond*7/10 && length<SpeechAudio.BytesPerSecond*9/10;
                    interval=SpeechAudio.BytesPerSecond/(dense?20:10);
                }
                else if(openingScroll && pairedHints>0) {
                    opening=true;
                    interval=SpeechAudio.BytesPerSecond*(pairedHints%2==0?3:1)/20;
                    pairedHints--;
                } else interval=length<(fineScroll && !openingScroll?SpeechAudio.BytesPerSecond:scrollBurst)?
                    SpeechAudio.BytesPerSecond*3/20:
                    nextPreview==firstPreview?secondInterval:previewInterval;
                nextPreview=length+interval;
                quietPreview=opening || extended?nextPreview:length+interval/2;
                if(opening)quietPreview=Math.Max(quietPreview,length+SpeechAudio.BytesPerSecond/10);
                // Padding never changes the original PCM queued for Final.
                int count = extended?length:Math.Min(length,RollingBytes);
                if(shortFrames && opening && !quick)count-=QuietLead(speech.GetBuffer());
                var snapshot = new byte[count + SpeechAudio.BytesPerSecond * (quick?2:shortFrames && opening?7:6) / 20];
                Buffer.BlockCopy(speech.GetBuffer(), length - count, snapshot, 0, count);
                preview(snapshot);
            }
            // A mid-sentence pause can consume the first prediction. Allow
            // just one replacement after 350 ms of actual voiced audio. The
            // intervening silence and synthetic padding earn no credit.
            if(QuietTail!=null && (tailOffers==0 || (tailOffers==1 && resumedVoice>=350*32)) &&
                silence>=200*32 && silence<=350*32 &&
                missingLead+LastVoiced+EndSilence<=RollingBytes) {
                // Avoid spending a second inference on normal background
                // noise. Require the last 100 ms to be exactly zero.
                var samples=speech.GetBuffer();
                int length=(int)speech.Length;
                for(int i=length-100*32;i<length;i++)if(samples[i]!=0)return;
                // Match the ordinary final's exact PCM layout, including
                // any missing English pre-roll. The capture stays untouched.
                var predicted=FinalAudio(EndSilence-silence);
                tailOffers++;
                QuietTail(predicted);
            }
        }
        byte[] FinalAudio(int padTail=0)
        {
            if(missingLead==0 && padTail==0)return speech.ToArray();
            int length=(int)speech.Length;
            var padded=new byte[missingLead+length+padTail];
            Buffer.BlockCopy(speech.GetBuffer(),0,padded,missingLead,length);
            return padded;
        }
        internal byte[] Remaining() { return speaking && speech.Length > 0 ? FinalAudio() : null; }
        public void Dispose() { speech.Dispose(); }
    }

    // Use event-driven winmm capture to avoid microphone files and managed
    // callbacks on the driver's audio thread. Only the capture worker owns buffers.
    internal static class Microphone
    {
        [StructLayout(LayoutKind.Sequential, Pack = 2)]
        struct Format
        {
            public ushort Tag, Channels;
            public int Rate, BytesPerSecond;
            public ushort Align, Bits, Extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public IntPtr Data;
            public uint Length, Recorded;
            public IntPtr User;
            public uint Flags, Loops;
            public IntPtr Next, Reserved;
        }

        [DllImport("winmm.dll")] static extern uint waveInOpen(out IntPtr h, uint id, ref Format format, IntPtr signal, IntPtr user, uint flags);
        [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern uint waveInAddBuffer(IntPtr h, IntPtr header, int size);
        [DllImport("winmm.dll")] static extern uint waveInStart(IntPtr h);
        [DllImport("winmm.dll")] static extern uint waveInReset(IntPtr h);
        [DllImport("winmm.dll")] static extern uint waveInClose(IntPtr h);

        static void Check(uint status)
        {
            if (status != 0) throw new VoiceProblem("Microphone unavailable · 请检查默认麦克风和录音权限 (" + status + ")");
        }

        internal static void Read(Action<byte[]> sink, Func<bool> stopped, bool continuous)
        {
            ReadFrames(sink,stopped,continuous,SpeechAudio.BytesPerSecond/20);
        }
        internal static void ReadShortFrames(Action<byte[]> sink, Func<bool> stopped, bool continuous)
        {
            ReadFrames(sink,stopped,continuous,SpeechAudio.BytesPerSecond/40);
        }
        static void ReadFrames(Action<byte[]> sink,Func<bool> stopped,bool continuous,int bytes)
        {
            const uint callbackEvent = 0x50000, done = 1;
            int size = Marshal.SizeOf(typeof(Header)), prepared = 0;
            var headers = new IntPtr[SpeechAudio.BytesPerSecond*3/5/bytes];
            var format = new Format { Tag = 1, Channels = 1, Rate = 16000, BytesPerSecond = 32000, Align = 2, Bits = 16 };
            if (stopped()) return;
            using (var signal = new AutoResetEvent(false))
            {
                IntPtr device;
                Check(waveInOpen(out device, UInt32.MaxValue, ref format, signal.SafeWaitHandle.DangerousGetHandle(),
                    IntPtr.Zero, callbackEvent));
                try
                {
                    for (int n = 0; n < headers.Length; n++)
                    {
                        IntPtr ptr = headers[n] = Marshal.AllocHGlobal(size + bytes);
                        Marshal.StructureToPtr(new Header { Data = IntPtr.Add(ptr, size), Length = (uint)bytes }, ptr, false);
                        Check(waveInPrepareHeader(device, ptr, size));
                        prepared++;
                        Check(waveInAddBuffer(device, ptr, size));
                    }
                    if (stopped()) return;
                    Check(waveInStart(device));
                    int next = 0, recorded = 0, drained = 0;
                    bool closing = false;
                    while (true)
                    {
                        if (stopped() && !closing)
                        {
                            Check(waveInReset(device));
                            closing = true;
                        }
                        IntPtr ptr = headers[next];
                        var header = (Header)Marshal.PtrToStructure(ptr, typeof(Header));
                        if ((header.Flags & done) == 0)
                        {
                            if (closing) break;
                            signal.WaitOne(30);
                            continue;
                        }
                        if (header.Recorded > 0 && header.Recorded <= bytes)
                        {
                            if (!continuous && (recorded += (int)header.Recorded) > SpeechAudio.MaxSeconds * SpeechAudio.BytesPerSecond)
                                throw new VoiceProblem("60 s limit · 单次录音请控制在 60 秒内");
                            var pcm = new byte[header.Recorded];
                            Marshal.Copy(header.Data, pcm, 0, pcm.Length);
                            sink(pcm);
                        }
                        if (!closing) Check(waveInAddBuffer(device, ptr, size));
                        next = (next + 1) % headers.Length;
                        if (closing && ++drained == headers.Length) break;
                    }
                }
                finally
                {
                    waveInReset(device);
                    for (int i = 0; i < headers.Length; i++)
                    {
                        if (headers[i] == IntPtr.Zero) continue;
                        if (i >= prepared || waveInUnprepareHeader(device, headers[i], size) == 0)
                            Marshal.FreeHGlobal(headers[i]);
                    }
                    waveInClose(device);
                }
            }
        }
    }
}
