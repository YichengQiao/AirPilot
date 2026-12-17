// Synthetic PCM only. Parse against a fake practice note, never dispatch input.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;
using AirPilot;

internal static class LocalSpeech
{
    static readonly string[] Chinese = {
        "高亮标题", "在标题填入周五例会", "高亮备注", "点击保存", "聚焦备注",
        "向下滚动", "向上滚动一格", "再来一次", "撤销", "下一页",
        "下一个标签页", "放大", "取消", "刷新", "停止",
        "在备注填入明天上午十点", "在标题填入项目计划", "在备注填入三点开会", "改成周一早会", "向下滚动三格"
    };
    static readonly string[] English = {
        "Highlight Title", "Fill Title with Friday meeting", "Highlight Notes", "Click Save", "Focus Notes",
        "Scroll down", "Scroll up 1 step", "Again", "Undo", "Page down",
        "Next tab", "Zoom in", "Cancel", "Refresh", "Stop",
        "Fill Notes with tomorrow at ten in the morning", "Fill Title with Project plan",
        "Fill Notes with meeting at three", "Change to Monday morning meeting", "Scroll down 3 steps"
    };

    internal static string[] Prompts(bool zh)
    {
        return (string[])(zh ? Chinese : English).Clone();
    }

    static Step Parse(Shot shot, string text, Step previous)
    {
        return Local.StopWord(text) ? new Step { Op = "stop" } : Local.Parse(shot, text, previous);
    }

    static string Compare(Shot shot, string command, string transcript)
    {
        // Repetition and correction each get their own successful prior action.
        var title = shot.Nodes[0];
        var previous = command == "再来一次" || command == "Again"
            ? new Step { Op = "scroll", Amount = -1, Surface = shot.Surface }
            : new Step { Op = "set", Id = title.Id, Text = title.Value, Why = title.Name,
                         Surface = shot.Surface, RuntimeKey = title.RuntimeKey };
        var expected = Parse(shot, command, previous);
        if (expected == null) throw new InvalidOperationException("Invalid reference command: " + command);
        var actual = Parse(shot, transcript, previous);
        if (actual == null) return "REFUSE";
        if (actual.Op != expected.Op || actual.Id != expected.Id || actual.Amount != expected.Amount)
            return "WRONG_ACTION";
        if (actual.Text != expected.Text) return actual.Op == "set" ? "WRONG_VALUE" : "WRONG_ACTION";
        return "PASS";
    }

    static string Recognize(byte[] pcm, string endpoint, string locale)
    {
        using (var stopped = new ManualResetEvent(false))
        using (var input = new VoiceInput((send, stop, live) => send(pcm))
            { Language = locale, Endpoint = endpoint })
        {
            string result = "", error = "";
            input.Final += text => result = text;
            input.Error += text => error = text;
            input.Stopped += () => stopped.Set();
            input.Start(false);
            if (!stopped.WaitOne(50000)) throw new TimeoutException("Local transcription timed out.");
            if (error.Length > 0) throw new InvalidOperationException(error);
            return result;
        }
    }

    static int Main(string[] args)
    {
        bool benchmark = args.Contains("--benchmark");
        var locales=args.Contains("--english-only") ? new[]{"en-US"} :
            args.Contains("--zh-only") ? new[]{"zh-CN"} : new[]{"zh-CN","en-US"};
        int tested = 0, misses = 0;
        try
        {
            Console.WriteLine("Synthetic speech only. No microphone or desktop actions.");
            using (var synth = new SpeechSynthesizer())
            foreach (var locale in locales)
            {
                var voice = synth.GetInstalledVoices().FirstOrDefault(v => v.Enabled && v.VoiceInfo.Culture.Name == locale);
                if (voice == null) { Console.WriteLine("SKIP {0} · no Windows synthesis voice", locale); continue; }
                synth.SelectVoice(voice.VoiceInfo.Name);
                bool zh = locale == "zh-CN";
                var shot = new Shot { Surface = "practice" };
                shot.Nodes.Add(new Node { Name = zh ? "标题" : "Title", Id = 1, Enabled = true, Role = "Edit",
                    Editable = true, RuntimeKey = "title", Value = zh ? "周五例会" : "Friday meeting" });
                shot.Nodes.Add(new Node { Name = zh ? "备注" : "Notes", Id = 2, Enabled = true, Role = "Edit", Editable = true });
                shot.Nodes.Add(new Node { Name = zh ? "保存" : "Save", Id = 3, Enabled = true, Role = "Button" });
                var commands = benchmark ? (zh ? Chinese : English) :
                    (zh ? new[] { "点击保存", "向下滚动三格", "停止" } : new[] { "Click Save", "Scroll down", "Stop" });
                int transcribed = 0, parsed = 0, refused = 0, wrongValue = 0;
                var times = new List<long>();
                Console.WriteLine("{0} · {1}", locale, voice.VoiceInfo.Name);
                foreach (var command in commands)
                using (var audio = new MemoryStream())
                {
                    synth.SetOutputToAudioStream(audio, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                    synth.Speak(command);
                    synth.SetOutputToNull();
                    audio.Write(new byte[16000], 0, 16000);
                    var timer = Stopwatch.StartNew();
                    var transcript = Recognize(audio.ToArray(), args[0], locale);
                    timer.Stop();
                    times.Add(timer.ElapsedMilliseconds);
                    // Ignore case and sentence terminators for transcription scoring only.
                    bool match = String.Equals(command, transcript.TrimEnd('。','！','!','.'), StringComparison.OrdinalIgnoreCase);
                    if (match) transcribed++;
                    string verdict = Compare(shot, command, transcript);
                    if (verdict == "PASS") parsed++;
                    if (verdict == "REFUSE") refused++;
                    if (verdict == "WRONG_VALUE") wrongValue++;
                    Console.WriteLine("{0} · {1} · {2} → {3} · {4} ms", match ? "MATCH" : "MISS", verdict, command, transcript, timer.ElapsedMilliseconds);
                }
                int count = times.Count;
                times.Sort();
                tested += count;
                misses += count - parsed;
                Console.WriteLine("{0} · transcript {1}/{2} · plan {3}/{2} · refused {4} · wrong value {5} · wrong action {6}",
                    locale, transcribed, count, parsed, refused, wrongValue, count - parsed - refused - wrongValue);
                Console.WriteLine("P50 {0} ms · P95 {1} ms", times[(count - 1) / 2], times[(int)Math.Ceiling(count * 0.95) - 1]);
            }
            Console.WriteLine("Command matches {0}/{1} · skipped {2}", tested - misses, tested, (benchmark ? 20 : 3)*locales.Length - tested);
            return tested > 0 && (benchmark || misses == 0) ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
