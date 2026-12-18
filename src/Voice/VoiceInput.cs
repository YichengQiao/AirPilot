using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using System.Speech.Synthesis;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    // The local HTTP recognizer can own clients for one decoder worker.
    // In-memory recognizers do not require a transport or a lifetime.
    internal interface ILocalSpeechTransport : IDisposable
    {
        void Prepare();
    }

    // Each Start/LoadWave snapshots settings for the entire session. UI hosts
    // supply a FIFO dispatcher that runs callbacks on the Start/Cancel thread.
    public sealed partial class VoiceInput : IDisposable
    {
        internal const int PreviewTimeoutMs=1500;

        // Implemented only in isolated tests. No audio or text crosses these
        // probes. Other builds omit the calls and their arguments.
        partial void OnToggleTransport(Session source,string stage,int voiced,int bytes);
        partial void OnPredecodeCompleted();
        partial void OnPredecodeCompared(int phrase,bool attempted,bool identical);
        partial void OnCommandDecode(int phrase,string stage);
        partial void TraceQuietTail(SpeechSegments detector,Func<int> number);
        partial void OnHintSkipped(int phrase);
        public string Language { get; set; }
        public string Endpoint { get; set; }
        public string Key { get; set; }
        public string Model { get; set; }
        public bool WhisperPartials { get; set; }
        // Only the isolated bilingual launcher owns a second recognizer.
        internal string HintEndpoint { get; set; }
        // Set by the approved built-in route, never inferred from a model name.
        internal bool LocalDictationPreviews { get; set; }
        // Raw 16 kHz mono PCM. A session uses exactly one recognition route.
        internal Func<byte[],string,CancellationToken,string> PortableTranscribe { get; set; }
        public event Action<string> Partial, Final, Error;
        public event Action Stopped;
        public event Action SpeechStarted;
        // An HTTP result may arrive after the next onset. Keep both ends of
        // each phrase paired without exposing audio to the window observer.
        internal event Action<int> PhraseStarted;
        // Set just before the corresponding dispatcher callback. A delayed
        // UI callback cannot make a later drawing precede an earlier onset.
        internal long DetectedAt { get; private set; }
        internal event Action<int> PhraseMissed;
        internal event Action<int,string> PhrasePartial;
        // Only valid inside PhrasePartial. Zero means no measured PCM offset
        // (for example, Windows speech recognition).
        internal int ScrollVoiced { get; private set; }
        internal bool FineScroll
        {
            get { lock(gate)return active!=null && active.NativeScroll; }
        }
        internal event Action<int,string> PhraseReady;
        // Optional evidence for one final, scoped to delivery on the UI
        // thread. Keep the recognizer's original transcript unchanged.
        internal sealed class Parts
        {
            internal readonly string First,Next;
            internal Parts(string first,string next) { First=first;Next=next; }
        }
        // Only the built-in parser registers for private, pre-boundary
        // checks. Replacing the ordinary callback revokes that permission.
        Func<string,byte[],Func<byte[],string>,Parts> LocalPause { get; set; }
        internal Func<string,byte[],Func<byte[],string>,Parts> CheckPause { get; set; }
        internal Parts PausedWords { get; private set; }
        internal bool UnconfirmedPause { get; private set; }
        // Only the local command parser supplies this optional second reading.
        // Never publish it as a partial, a second final or an executable turn.
        internal string AlternateDraft { get; private set; }
        partial void ReadAlternative(string text,byte[] pcm,Func<byte[],string> read,ref string alternative);
        internal event Action<int> CommandSegmentClosed;
        internal event Action<int> DictationSegmentClosed;
        internal event Action DictationCaptured;
        internal Action<Action> Post { get; set; }
        // Only detach an active lease under gate. Run its cancellation after
        // releasing the session lock, without waiting for a UI message.
        internal Func<int,Action> RevokeInput { get; set; }
        internal Func<string,bool> DictationHalt { get; set; }
        int onsetVersion;
        internal int OnsetVersion { get { return Volatile.Read(ref onsetVersion); } }
        // Poll from the UI. Audio frames never enqueue dispatcher work.
        internal int CommandLevel
        {
            get {
                var session=Volatile.Read(ref active);
                if(session==null || !session.Commands)return 0;
                int level=session.RecentLevel;
                return session.Finishing || session.Canceled || session!=Volatile.Read(ref active) ? 0 : level;
            }
        }
        // The dispatcher may be delivering the preceding phrase after the
        // audio thread has already observed the user's next interruption.
        bool CommandCurrent(int phrase)
        {
            return !disposed && active!=null && active.Commands && !active.Canceled && !active.Finishing &&
                (phrase==0 || (active.LatestPhrase==phrase && !active.Retired(phrase)));
        }
        internal bool CommandSession(int phrase=0)
        {
            lock(gate)return CommandCurrent(phrase);
        }
        // The dispatcher may still be waiting for an onset or a slow final
        // from the old window. Retire the entire detected prefix atomically
        // with respect to Onset. Keep the device and phrase numbering. An
        // explicit button press retires everything detected up to this lock.
        internal bool RetireCommands(int? sound=null,int phrase=0)
        {
            lock(gate) {
                if((sound.HasValue && sound.Value!=onsetVersion) || !CommandCurrent(phrase))return false;
                active.RetiredThrough=active.LatestPhrase;
                return true;
            }
        }
        internal bool CaptureReleased { get { return captureSlot.CurrentCount==1; } }
        internal bool DictationOpen
        {
            get { lock(gate)return active!=null && active.DictationLimit>0 && !active.Finishing && !active.Canceled; }
        }
        // The audio worker retires the previous draft before notifying the
        // dispatcher. A slow final never reopens a retired segment.
        internal bool DictationAccepting(int phrase)
        {
            lock(gate)return active!=null && !active.Finishing && !active.Canceled &&
                phrase>0 && phrase<=active.DictationLimit && phrase==active.ClosedSegments+1;
        }

        readonly object gate = new object();
        // Cancellation retires callbacks immediately, but the device worker
        // still owns its handle until record returns. Only workers wait here.
        readonly SemaphoreSlim captureSlot = new SemaphoreSlim(1,1);
        readonly Action<Action<byte[]>, Func<bool>, bool> record,shortFrames;
        Session active;
        SpeechSynthesizer speaker;
        int playback, generation;
        bool disposed;

        public VoiceInput() : this(Microphone.Read,Microphone.ReadShortFrames) { }
        internal VoiceInput(Action<Action<byte[]>, Func<bool>, bool> capture,
            Action<Action<byte[]>, Func<bool>, bool> shortCapture=null)
        {
            record = capture;
            shortFrames=shortCapture;
            Language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh" ? "zh-CN" : "en-US";
            Model = "whisper-1";
            Endpoint = Key = "";
        }

        public static string[] Languages()
        {
            try { return SpeechRecognitionEngine.InstalledRecognizers().Select(r => r.Culture.Name).Distinct().ToArray(); }
            catch (Exception) { return new string[0]; }
        }

        public void Start(bool continuous) { Begin(continuous, null); }
        internal void StartDictation(CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Begin(true,null,1,stop);
        }
        internal void StartPairedDictation(CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            Begin(true,null,2,stop);
        }
        internal void StartScrolling(CancellationToken stop,Action<int> freeze)
        {
            if(freeze==null)throw new ArgumentNullException("freeze");
            stop.ThrowIfCancellationRequested();
            Begin(true,null,0,stop,freeze);
        }
        // One approved change. Stop capture at the first acoustic boundary.
        // The worker can revoke an unclaimed action even if the UI is busy.
        internal void StartToggle(CancellationToken stop,Action<int> freeze,Action<int,string,bool,int> evidence,
            Action closed=null)
        {
            if(freeze==null || evidence==null)throw new ArgumentNullException();
            stop.ThrowIfCancellationRequested();
            Begin(true,null,1,stop,freeze,evidence,closed);
        }
        public void LoadWave(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Select a WAV file.");
            Begin(false, path);
        }

        void Begin(bool continuous,string file,int dictationLimit=0,CancellationToken lifetime=default(CancellationToken),
            Action<int> freeze=null,Action<int,string,bool,int> evidence=null,Action closed=null)
        {
            Silence();
            Session previous, next;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("VoiceInput");
                next = new Session(this,continuous,file,dictationLimit,lifetime,freeze,evidence,closed);
                previous = active;
                if(previous!=null && previous.ToggleEvidence!=null)previous.SealCapture();
                ++generation;
                active = next;
            }
            if (previous != null) previous.Abort();
            Task.Factory.StartNew(next.Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Finish()
        {
            lock (gate) if (active != null) active.SealCapture();
        }

        public void Cancel()
        {
            Session session;
            int at;
            // Even a naturally finished session may have a queued transcript.
            lock (gate) {
                at = ++generation; session = active; active = null;
                if(session!=null && session.ToggleEvidence!=null)session.SealCapture();
            }
            if (session == null) return;
            session.Abort();
            Publish(at, Stopped);
        }

        // Check at delivery, not just before posting. A new recording can start
        // while the UI is busy. Normal completion keeps its final result valid.
        void Publish(int at, Action handler)
        {
            if (handler == null) return;
            Action deliver = () => {
                lock (gate) if (disposed || generation != at) return;
                handler();
            };
            var post = Post;
            if (post == null) deliver();
            else post(deliver);
        }

        void Notify(Session source, Action<string> handler, string value)
        {
            if (handler == null) return;
            int at;
            lock (gate)
            {
                if (disposed || active != source) return;
                at = generation;
            }
            Publish(at, () => { if(!source.Canceled)handler(value); });
        }

        void Onset(Session source,int phrase,long detected)
        {
            var began=PhraseStarted;
            var started=SpeechStarted;
            var revoke=RevokeInput;
            Action cancel=null;
            int at;
            lock(gate)
            {
                if(disposed || active!=source || source.Canceled)return;
                at=generation;
                if(source.Continuous) {
                    source.LatestPhrase=phrase;
                    Interlocked.Increment(ref onsetVersion);
                    // Only onsets within this recording's explicit phrase
                    // budget can consume its field lease.
                    // A scrolling session must freeze the current motion before
                    // the recognizer or UI can interpret the new direction.
                    if(source.Freeze!=null)source.Freeze(phrase);
                    else if(revoke!=null && phrase>source.DictationLimit)cancel=revoke(phrase);
                }
            }
            if(cancel!=null)cancel();
            if(began==null && started==null)return;
            Publish(at,delegate {
                if(source.Canceled || source.Retired(phrase))return;
                DetectedAt=detected;
                if(began!=null)began(phrase);
                if(started!=null && !source.Retired(phrase))started();
            });
        }

        // A stop can finish decoding just after the acoustic boundary. It can
        // still revoke this lease, but cannot contradict a completed final.
        void CheckDictationHalt(Session source,int phrase,string text,bool final)
        {
            if(source.ToggleEvidence!=null || phrase<=0 || phrase>source.DictationLimit || text.Length==0)return;
            // Finals are serialized. Retire in-flight hints before matching
            // the final itself, even if the dispatcher is still blocked.
            if(final)source.FinalPhrase=phrase;
            var halt=DictationHalt;
            if(halt==null || RevokeInput==null || !halt(text))return;
            Action cancel;
            lock(gate) {
                var revoke=RevokeInput;
                if(disposed || active!=source || source.Canceled || revoke==null || source.Halted ||
                    phrase>source.LatestPhrase || (!final && phrase<=source.FinalPhrase))return;
                source.Halted=true;
                cancel=revoke(phrase);
            }
            if(cancel!=null)cancel();
        }

        // The callback only updates this recording's thread-safe intent.
        // It must never dispatch UI work, perform input or call this host.
        void ToggleResult(Session source,int phrase,string text,bool final,int voiced)
        {
            if(source.ToggleEvidence==null)return;
            lock(gate) {
                if(disposed || active!=source || source.Canceled || source.FinalPhrase!=0 ||
                    (!final && (source.Finishing || source.HintsClosed)))return;
                if(final)source.FinalPhrase=phrase;
                OnToggleTransport(source,"host",voiced,0);
                source.ToggleEvidence(phrase,text,final,voiced);
            }
        }

        // A hypothesis belongs to an open phrase, not just a recording. The
        // provider may have closed that phrase while the dispatcher was busy.
        void Preview(Session source,int phrase,string text,Func<bool> current,int voiced=0)
        {
            if(source.ToggleEvidence!=null && current())ToggleResult(source,phrase,text,false,voiced);
            // An empty recognition breaks a pair of direction votes and
            // revokes a tentative scroll. It is never a draft or command.
            var partial=text.Length==0?null:Partial;
            var tagged=text.Length==0 && source.Freeze==null?null:PhrasePartial;
            if(phrase<=0 || (partial==null && tagged==null))return;
            Notify(source,value=>{
                if(source.Retired(phrase) || source.Finishing || source.HintsClosed || !current() || (source.Paired && !DictationAccepting(phrase)))return;
                if(partial!=null)partial(value);
                // An existing Partial handler can stop or replace the session.
                if(tagged==null || source.Retired(phrase) || source.Finishing || source.HintsClosed || !current() || (source.Paired && !DictationAccepting(phrase)))return;
                lock(gate)if(disposed || active!=source)return;
                int previous=ScrollVoiced;
                ScrollVoiced=voiced;
                try { tagged(phrase,value); }
                finally { ScrollVoiced=previous; }
            },text);
        }

        void Transcript(Session source,int phrase,string text,Parts parts=null,bool unconfirmedPause=false,string alternative=null)
        {
            ToggleResult(source,phrase,text,true,0);
            CheckDictationHalt(source,phrase,text,true);
            var ready=PhraseReady;
            var final=Final;
            if(ready==null && final==null)return;
            Notify(source,value=>{
                if(source.Retired(phrase))return;
                OnCommandDecode(phrase,"delivered");
                PausedWords=parts;
                UnconfirmedPause=unconfirmedPause;
                AlternateDraft=alternative;
                try { if(ready!=null)ready(phrase,value); }
                finally { PausedWords=null;UnconfirmedPause=false;AlternateDraft=null; }
                if(final!=null && !source.Retired(phrase))final(value);
            },text);
        }

        void Unclear(Session source,int phrase)
        {
            ToggleResult(source,phrase,"",true,0);
            var missed=PhraseMissed;
            if(missed!=null && phrase>0)Notify(source,_=>{if(!source.Retired(phrase))missed(phrase);},"");
        }

        void Completed(Session session)
        {
            int at;
            lock (gate)
            {
                if (active != session || disposed) return;
                active = null;
                at = generation;
            }
            Publish(at, Stopped);
        }

        // Local Windows speech synthesis. Don't play our answer back into the mic.
        public void Speak(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return;
            Silence();
            int id, at;
            string language = Language;
            lock (gate)
            {
                if (disposed || active != null) return;
                id = ++playback;
                at = generation;
            }
            Task.Run(() =>
            {
                try
                {
                    using (var synth = new SpeechSynthesizer())
                    using (var finished = new ManualResetEvent(false))
                    {
                        var voice = synth.GetInstalledVoices().FirstOrDefault(v => v.Enabled &&
                            String.Equals(v.VoiceInfo.Culture.Name, language, StringComparison.OrdinalIgnoreCase));
                        if (voice != null) synth.SelectVoice(voice.VoiceInfo.Name);
                        synth.SpeakCompleted += (sender, e) => finished.Set();
                        try
                        {
                            lock (gate)
                            {
                                if (id != playback || disposed || active != null) return;
                                speaker = synth;
                                synth.SpeakAsync(text);
                            }
                            finished.WaitOne();
                        }
                        finally { lock (gate) if (speaker == synth) speaker = null; }
                    }
                }
                catch (Exception)
                {
                    Publish(at, () => {
                        lock (gate) if (id != playback) return;
                        var error = Error;
                        if (error != null) error("Windows speech playback unavailable · 无法播放，请检查系统语音和输出设备");
                    });
                }
            });
        }

        public void Silence()
        {
            lock (gate)
            {
                ++playback;
                if (speaker != null)
                {
                    try { speaker.SpeakAsyncCancelAll(); }
                    catch (InvalidOperationException) { }
                }
            }
        }

        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; }
            Cancel();
            Silence();
        }

        sealed class Session
        {
            readonly VoiceInput host;
            readonly bool continuous, whisperPartials, localDictationPreviews, anticipateSilence, prepareClient, screenBackground;
            internal bool Continuous { get { return continuous; } }
            internal bool Commands { get { return continuous && DictationLimit==0 && Freeze==null; } }
            int level;
            long levelAt;
            internal int RecentLevel
            {
                get {
                    long at=Volatile.Read(ref levelAt);
                    return at==0 || Stopwatch.GetTimestamp()-at>Stopwatch.Frequency/4 ? 0 : Volatile.Read(ref level);
                }
            }
            void Measure(long power)
            {
                // Map -60..0 dBFS to 0..100. Retain no samples or history.
                double db=power==0 ? -60 : 10*Math.Log10(power/1073741824.0);
                Volatile.Write(ref level,(int)Math.Round(Math.Max(0,db+60)*100/60));
                Volatile.Write(ref levelAt,Stopwatch.GetTimestamp());
            }
            internal int LatestPhrase;
            internal volatile int RetiredThrough;
            internal bool Retired(int phrase) { return phrase>0 && phrase<=RetiredThrough; }
            internal readonly int DictationLimit;
            internal volatile int FinalPhrase;
            internal bool Halted;
            internal volatile int ClosedSegments;
            internal bool Paired { get { return DictationLimit==2; } }
            bool OnePhrase { get { return DictationLimit==1; } }
            internal readonly Action<int> Freeze;
            internal readonly Action<int,string,bool,int> ToggleEvidence;
            readonly Action toggleClosed;
            internal volatile bool HintsClosed;
            readonly string file, language, endpoint, key, model, hintEndpoint;
            readonly Func<byte[],string,CancellationToken,string> portable;
            readonly CancellationTokenSource cancel;
            readonly CancellationToken lifetime;
            public volatile bool Finishing;
            internal bool Canceled { get { return cancel.IsCancellationRequested || (Paired && lifetime.IsCancellationRequested); } }
            bool chinese { get { return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase); } }
            string NoSpeech { get { return chinese ? "没有听清，请重试或键入指令" : "Speech unclear. Try again or type the request."; } }

            static bool LocalAudio(string address)
            {
                Uri uri;
                return Uri.TryCreate(address,UriKind.Absolute,out uri) && uri.Scheme==Uri.UriSchemeHttp &&
                    uri.Host=="127.0.0.1" && uri.UserInfo.Length==0 && uri.Query.Length==0 && uri.Fragment.Length==0;
            }

            public Session(VoiceInput host,bool continuous,string file,int dictationLimit,CancellationToken lifetime,
                Action<int> freeze,Action<int,string,bool,int> evidence,Action closed)
            {
                this.host = host;
                this.continuous = continuous;
                DictationLimit=dictationLimit;
                Freeze=freeze;
                ToggleEvidence=evidence;
                toggleClosed=closed;
                whisperPartials = continuous && host.WhisperPartials && (host.Partial != null || host.PhrasePartial != null) &&
                    String.IsNullOrEmpty(host.Key);
                localDictationPreviews = dictationLimit>0 && whisperPartials && host.LocalDictationPreviews;
                this.file = file;
                language = host.Language ?? "";
                endpoint = (host.Endpoint ?? "").Trim();
                key = host.Key;
                model = host.Model;
                string hint=host.HintEndpoint;
                portable=host.PortableTranscribe;
                if(portable!=null && (!String.IsNullOrEmpty(host.Endpoint) || !String.IsNullOrEmpty(key) ||
                    !String.IsNullOrEmpty(hint) || model!="sensevoice" || (language!="zh-CN" && language!="en-US")))
                    throw new InvalidOperationException("Invalid offline speech configuration. · 本机语音配置不兼容。");
                bool separate=language=="en-US" && model=="whisper-1" &&
                    String.IsNullOrEmpty(key) && !String.IsNullOrWhiteSpace(hint) && hint!=endpoint;
                if(whisperPartials && separate)hintEndpoint=hint;
                bool granted=host.LocalDictationPreviews && file==null && String.IsNullOrEmpty(key);
                bool localSense=model=="sensevoice" && (portable!=null || LocalAudio(endpoint));
                bool localPair=separate && LocalAudio(endpoint) && LocalAudio(hint);
                bool builtIn=granted && (localSense || (localPair && new Uri(hint).Port!=new Uri(endpoint).Port));
                // Ordinary on-device commands may use the idle decoder in
                // digital silence. Dictation, motion and toggles never do.
                anticipateSilence=Commands && builtIn && (hintEndpoint!=null || (portable!=null && whisperPartials));
                prepareClient=portable==null && whisperPartials && builtIn;
                screenBackground=Commands && builtIn;
                if(Paired && !(granted && host.WhisperPartials && (localSense || localPair)))
                    throw new InvalidOperationException("Two phrases require the local speech launcher. · 请使用本机语音启动器听写两句。");
                this.lifetime=lifetime;
                cancel=lifetime.CanBeCanceled?CancellationTokenSource.CreateLinkedTokenSource(lifetime):
                    new CancellationTokenSource();
            }

            // End eligibility of queued partials before the decoder can see
            // a clipped suffix. The full audio can still supply a final.
            void CloseHints()
            {
                lock(host.gate) {
                    if(HintsClosed)return;
                    HintsClosed=true;
                    if(toggleClosed!=null)toggleClosed();
                }
            }

            internal void SealCapture()
            {
                if(ToggleEvidence!=null)CloseHints();
                Finishing=true;
            }

            public void Abort()
            {
                try { cancel.Cancel(); }
                catch (ObjectDisposedException) { }
            }

            public void Run()
            {
                try
                {
                    cancel.Token.ThrowIfCancellationRequested();
                    if (portable==null && endpoint.Length == 0) WindowsSpeech();
                    else Whisper();
                }
                catch (Exception ex)
                {
                    if (!cancel.IsCancellationRequested)
                    {
                        if(ToggleEvidence!=null)host.ToggleResult(this,1,"",true,0);
                        // Keep endpoint credentials and local paths out of error surfaces.
                        string reason = ex is VoiceProblem ? ex.Message :
                            (chinese ? "语音不可用，请检查所选语言、音频设备和文件格式"
                                     : "Speech unavailable. Check the language, audio device and file format.");
                        host.Notify(this, host.Error, reason);
                    }
                }
                finally
                {
                    host.Completed(this);
                    cancel.Dispose();
                }
            }

            string Normalize(string text)
            {
                string s = (text ?? "").Trim();
                if (!chinese) return s;
                s = Regex.Replace(s, @"(?<=[\u3400-\u9fff])\s+(?=[\u3400-\u9fff])", "");
                if (s == "下页") return "下一页";
                if (s == "上页") return "上一页";
                return s;
            }

            // Capture on a separate worker so SAPI startup and local HTTP inference
            // do not drop the beginning of the next phrase.
            internal bool QuickToggle { get { return ToggleEvidence!=null && localDictationPreviews && host.shortFrames!=null; } }
            // The native English recognizer can consume the same fine-grained
            // scroll prefixes as the separate English preview service. It still
            // has one decoder and must prioritize finals over pending hints.
            internal bool NativeScroll { get { return portable!=null && !chinese && Freeze!=null && ToggleEvidence==null &&
                whisperPartials && host.shortFrames!=null; } }
            bool ShortCapture { get { return QuickToggle || NativeScroll ||
                (Freeze!=null && hintEndpoint!=null && host.shortFrames!=null); } }
            Task Produce(Action<byte[]> send, Action end)
            {
                return Task.Factory.StartNew(() =>
                {
                    try
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        if (file != null) { send(SpeechAudio.ReadFile(file)); return; }
                        host.captureSlot.Wait(cancel.Token);
                        try {
                            lock(host.gate)
                                if(host.disposed || host.active!=this || Finishing || cancel.IsCancellationRequested)return;
                            Action<byte[]> deliver=send;
                            if(DictationLimit>0 || Freeze!=null)deliver=data=>{
                                if(!Finishing && !cancel.IsCancellationRequested)send(data);
                            };
                            var capture=ShortCapture?host.shortFrames:host.record;
                            capture(deliver,()=>Finishing || cancel.IsCancellationRequested,continuous);
                        } finally {
                            Volatile.Write(ref levelAt,0);
                            host.captureSlot.Release();
                        }
                        if(DictationLimit>0) {
                            var captured=host.DictationCaptured;
                            if(captured!=null && !cancel.IsCancellationRequested)
                                host.Notify(this,_=>captured(),"");
                        }
                    }
                    finally {
                        if(ToggleEvidence!=null)SealCapture();
                        end();
                    }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            void WindowsSpeech()
            {
                int sequence=0, speaking=0;
                var rec = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r =>
                    String.Equals(r.Culture.Name, language, StringComparison.OrdinalIgnoreCase));
                if (rec == null)
                {
                    string code = Regex.IsMatch(language, @"^[a-zA-Z]{2,3}(-[a-zA-Z]{2,4})?$") ? language + " · " : "";
                    throw new VoiceProblem(code + "未找到识别器，请安装对应的 Windows 语音包或配置本地 Whisper。" +
                        " No recognizer found. Install the Windows speech pack for this language or configure local Whisper.");
                }
                var result = new StringBuilder();
                bool uncertain = false;
                Exception failed = null;
                using (var pipe = new SpeechStream())
                using (var done = new ManualResetEvent(false))
                {
                    Action<byte[]> feed=pipe.Add;
                    if(Commands)feed=pcm=>{ Measure(SpeechAudio.MeanSquare(pcm));pipe.Add(pcm); };
                    Task input = Produce(feed, pipe.End);
                    try
                    {
                        using (var engine = new SpeechRecognitionEngine(rec))
                        {
                            if(OnePhrase)engine.LoadGrammar(new DictationGrammar());
                            else LoadGrammars(engine, chinese);
                            if(continuous)engine.SpeechDetected += delegate {
                                int id=++sequence;
                                Volatile.Write(ref speaking,id);
                                // SAPI reports a detection, not a timestamped PCM frame.
                                host.Onset(this,id,System.Diagnostics.Stopwatch.GetTimestamp());
                            };
                            engine.SpeechHypothesized += (sender, e) =>
                            {
                                string partial = Normalize(e.Result.Text);
                                if(continuous) {
                                    int id=Volatile.Read(ref speaking);
                                    host.CheckDictationHalt(this,id,partial,false);
                                    host.Preview(this,id,partial,()=>Volatile.Read(ref speaking)==id);
                                } else {
                                    if (result.Length > 0) partial = result + (chinese ? "" : " ") + partial;
                                    host.Notify(this, host.Partial, partial);
                                }
                            };
                            engine.SpeechRecognitionRejected += (sender, e) =>
                            {
                                if(OnePhrase)SealCapture();
                                Volatile.Write(ref speaking,0);
                                if (!continuous) uncertain = true;
                                else host.Unclear(this,sequence);
                            };
                            engine.SpeechRecognized += (sender, e) =>
                            {
                                if(OnePhrase)SealCapture();
                                Volatile.Write(ref speaking,0);
                                string phrase = Normalize(e.Result.Text);
                                if (phrase.Length == 0 || e.Result.Confidence < 0.4f)
                                {
                                    if (!continuous) uncertain = true;
                                    else host.Unclear(this,sequence);
                                    return;
                                }
                                if (continuous) host.Transcript(this,sequence,phrase);
                                else
                                {
                                    if (!chinese && result.Length > 0) result.Append(' ');
                                    result.Append(phrase);
                                    host.Notify(this, host.Partial, result.ToString());
                                }
                            };
                            engine.RecognizeCompleted += (sender, e) => { failed = e.Error; done.Set(); };
                            engine.SetInputToAudioStream(pipe, new SpeechAudioFormatInfo(
                                16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                            engine.RecognizeAsync(OnePhrase?RecognizeMode.Single:RecognizeMode.Multiple);
                            while (!done.WaitOne(75))
                            {
                                if (cancel.IsCancellationRequested)
                                {
                                    engine.RecognizeAsyncCancel();
                                    done.WaitOne(2000);
                                    return;
                                }
                            }
                        }
                    }
                    finally
                    {
                        SealCapture();
                        input.GetAwaiter().GetResult();
                    }
                }
                if (failed != null) throw failed;
                if (!continuous && !cancel.IsCancellationRequested)
                {
                    if (uncertain || result.Length == 0) throw new VoiceProblem(NoSpeech);
                    host.Transcript(this,0,result.ToString());
                }
            }

            static void LoadGrammars(SpeechRecognitionEngine engine, bool chinese)
            {
                string[] phrases = chinese ? new[] {
                    "高亮标题","点击保存","高亮备注","高亮保存","聚焦标题","聚焦备注",
                    "勾选置顶","取消勾选置顶","勾选自动换行","取消勾选自动换行",
                    "放弃当前任务","放弃这个任务","放弃这一步",
                    "停止","取消","停下","暂停","停止操作","别动","向下滚动","向上滚动","再来一次",
                    "撤销","重做","放大","缩小","刷新","切换窗口","切换应用","切回上一个窗口","切回上个窗口",
                    "上一个标签页","下一个标签页","全选","上一页","下一页","上页","下页","回到顶部","到底部"
                } : new[] {
                    "Highlight Title","Click Save","Highlight Notes","Highlight Save","Focus Title","Focus Notes",
                    "Check Pin","Uncheck Pin","Check Word Wrap","Uncheck Word Wrap",
                    "Drop the current task","Drop this task",
                    "Stop","Cancel","Scroll down","Scroll up","Again","Undo","Redo","Zoom in","Zoom out",
                    "Refresh","Previous tab","Next tab","Select all","Page up","Page down","Switch windows","Switch apps",
                    "Switch back to the previous window","Return to the previous window"
                };
                if (chinese || engine.RecognizerInfo.Culture.TwoLetterISOLanguageName == "en")
                {
                    var commands = new GrammarBuilder { Culture = engine.RecognizerInfo.Culture };
                    commands.Append(new Choices(phrases));
                    engine.LoadGrammar(new Grammar(commands) { Priority = 30 });
                    if (chinese) LoadChinesePatterns(engine);
                    else {
                        var fields=new[] { "Code","Title","Notes","Name","Description","Subject","Body","Status","Date","Time" };
                        var copy=new GrammarBuilder { Culture=engine.RecognizerInfo.Culture };
                        copy.Append("Copy");
                        copy.Append(new Choices(fields));
                        copy.Append("to");
                        copy.Append(new Choices(fields));
                        copy.Append("in another window");
                        engine.LoadGrammar(new Grammar(copy) { Priority=15 });
                    }
                }
                engine.LoadGrammar(new DictationGrammar { Weight = 0.20f });
            }

            static void LoadChinesePatterns(SpeechRecognitionEngine engine)
            {
                // Combine common words into commands. Free dictation remains available
                // for arbitrary field names, mixed-language text and other requests.
                Func<GrammarBuilder> phrase = () => new GrammarBuilder { Culture = engine.RecognizerInfo.Culture };
                var scroll = phrase();
                scroll.Append(new Choices("向上滚动", "向下滚动", "往上滚", "往下滚"));
                scroll.Append(new Choices("一","两","二","三","四","五"));
                scroll.Append(new Choices("格","次"));
                engine.LoadGrammar(new Grammar(scroll) { Priority = 20 });
                var watch=phrase();
                var labels=new[]{"标题","备注","代号","状态","名称","进度","数量","总计","日期","时间","描述","主题"};
                watch.Append(new Choices(labels.SelectMany(field=>new[]{
                    "等"+field+"变化后读出新"+field,"等"+field+"变化后读出新值","等"+field+"变化后告诉我新值"
                }).ToArray()));
                engine.LoadGrammar(new Grammar(watch){Priority=15});
                LoadChineseTransfers(engine,phrase,labels);
                var fill = phrase();
                fill.Append(new Choices("在","往","把"), 0, 1);
                fill.Append(new Choices("标题","备注","名称","内容","描述","主题"));
                fill.Append(new Choices("输入","写入","填入","填写","改成","改为","追加"));
                var date = new Choices("今天","明天","后天","周一","周二","周三","周四","周五","周六","周日",
                    "下周一","下周二","下周三","下周四","下周五","下周六","下周日");
                var time = phrase();
                time.Append(date, 0, 1);
                time.Append(new Choices("上午","下午","中午","晚上","早上"), 0, 1);
                time.Append(new Choices("一点","两点","三点","四点","五点","六点","七点","八点","九点","十点","十一点","十二点"));
                time.Append(new Choices("一刻","半","三刻"), 0, 1);
                time.Append(new Choices("开会","会议","例会","有会","出发","出差","培训"), 0, 1);
                var work = phrase();
                work.Append(date, 0, 1);
                work.Append(new Choices("项目","产品","研发","设计","测试","AI","销售","市场","客户","会议","培训","年度","月度"), 0, 1);
                work.Append(new Choices("例会","晨会","会议","培训","计划","总结","报告","纪要","笔记","记录","进度","回访","需求","评审"));
                fill.Append(new Choices(time, work));
                engine.LoadGrammar(new Grammar(fill) { Priority = 10 });
            }

            static void LoadChineseTransfers(SpeechRecognitionEngine engine, Func<GrammarBuilder> phrase, string[] labels)
            {
                // Mirror TransferRequest's Chinese word order. The recognizer
                // supplies text only. Window selection and approval stay local.
                var fields=labels.Concat(new[] { "正文","内容","编号","姓名","邮箱","电话号码","部门","金额" }).ToArray();
                var transfer=phrase();
                transfer.Append(new Choices("请","请帮我","帮我"),0,1);
                transfer.Append(new Choices("把","将","从"),0,1);
                transfer.Append(new Choices("另一个窗口","另一窗口","其他窗口","别的窗口","来源窗口",
                    "浏览器","Edge","纯文本文档","文本文档","记事本"));
                transfer.Append(new Choices("中","里","内"),0,1);
                transfer.Append("的");
                transfer.Append(new Choices(fields));

                var window=phrase();
                window.Append(new Choices("浏览器","Edge","当前窗口","这个窗口","文本文档","纯文本文档"));
                window.Append(new Choices("中","里"),0,1);
                window.Append("的");
                var destination=phrase();
                destination.Append(window,0,1);
                destination.Append(new Choices(fields.Concat(new[] { "文本文档","纯文本文档" }).ToArray()));

                var replace=phrase();
                replace.Append(new Choices("填入","写入","复制到"));
                replace.Append(destination);
                var line=new Choices("另起一行","换行");
                var append=phrase();
                append.Append("追加到");
                append.Append(destination);
                append.Append(line,0,1);
                var newLine=phrase();
                newLine.Append(line);
                newLine.Append("追加到");
                newLine.Append(destination);
                transfer.Append(new Choices(replace,append,newLine));
                engine.LoadGrammar(new Grammar(transfer) { Priority=15 });

                var outbound=phrase();
                outbound.Append(new Choices("请","请帮我","帮我"),0,1);
                outbound.Append(new Choices("把","将"),0,1);
                outbound.Append(new Choices("当前窗口的","这个窗口的"),0,1);
                outbound.Append(new Choices(fields));
                outbound.Append("复制到");
                outbound.Append(new Choices("另一个窗口的","另一窗口的","其他窗口的","别的窗口的"));
                outbound.Append(new Choices(fields));
                engine.LoadGrammar(new Grammar(outbound) { Priority=15 });
            }

            string Decode(LoopbackWhisper client,byte[] pcm,CancellationToken stop,bool preview=false)
            {
                if(portable==null)return client.Transcribe(pcm,stop,preview);
                stop.ThrowIfCancellationRequested();
                // Keep the existing per-request budgets. Even if a worker
                // finishes after cancellation, never publish its late result.
                using(var limit=CancellationTokenSource.CreateLinkedTokenSource(stop)) {
                    limit.CancelAfter(preview?PreviewTimeoutMs:45000);
                    try {
                        string text=portable(pcm,language,limit.Token);
                        limit.Token.ThrowIfCancellationRequested();
                        if(text!=null && text.Length<=4000)return text;
                    } catch(Exception) { stop.ThrowIfCancellationRequested(); }
                }
                throw new VoiceProblem(chinese?"本机语音识别失败，请重试。":"Offline speech recognition failed. Try again.");
            }

            // Exactly one worker consumes previews, shared or independent.
            int failedHintSegment = -1;
            bool Hint(WhisperQueue segments, LoopbackWhisper recognizer, byte[] chunk, int id,int voiced)
            {
                if (Finishing || HintsClosed) return true;
                if (id==failedHintSegment) {
                    host.OnHintSkipped(id+1);
                    return true;
                }
                if (!segments.Current(id)) return true;
                string hint;
                try {
                    host.OnToggleTransport(this,"begin",voiced,chunk.Length);
                    hint = Decode(recognizer,chunk,cancel.Token,true);
                    host.OnToggleTransport(this,"return",voiced,chunk.Length);
                    hint = Normalize(hint);
                }
                catch (VoiceProblem) {
                    host.OnToggleTransport(this,"error",voiced,chunk.Length);
                    // Skip the rest of this phrase, but keep the decoder
                    // available for the next command or approved phrase.
                    if(Paired || Commands) { failedHintSegment=id;return true; }
                    // This decoder will stop producing hints. Do not leave an
                    // unclaimed pair live while the final decoder is working.
                    if(Freeze!=null && segments.Current(id))host.Preview(this,id+1,"",()=>segments.Current(id),voiced);
                    return false;
                }
                // Queue IDs count closed segments. PhraseStarted and
                // PhraseReady number utterances from one, even after a miss.
                host.CheckDictationHalt(this,id+1,hint,false);
                if (segments.Current(id)) host.Preview(this,id+1,hint,()=>segments.Current(id),voiced);
                return true;
            }

            ILocalSpeechTransport Transport(object recognizer)
            {
                return prepareClient ? recognizer as ILocalSpeechTransport : null;
            }

            void PreviewLoop(WhisperQueue segments)
            {
                // No saved settings, tokens or final callbacks reach this client.
                var preview = new LoopbackWhisper(hintEndpoint, "", "sensevoice", language);
                using(var transport=Transport(preview)) {
                    if(transport!=null && !Finishing && !Canceled)transport.Prepare();
                    int id,voiced;
                    byte[] chunk;
                    while ((chunk = segments.TakePreview(cancel.Token, out id,out voiced)) != null)
                        if (!Hint(segments,preview,chunk,id,voiced)) return;
                }
            }

            // A short quiet tail is only a prediction. At the normal preview
            // deadline the real boundary may already have queued exactly the
            // same WAV. In that case the existing request is the final decode
            // and keeps its original full timeout. No request or cancellation
            // callback runs under the capture queue lock.
            string Predecode(WhisperQueue segments,LoopbackWhisper stt,byte[] chunk,int number)
            {
                using(var work=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token))
                using(var budget=new CancellationTokenSource())
                {
                    int confirmed=0;
                    try {
                        using(budget.Token.Register(()=>{
                            if(segments.HasMatchingFinal(chunk)) {
                                Interlocked.Exchange(ref confirmed,1);
                                host.OnCommandDecode(number,"extended");
                            } else work.Cancel();
                        })) {
                            host.OnCommandDecode(number,"early_begin");
                            budget.CancelAfter(PreviewTimeoutMs);
                            string text=Decode(stt,chunk,work.Token);
                            work.Token.ThrowIfCancellationRequested();
                            host.OnCommandDecode(number,"early_ok");
                            return text;
                        }
                    } catch(OperationCanceledException) {
                        cancel.Token.ThrowIfCancellationRequested();
                        host.OnCommandDecode(number,"expired");
                    } catch(VoiceProblem) {
                        cancel.Token.ThrowIfCancellationRequested();
                        host.OnCommandDecode(number,"early_error");
                        // Dispose joins a concurrent deadline callback before
                        // we decide whether a failed request can be retried.
                        if(Volatile.Read(ref confirmed)!=0)throw;
                    }
                    return null;
                }
            }

            // Only after a real boundary, on the same serial local worker.
            // Avoid retaining audio on the UI thread or extending the budget
            // of the first recognition. Failure leaves that final untouched.
            string RehearDraft(int number,string text,byte[] pcm)
            {
                if(portable==null || !screenBackground || !whisperPartials || language!="en-US" ||
                    host.LocalPause==null || host.CheckPause!=host.LocalPause ||
                    Finishing || Canceled || !host.CommandSession(number))return null;
                string other=null;
                try {
                    host.ReadAlternative(text,pcm,clip=>{
                        if(Finishing || Canceled || !host.CommandSession(number))return "";
                        using(var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token)) {
                            limit.CancelAfter(450);
                            string value=Normalize(Decode(null,clip,limit.Token));
                            limit.Token.ThrowIfCancellationRequested();
                            return value;
                        }
                    },ref other);
                } catch(OperationCanceledException) { cancel.Token.ThrowIfCancellationRequested();return null; }
                catch(VoiceProblem) { return null; }
                return other!=null && !Finishing && !Canceled && host.CommandSession(number)?other:null;
            }

            Parts RecheckPause(LoopbackWhisper stt,int number,string text,byte[] audio,bool early=false,
                Action checking=null)
            {
                var check=host.CheckPause;
                // Only the built-in pure parser may see a tentative result.
                // No application callback or external service is invoked.
                if(early && (portable==null || check!=host.LocalPause))return null;
                if(!screenBackground || !chinese || model!="sensevoice" || check==null ||
                    !host.CommandSession(number) || Finishing || Canceled)return null;
                using(var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel.Token)) {
                    limit.CancelAfter(800);
                    try {
                        var parts=check(text,audio,clip=>{
                            if(checking!=null)checking();
                            if(!host.CommandSession(number))return "";
                            limit.Token.ThrowIfCancellationRequested();
                            return Normalize(Decode(stt,clip,limit.Token));
                        });
                        return !limit.IsCancellationRequested && host.CommandSession(number)?parts:null;
                    } catch(OperationCanceledException) { cancel.Token.ThrowIfCancellationRequested(); }
                    catch(VoiceProblem) { }
                    return null;
                }
            }

            void Whisper()
            {
                var stt = portable==null?new LoopbackWhisper(endpoint,key,model,language):null;
                var segments = new WhisperQueue(hintEndpoint!=null,predictOnShared:anticipateSilence && portable!=null);
                int started=0,completed=0;
                SpeechSegments detector=null;
                Action<byte[]> preview = whisperPartials ? (Action<byte[]>)segments.Preview : null;
                if(whisperPartials && Freeze!=null)
                    preview=data=>{
                        host.OnToggleTransport(this,"queue",detector.LastVoiced,data.Length);
                        segments.Preview(data,detector.LastVoiced);
                    };
                // Retire drafts on the capture thread. Post the acoustic
                // boundary before the corresponding final can leave the queue.
                Action<byte[]> closed=data=>{
                    host.OnCommandDecode(started,"closed");
                    if(DictationLimit>0 && started>=DictationLimit)SealCapture();
                    if(Paired) {
                        int number=ClosedSegments=started;
                        var ended=host.DictationSegmentClosed;
                        if(ended!=null)host.Notify(this,_=>ended(number),"");
                    } else if(Commands) {
                        int number=started;
                        var ended=host.CommandSegmentClosed;
                        if(ended!=null)host.Notify(this,_=>{
                            lock(host.gate)if(host.active!=this || !host.CommandCurrent(number))return;
                            ended(number);
                        },"");
                    }
                    segments.Final(data);
                };
                using (var transport=Transport(stt))
                using (detector = new SpeechSegments(continuous, closed, preview, null,
                    whisperPartials && (hintEndpoint!=null || string.Equals(model,"sensevoice",StringComparison.OrdinalIgnoreCase)),
                    scrollControl:Freeze!=null,independentDictation:DictationLimit>0 && hintEndpoint!=null,
                    shareDecoder:hintEndpoint==null,fullDictation:localDictationPreviews,shortFrames:ShortCapture,
                    toggleControl:QuickToggle,screenBackground:screenBackground,
                    padCommandLead:portable!=null && language=="en-US",nativeScroll:NativeScroll,
                    nativeEnglishDictation:portable!=null && language=="en-US" && DictationLimit>0))
                {
                    detector.Started+=at=>host.Onset(this,++started,at);
                    if(Commands)detector.FramePower+=Measure;
                    if(anticipateSilence) {
                        host.TraceQuietTail(detector,()=>started);
                        detector.QuietTail+=segments.Anticipate;
                    }
                    if(ToggleEvidence!=null)detector.PrefixLimitReached+=CloseHints;
                    Task input = Produce(detector.Add, segments.End);
                    Task hints = hintEndpoint==null ? null : Task.Run(()=>PreviewLoop(segments));
                    try
                    {
                        // Capture is already running. Prepare on this decoder
                        // worker while the first speech frames accumulate.
                        if(transport!=null && !Finishing && !Canceled)transport.Prepare();
                        bool previewFailed = false;
                        int? previewId;
                        int voiced;
                        byte[] chunk,predicted=null;
                        string prepared=null;
                        Parts preparedParts=null;
                        bool speculative;
                        while ((chunk = segments.Take(cancel.Token,out previewId,out voiced,out speculative)) != null)
                        {
                            if(speculative) {
                                // Same serial final worker. Never publish or
                                // count a guess, even when it finishes early.
                                prepared=Predecode(segments,stt,chunk,completed+1);
                                predicted=prepared==null?null:chunk;
                                preparedParts=null;
                                if(predicted!=null) {
                                    // Use the remaining silence for the same two
                                    // private reads a short correction would need.
                                    if(portable!=null && chinese && segments.Current(completed))
                                        preparedParts=RecheckPause(stt,completed+1,Normalize(prepared),chunk,true);
                                    if(preparedParts!=null)host.OnCommandDecode(completed+1,"parts_ready");
                                    host.OnPredecodeCompleted();
                                }
                                continue;
                            }
                            if (previewId.HasValue)
                            {
                                if (!previewFailed) previewFailed = !Hint(segments,stt,chunk,previewId.Value,voiced);
                                continue;
                            }
                            // The final recording notification must precede
                            // delivery of result 2, even with a fast recognizer.
                            host.OnCommandDecode(completed+1,"dequeued");
                            if(Paired && completed==1)input.GetAwaiter().GetResult();
                            // Compare the entire captured phrase, including
                            // every low-energy sample. Any difference, even a
                            // single byte, requires a new complete decode.
                            bool identical=WhisperQueue.SameAudio(predicted,chunk);
                            if(anticipateSilence)host.OnPredecodeCompared(completed+1,predicted!=null,identical);
                            host.OnCommandDecode(completed+1,identical?"reuse":"full_begin");
                            // Condition only a finished portable command. All
                            // early audio, comparisons and split checks use the
                            // capture, including its actual low-energy samples.
                            var inputPcm=chunk;
                            if(!identical && portable!=null && screenBackground && whisperPartials &&
                                !Finishing && !Canceled && host.CommandSession(completed+1))
                                inputPcm=CommandNoise.ForRecognition(chunk,cancel.Token);
                            string phrase=Normalize(identical?prepared:Decode(stt,inputPcm,cancel.Token));
                            host.OnCommandDecode(completed+1,"ready");
                            ++completed; // Empty responses also consume their onset.
                            // Even successful private reads are valid only for the
                            // same command, recording and still-active parser.
                            var parts=identical && preparedParts!=null && host.CheckPause==host.LocalPause &&
                                !Finishing && !Canceled && host.CommandSession(completed)?preparedParts:null;
                            if(parts!=null)host.OnCommandDecode(completed,"parts_reused");
                            predicted=null;
                            prepared=null;
                            preparedParts=null;
                            if(phrase.Length==0) { host.Unclear(this,completed);continue; }
                            // Punctuation introduced by filtering must not
                            // overrule a failed independent check of the audio.
                            bool checkedSplit=false;
                            if(parts==null)parts=RecheckPause(stt,completed,phrase,chunk,
                                checking:()=>checkedSplit=true);
                            string alternate=parts==null && !checkedSplit?RehearDraft(completed,phrase,inputPcm):null;
                            host.Transcript(this,completed,phrase,parts,
                                inputPcm!=chunk && checkedSplit && parts==null,alternate);
                        }
                        input.GetAwaiter().GetResult();
                        // A source failure or manual finish is not a second
                        // acoustic boundary. Never promote a partial tail.
                        if(Paired || ToggleEvidence!=null)return;
                        byte[] tail = detector.Remaining();
                        if (tail != null)
                        {
                            string phrase = Normalize(Decode(stt,tail,cancel.Token));
                            if (phrase.Length > 0) host.Transcript(this,continuous?++completed:0,phrase);
                            else if (!continuous) throw new VoiceProblem(NoSpeech);
                            else host.Unclear(this,++completed);
                        }
                        else if (!continuous) throw new VoiceProblem(NoSpeech);
                    }
                    finally {
                        SealCapture();
                        try { input.GetAwaiter().GetResult(); }
                        finally { if(hints!=null)hints.GetAwaiter().GetResult(); }
                    }
                }
            }
        }
    }

    internal sealed class VoiceProblem : Exception
    {
        internal VoiceProblem(string message) : base(message) { }
    }
}
