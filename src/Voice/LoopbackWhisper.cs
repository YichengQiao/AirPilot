using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace AirPilot
{
    internal sealed partial class LoopbackWhisper : ILocalSpeechTransport
    {
        readonly Uri endpoint;
        readonly string token, model, language;
        readonly bool simplified;
        const int MaxResponse = 64 * 1024;

        internal LoopbackWhisper(string url, string key, string modelName, string locale)
        {
            Uri parsed;
            if (!Uri.TryCreate(url, UriKind.Absolute, out parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps) ||
                (parsed.Host != "127.0.0.1" && parsed.Host != "[::1]" && parsed.Host != "localhost") ||
                parsed.UserInfo.Length > 0 || parsed.Query.Length > 0 || parsed.Fragment.Length > 0)
                throw new VoiceProblem("Whisper · 仅允许本机地址 / Only loopback URLs are allowed.");
            var builder = new UriBuilder(parsed);
            if (parsed.Host == "localhost") builder.Host = "127.0.0.1";
            string path = parsed.AbsolutePath.TrimEnd('/');
            if (path.Length == 0 || path == "/v1") builder.Path = "/v1/audio/transcriptions";
            endpoint = builder.Uri;
            token = (key ?? "").Trim();
            model = String.IsNullOrWhiteSpace(modelName) ? "whisper-1" : modelName.Trim();
            language = (locale ?? "").Split('-')[0].ToLowerInvariant();
            simplified = String.Equals(locale, "zh-CN", StringComparison.OrdinalIgnoreCase);
        }

        // One owner per decoder, with immutable timeouts. Neither client
        // is ever shared across endpoints, credentials or recording sessions.
        HttpClient quick, full;

        HttpClient Client(bool preview)
        {
            var http = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false, UseProxy = false, UseCookies = false, UseDefaultCredentials = false
            });
            try
            {
                http.Timeout = TimeSpan.FromMilliseconds(preview ? VoiceInput.PreviewTimeoutMs : 45000);
                http.MaxResponseContentBufferSize = MaxResponse;
                if (token.Length > 0)
                    http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
                return http;
            }
            catch { http.Dispose(); throw; }
        }

        void Fill(MultipartFormDataContent data, byte[] pcm)
        {
            var audio = new ByteArrayContent(SpeechAudio.Wave(pcm));
            audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            data.Add(audio, "file", "voice.wav");
            data.Add(new StringContent(model), "model");
            data.Add(new StringContent("json"), "response_format");
            if (language.Length == 2) data.Add(new StringContent(language), "language");
            // "zh" alone may produce traditional characters that do not match
            // the simplified command vocabulary. Avoid rewriting dictated text.
            if (simplified) data.Add(new StringContent("以下是简体中文的语音转写。"), "prompt");
        }

        static string Parse(string body)
        {
            var json = new JavaScriptSerializer { RecursionLimit = 8, MaxJsonLength = MaxResponse };
            var obj = json.DeserializeObject(body) as Dictionary<string, object>;
            object value;
            if (obj == null || !obj.TryGetValue("text", out value) || !(value is string) ||
                ((string)value).Length > 4000)
                throw new VoiceProblem("Whisper · Invalid transcript / 转写响应无效");
            return (string)value;
        }

        public void Prepare()
        {
            if (quick != null || token.Length != 0 || endpoint.Scheme != Uri.UriSchemeHttp ||
                endpoint.Host != "127.0.0.1") return;
            try
            {
                quick = Client(true);
                full = Client(false);
                // Initialize the Framework HTTP stack, form encoder and JSON
                // parser locally. No socket, request or microphone data.
                System.Net.ServicePointManager.FindServicePoint(endpoint, null);
                using (var data = new MultipartFormDataContent())
                {
                    Fill(data, new byte[2]);
                    data.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                }
                Parse("{\"text\":\"\"}");
            }
            catch (Exception) { Dispose(); } // Fall back to the per-request path.
        }

        public void Dispose()
        {
            if (quick != null) quick.Dispose();
            if (full != null) full.Dispose();
            quick = full = null;
        }

        internal string Transcribe(byte[] pcm, CancellationToken stop, bool preview = false)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                var shared = preview ? quick : full;
                using (var temporary = shared == null ? Client(preview) : null)
                using (var data = new MultipartFormDataContent())
                {
                    Fill(data, pcm);
                    using (var response = (shared ?? temporary).PostAsync(endpoint, data, stop).GetAwaiter().GetResult())
                    {
                        stop.ThrowIfCancellationRequested();
                        if (!response.IsSuccessStatusCode)
                            throw new VoiceProblem("Whisper HTTP " + (int)response.StatusCode + " · 请检查本机语音服务");
                        var raw = response.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
                        return Parse(Encoding.UTF8.GetString(raw));
                    }
                }
            }
            catch (VoiceProblem) { throw; }
            catch (Exception)
            {
                stop.ThrowIfCancellationRequested();
                throw new VoiceProblem("Whisper unavailable · 请检查本机语音服务和转写地址");
            }
        }
    }
}
