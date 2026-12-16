using System;
using System.Collections.Concurrent;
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
    // The host owns keyboard gestures and renders the transcript. Events arrive on
    // worker threads. Each Start/LoadWave snapshots settings for the entire session.
    public sealed class VoiceInput : IDisposable
    {
        public string Language { get; set; }
        public string Endpoint { get; set; }
        public string Key { get; set; }
        public string Model { get; set; }
        public event Action<string> Partial, Final, Error;
        public event Action Stopped;

        readonly object gate = new object();
        readonly Action<Action<byte[]>, Func<bool>, bool> record;
        Session active;
        SpeechSynthesizer speaker;
        int playback;
        bool disposed;

        public VoiceInput() : this(Microphone.Read) { }
        internal VoiceInput(Action<Action<byte[]>, Func<bool>, bool> capture)
        {
            record = capture;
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
        public void LoadWave(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) throw new ArgumentException("Select a WAV file.");
            Begin(false, path);
        }

        void Begin(bool continuous, string file)
        {
            Silence();
            Session previous, next;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("VoiceInput");
                previous = active;
                active = next = new Session(this, continuous, file);
            }
            if (previous != null) previous.Abort();
            Task.Factory.StartNew(next.Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        public void Finish()
        {
            lock (gate) if (active != null) active.Finishing = true;
        }

        public void Cancel()
        {
            Session session;
            lock (gate) { session = active; active = null; }
            if (session == null) return;
            session.Abort();
            var handler = Stopped;
            if (handler != null) handler();
        }

        // Superseding a recording invalidates all late ASR and HTTP responses.
        void Notify(Session source, Action<string> handler, string value)
        {
            lock (gate) if (disposed || active != source) return;
            if (handler != null) handler(value);
        }

        void Completed(Session session)
        {
            lock (gate)
            {
                if (active != session || disposed) return;
                active = null;
            }
            var handler = Stopped;
            if (handler != null) handler();
        }

        // Local Windows speech synthesis. Don't play our answer back into the mic.
        public void Speak(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return;
            Silence();
            int id;
            string language = Language;
            lock (gate)
            {
                if (disposed || active != null) return;
                id = ++playback;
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
                    lock (gate) if (id != playback || disposed) return;
                    var error = Error;
                    if (error != null) error("Windows speech playback unavailable · 无法播放，请检查系统语音和输出设备");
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
            readonly bool continuous;
            readonly string file, language, endpoint, key, model;
            readonly CancellationTokenSource cancel = new CancellationTokenSource();
            public volatile bool Finishing;
            bool chinese { get { return language.StartsWith("zh", StringComparison.OrdinalIgnoreCase); } }
            string NoSpeech { get { return chinese ? "没有听清，请重试或键入指令" : "Speech unclear. Try again or type the request."; } }

            public Session(VoiceInput host, bool continuous, string file)
            {
                this.host = host;
                this.continuous = continuous;
                this.file = file;
                language = host.Language ?? "";
                endpoint = (host.Endpoint ?? "").Trim();
                key = host.Key;
                model = host.Model;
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
                    if (endpoint.Length == 0) WindowsSpeech();
                    else Whisper();
                }
                catch (Exception ex)
                {
                    if (!cancel.IsCancellationRequested)
                    {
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
            Task Produce(Action<byte[]> send, Action end)
            {
                return Task.Factory.StartNew(() =>
                {
                    try
                    {
                        cancel.Token.ThrowIfCancellationRequested();
                        if (file != null) send(SpeechAudio.ReadFile(file));
                        else host.record(send, () => Finishing || cancel.IsCancellationRequested, continuous);
                    }
                    finally { end(); }
                }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }

            void WindowsSpeech()
            {
                var rec = SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault(r =>
                    String.Equals(r.Culture.Name, language, StringComparison.OrdinalIgnoreCase));
                if (rec == null)
                    throw new VoiceProblem(chinese ? "没有可用的中文语音识别包，请安装 Windows 语音包或使用本地 Whisper"
                        : "Install the selected Windows speech language or use local Whisper.");
                var result = new StringBuilder();
                bool uncertain = false;
                Exception failed = null;
                using (var pipe = new SpeechStream())
                using (var done = new ManualResetEvent(false))
                {
                    Task input = Produce(pipe.Add, pipe.End);
                    try
                    {
                        using (var engine = new SpeechRecognitionEngine(rec))
                        {
                            LoadGrammars(engine, chinese);
                            engine.SpeechHypothesized += (sender, e) =>
                            {
                                string partial = Normalize(e.Result.Text);
                                if (!continuous && result.Length > 0) partial = result + (chinese ? "" : " ") + partial;
                                host.Notify(this, host.Partial, partial);
                            };
                            engine.SpeechRecognitionRejected += (sender, e) =>
                            {
                                if (!continuous) uncertain = true;
                            };
                            engine.SpeechRecognized += (sender, e) =>
                            {
                                string phrase = Normalize(e.Result.Text);
                                if (phrase.Length == 0 || e.Result.Confidence < 0.4f)
                                {
                                    if (!continuous) uncertain = true;
                                    return;
                                }
                                if (continuous) host.Notify(this, host.Final, phrase);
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
                            engine.RecognizeAsync(RecognizeMode.Multiple);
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
                        Finishing = true;
                        input.GetAwaiter().GetResult();
                    }
                }
                if (failed != null) throw failed;
                if (!continuous && !cancel.IsCancellationRequested)
                {
                    if (uncertain || result.Length == 0) throw new VoiceProblem(NoSpeech);
                    host.Notify(this, host.Final, result.ToString());
                }
            }

            static void LoadGrammars(SpeechRecognitionEngine engine, bool chinese)
            {
                string[] phrases = chinese ? new[] {
                    "高亮标题","点击保存","高亮备注","高亮保存","聚焦标题","聚焦备注",
                    "停止","取消","停下","暂停","停止操作","别动","向下滚动","向上滚动","再来一次",
                    "撤销","重做","放大","缩小","刷新",
                    "上一个标签页","下一个标签页","全选","上一页","下一页","上页","下页","回到顶部","到底部"
                } : new[] {
                    "Highlight Title","Click Save","Highlight Notes","Highlight Save","Focus Title","Focus Notes",
                    "Stop","Cancel","Scroll down","Scroll up","Again","Undo","Redo","Zoom in","Zoom out",
                    "Refresh","Previous tab","Next tab","Select all","Page up","Page down"
                };
                if (chinese || engine.RecognizerInfo.Culture.TwoLetterISOLanguageName == "en")
                {
                    var commands = new GrammarBuilder { Culture = engine.RecognizerInfo.Culture };
                    commands.Append(new Choices(phrases));
                    engine.LoadGrammar(new Grammar(commands) { Priority = 30 });
                    if (chinese) LoadChinesePatterns(engine);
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

            void Whisper()
            {
                var stt = new LoopbackWhisper(endpoint, key, model, language);
                using (var segments = new BlockingCollection<byte[]>(3))
                using (var detector = new SpeechSegments(continuous, data =>
                {
                    if (!segments.TryAdd(data))
                        throw new VoiceProblem("Whisper cannot keep up · 请缩短指令或使用更快的本地模型");
                }))
                {
                    Task input = Produce(detector.Add, segments.CompleteAdding);
                    try
                    {
                        foreach (var chunk in segments.GetConsumingEnumerable(cancel.Token))
                        {
                            string phrase = Normalize(stt.Transcribe(chunk, cancel.Token));
                            if (phrase.Length > 0) host.Notify(this, host.Final, phrase);
                        }
                        input.GetAwaiter().GetResult();
                        byte[] tail = detector.Remaining();
                        if (tail != null)
                        {
                            string phrase = Normalize(stt.Transcribe(tail, cancel.Token));
                            if (phrase.Length > 0) host.Notify(this, host.Final, phrase);
                            else if (!continuous) throw new VoiceProblem(NoSpeech);
                        }
                        else if (!continuous) throw new VoiceProblem(NoSpeech);
                    }
                    finally { Finishing = true; input.GetAwaiter().GetResult(); }
                }
            }
        }
    }

    internal sealed class VoiceProblem : Exception
    {
        internal VoiceProblem(string message) : base(message) { }
    }
}
