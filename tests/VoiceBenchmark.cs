// Fixed acoustic checks. Accuracy is measured per clip, before UI edits.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using AirPilot;

static class VoiceBenchmark
{
    static readonly string[] Zh = {
        "高亮标题", "在标题填入周五例会", "高亮备注", "点击保存", "聚焦备注",
        "向下滚动", "向上滚动一格", "再来一次", "撤销", "下一页",
        "下一个标签页", "放大", "缩小", "刷新", "停止",
        "在备注填入明天上午十点", "在标题填入项目计划", "在备注填入三点开会", "在标题填入AI会议", "向下滚动三格",
        "在备注填入会议纪要", "在备注填入会议记要", "在标题填入周五下午四点", "全选", "取消"
    };
    static readonly string[] En = {"Highlight Title", "Click Save", "Highlight Notes", "Scroll down", "Page up"};

    static int passed, total, errors;
    static string endpoint = "";
    static readonly List<string> results = new List<string>();
    static void Measure(string locale, string[] prompts, string folder)
    {
        using (var synth = new SpeechSynthesizer())
        {
            var voice = synth.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.Name == locale)
                .OrderBy(v => v.VoiceInfo.Name.Contains("Zira") ? 0 : 1).FirstOrDefault();
            if (voice == null || (endpoint.Length == 0 && !VoiceInput.Languages().Contains(locale)))
            {
                Console.WriteLine("SKIPPED " + locale + " · missing voice or recognizer");
                return;
            }
            Console.WriteLine("Synthesizer " + voice.VoiceInfo.Name + " · recognizer " + locale);
            synth.SelectVoice(voice.VoiceInfo.Name);
            foreach (string prompt in prompts)
            {
                string path = Path.Combine(folder, locale + "-" + (++total).ToString("00") + ".wav");
                synth.SetOutputToWaveFile(path, new SpeechAudioFormatInfo(16000, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                synth.Speak(prompt);
                synth.SetOutputToNull();
                using (var stopped = new ManualResetEvent(false))
                using (var input = new VoiceInput { Language = locale, Endpoint = endpoint })
                {
                    string error = "", transcript = "";
                    input.Final += text => transcript = text;
                    input.Error += err => error = err;
                    input.Stopped += () => stopped.Set();
                    input.LoadWave(path);
                    if (!stopped.WaitOne(endpoint.Length > 0 ? 50000 : 15000)) throw new TimeoutException(prompt);
                    if (error.Length > 0) errors++;
                    bool ok = error.Length == 0 && String.Equals(prompt, transcript, StringComparison.OrdinalIgnoreCase);
                    if (ok) passed++;
                    string line = String.Join("\t", total.ToString(), ok ? "PASS" : "MISS", locale, prompt, transcript,
                        error.Length == 0 ? "—" : error);
                    Console.WriteLine(line);
                    results.Add(line);
                    if (endpoint.Length > 0 && errors >= 3) return;
                }
            }
        }
    }
    static int Main(string[] args)
    {
        if (args.Length > 1) endpoint = args[1];
        Directory.CreateDirectory(args[0]);
        results.Add("index\tmatch\tlocale\tprompt\ttranscript\terror");
        try
        {
            Measure("zh-CN", Zh, args[0]);
            Measure("en-US", En, args[0]);
        }
        catch (Exception e) { Console.Error.WriteLine(e.Message); return 1; }
        File.WriteAllLines(Path.Combine(args[0], "voice-results.tsv"), results, new UTF8Encoding(true));
        Console.WriteLine("Synthetic WAV exact match {0}/{1} · {2} omitted", passed, total, Zh.Length + En.Length - total);
        if (endpoint.Length > 0) return errors != 0 || total != Zh.Length + En.Length ? 1 : 0;
        return total > 0 && passed == 0 ? 1 : 0;
    }
}
