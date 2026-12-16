// Windows speech tests. Only synthesised PCM is used. No microphone or playback.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AirPilot;

internal static class VoiceTests
{
    static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    static void Rejected(Action fn)
    {
        try { fn(); }
        catch (VoiceProblem) { return; }
        throw new Exception("Expected rejection");
    }

    static void SpeechCheck(string path, string language, string[] phrases)
    {
        if (!VoiceInput.Languages().Contains(language))
        {
            Console.WriteLine("SKIP " + language + " (no installed recognizer)");
            return;
        }
        using (var synth = new SpeechSynthesizer())
        using (var audio = new MemoryStream())
        {
            var voice = synth.GetInstalledVoices().Where(v => v.Enabled && v.VoiceInfo.Culture.Name == language)
                .OrderBy(v => v.VoiceInfo.Name.Contains("Zira") ? 0 : 1).FirstOrDefault();
            if (voice == null)
            {
                Console.WriteLine("SKIP " + language + " (no installed test voice)");
                return;
            }
            synth.SelectVoice(voice.VoiceInfo.Name);
            synth.SetOutputToAudioStream(audio, new SpeechAudioFormatInfo(16000,
                AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            foreach (string text in phrases)
            {
                synth.Speak(text);
                audio.Write(new byte[32000], 0, 32000);
            }
            synth.SetOutputToNull();
            File.WriteAllBytes(path, SpeechAudio.Wave(audio.ToArray()));
        }
        using (var stopped = new ManualResetEvent(false))
        using (var input = new VoiceInput { Language = language })
        {
            int partials = 0, finalCount = 0;
            string transcript = "", error = "";
            input.Stopped += () => stopped.Set();
            input.Error += e => error = e;
            input.Partial += s => partials++;
            input.Final += s => { transcript = s; finalCount++; };
            input.LoadWave(path);
            Check(stopped.WaitOne(15000), "Recognition timed out");
            Console.WriteLine(language + " · " + partials + " partials · " + transcript);
            Check(error.Length == 0, error);
            Check(partials > 0 && finalCount == 1, "Expected partial results and one final result");
            Check(String.Equals(transcript, String.Join(language == "zh-CN" ? "" : " ", phrases),
                StringComparison.OrdinalIgnoreCase), "Transcript mismatch");
            stopped.Reset();
            input.LoadWave(path);
            input.Cancel();
            Check(stopped.WaitOne(1000), "Missing cancellation callback");
            Thread.Sleep(250);
            Check(finalCount == 1, "Cancelled phrase leaked into final results");
        }
        SpeechStreamCheck(path, language, phrases, true);
        SpeechStreamCheck(path, language, phrases, false);
    }

    // Same block sequence as WinMM, including pauses while SAPI processes input.
    static void SpeechStreamCheck(string path, string language, string[] phrases, bool live)
    {
        var pcm = SpeechAudio.ReadFile(path);
        using (var sourceReady = new ManualResetEvent(false))
        using (var stopped = new ManualResetEvent(false))
        using (var heard = new ManualResetEvent(false))
        using (var input = new VoiceInput((send, stop, continuous) =>
        {
            Check(live == continuous, "Wrong capture mode");
            for (int offset = 0; offset < pcm.Length && !stop(); offset += 1600)
            {
                var block = new byte[Math.Min(1600, pcm.Length - offset)];
                Buffer.BlockCopy(pcm, offset, block, 0, block.Length);
                send(block);
                if (offset % 4800 == 0) Thread.Sleep(5);
            }
            sourceReady.Set();
            while (!stop()) Thread.Sleep(5);
        }) { Language = language })
        {
            var results = new List<string>();
            string error = "";
            input.Error += s => error = s;
            input.Final += s => { results.Add(s); if (results.Count == phrases.Length) heard.Set(); };
            input.Stopped += () => stopped.Set();
            input.Start(live);
            Check(sourceReady.WaitOne(10000), "PCM source timed out");
            if (live) Check(heard.WaitOne(5000), "Live mode did not stream each phrase");
            else Check(results.Count == 0, "Transcript committed before releasing the key");
            input.Finish();
            Check(stopped.WaitOne(5000), "Recognition did not end");
            Check(error.Length == 0, error);
            string separator = language == "zh-CN" ? "" : " ";
            Check(results.Count == (live ? phrases.Length : 1), "Wrong number of commits");
            Check(String.Equals(String.Join(separator, results), String.Join(separator, phrases),
                StringComparison.OrdinalIgnoreCase), "Streaming transcript mismatch");
            Console.WriteLine(language + (live ? " · continuous" : " · push-to-talk") + " · " + results.Count + " final event(s)");
        }
    }

    static TcpClient PendingRequest(TcpListener listener, bool inspect = false)
    {
        var pending = listener.AcceptTcpClientAsync();
        Check(pending.Wait(5000), "Missing transcription request");
        TcpClient client = pending.Result;
        var stream = client.GetStream();
        stream.ReadTimeout = 5000;
        using (var reader = new StreamReader(stream, Encoding.GetEncoding(28591), false, 1024, true))
        {
            string line;
            int length = 0;
            Check(reader.ReadLine() == "POST /v1/audio/transcriptions HTTP/1.1", "Wrong path");
            while (!String.IsNullOrEmpty(line = reader.ReadLine()))
            {
                if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    length = Int32.Parse(line.Split(':')[1]);
                if (line.StartsWith("Expect:", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] ack = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                    stream.Write(ack, 0, ack.Length);
                }
            }
            Check(length > 0 && length < 100000, "Unexpected request size");
            var body = new char[length];
            Check(reader.ReadBlock(body, 0, length) == length, "Incomplete request");
            if (inspect)
            {
                var payload = new string(body);
                Check(length > 32000 && payload.Contains("RIFF") && payload.Contains("voice.wav") &&
                    payload.Contains("whisper-1") && payload.Contains("\r\nzh\r\n"), "Multipart payload");
            }
        }
        return client;
    }

    static void Reply(TcpClient client, string label)
    {
        var body = "{\"text\":\"" + label + "\"}";
        var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Length: " +
            body.Length + "\r\n\r\n" + body);
        client.GetStream().Write(bytes, 0, bytes.Length);
    }

    static void RestartCheck()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var transcript = new List<string>();
            int stoppedCount = 0;
            using (var ready = new AutoResetEvent(false))
            using (var stopped = new AutoResetEvent(false))
            using (var input = new VoiceInput((send, stop, continuous) => {
                send(Enumerable.Repeat((byte)60, 6400).ToArray());
                ready.Set();
                while (!stop()) Thread.Sleep(1);
            }) { Language = "en-US", Endpoint = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port })
            {
                input.Final += s => { lock (transcript) transcript.Add(s); };
                input.Error += s => { lock (transcript) transcript.Add("ERROR: " + s); };
                input.Stopped += () => { Interlocked.Increment(ref stoppedCount); stopped.Set(); };
                Action utterance = () => {
                    input.Start(false);
                    Check(ready.WaitOne(5000), "Capture did not restart");
                    input.Finish();
                };
                for (int i = 0; i < 24; i++)
                {
                    utterance();
                    using (var old = PendingRequest(listener))
                    {
                        if (i % 2 == 0) {
                            input.Cancel();
                            Check(stopped.WaitOne(1000), "Cancellation missed");
                        }
                        utterance();
                        using (var current = PendingRequest(listener))
                        {
                            try { Reply(old, "stale"); }
                            catch (IOException) { } // Cancelled socket closed by the client.
                            Reply(current, "current-" + i);
                        }
                    }
                    Check(stopped.WaitOne(5000), "Restart did not complete");
                    lock (transcript)
                        Check(transcript.Count == i + 1 && transcript[i] == "current-" + i, "Stale transcript or error");
                }
                Check(stoppedCount == 36, "Stale completion after restart");
                Console.WriteLine("PASS 24 stop/restart cycles (12 cancellations, 12 supersessions, 24 delayed replies)");
            }
        }
        finally { listener.Stop(); }
    }

    static void EndpointCheck(bool redirect)
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = Task.Run(() =>
            {
                using (var client = PendingRequest(listener, true))
                using (var stream = client.GetStream())
                {
                    string response = "{\"text\":\"确认测试\"}";
                    string status = redirect ? "302 Found\r\nLocation: http://127.0.0.1:" + port + "/other" : "200 OK";
                    var reply = Encoding.UTF8.GetBytes("HTTP/1.1 " + status + "\r\nConnection: close\r\nContent-Length: " +
                        Encoding.UTF8.GetByteCount(response) + "\r\n\r\n" + response);
                    stream.Write(reply, 0, reply.Length);
                }
            });
            var endpoint = new LoopbackWhisper("http://127.0.0.1:" + port, "", "whisper-1", "zh-CN");
            Func<string> submit = () => endpoint.Transcribe(new byte[32000], CancellationToken.None);
            if (redirect) Rejected(() => submit());
            else Check(submit() == "确认测试", "Whisper-compatible response");
            Check(server.Wait(5000), "Loopback fixture timed out");
            Check(!listener.Pending(), "Redirect was followed");
        }
        finally { listener.Stop(); }
    }

    static int Main()
    {
        string path = Path.Combine(Path.GetTempPath(), "airpilot-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            foreach (var bad in new[]{ "https://example.org", "file:///C:/x", "http://localhost.example",
                "http://user@127.0.0.1", "http://127.0.0.1/api?secret", "http://127.0.0.1@remote.invalid/" })
                Rejected(() => new LoopbackWhisper(bad, "", "", "en-US"));
            EndpointCheck(false);
            EndpointCheck(true);
            RestartCheck();
            File.WriteAllText(path, "invalid");
            Rejected(() => SpeechAudio.ReadFile(path));
            var pcm = Enumerable.Repeat((byte)60, 1600).ToArray();
            var silence = new byte[1600];
            var segments = new List<byte[]>();
            using (var gate = new SpeechSegments(true, segments.Add))
            {
                for (int i = 0; i < 10; i++) gate.Add(silence);
                Check(segments.Count == 0 && gate.Remaining() == null, "Silence sent");
                for (int i = 0; i < 8; i++) gate.Add(pcm);
                for (int i = 0; i < 15; i++) gate.Add(silence);
                Check(segments.Count == 1 && gate.Remaining() == null, "Speech boundary");
                gate.Add(pcm); gate.Add(pcm);
                Check(gate.Remaining().Length > 0, "Lost final segment");
            }
            SpeechCheck(path, "zh-CN", new[] { "高亮标题", "点击保存", "高亮备注", "在标题填入周五例会", "向下滚动" });
            SpeechCheck(path, "en-US", new[] { "Highlight Title", "Click Save", "Highlight Notes", "Scroll down" });
            Console.WriteLine("PASS VoiceTests");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { File.Delete(path); }
    }
}
