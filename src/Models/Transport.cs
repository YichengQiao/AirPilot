using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dict = System.Collections.Generic.Dictionary<string, object>;

namespace AirPilot
{
    public static partial class Planner
    {
        // Configure each request's headers independently. A redirect may never forward a
        // screenshot, credential or task to another origin, including a local redirect.
        static readonly HttpClient Http = new HttpClient(new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false, UseProxy = false
        }) { Timeout = Timeout.InfiniteTimeSpan };

        internal static HttpRequestMessage MakeRequest(ModelConfig c, Uri uri, string body)
        {
            var msg = new HttpRequestMessage(HttpMethod.Post, uri);
            msg.Content = new StringContent(body, Encoding.UTF8, "application/json");
            msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            msg.Headers.ExpectContinue = false;
            if (c.Provider == "anthropic")
            {
                msg.Headers.Add("anthropic-version", "2023-06-01");
                msg.Headers.Add("x-api-key", c.Key);
            }
            else if (c.Provider == "gemini")
                msg.Headers.Add("x-goog-api-key", c.Key);
            else if (!String.IsNullOrEmpty(c.Key))
                msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Key);
            return msg;
        }

        static Failure StatusError(int status)
        {
            string detail = status >= 300 && status <= 399 ? "Redirect refused. Use the final API base URL." :
                status == 401 || status == 403 ? "Check the key and model access." :
                status == 404 ? "Check the endpoint path and model ID." :
                status == 429 ? "Rate or quota limit. Try again later." :
                status == 413 ? "Image or context too large. Try a smaller window." :
                status >= 500 ? "Provider unavailable. Try again later." :
                "Check model ID, image support and API settings.";
            return new Failure("HTTP " + status + " · " + detail);
        }

        static async Task<string> SendAsync(ModelConfig c, Uri uri, string body,
                                            Action<string> progress, CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                try
                {
                    if (progress != null) progress("Connecting · " + uri.Host);
                    using (var req = MakeRequest(c, uri, body))
                    using (var res = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead,
                                                          deadline.Token).ConfigureAwait(false))
                    {
                        if (!res.IsSuccessStatusCode) throw StatusError((int)res.StatusCode);
                        if (res.Content == null || res.Content.Headers.ContentLength > ResponseLimit)
                            throw new Failure("Invalid model response size.");
                        // .NET Framework does not always abort a pending ReadAsync on token
                        // cancellation after the HTTP headers have arrived.
                        using (deadline.Token.Register(res.Dispose))
                        using (var stream = await res.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        {
                            var parser = new ModelStream(c.Provider, progress);
                            return await parser.ReadAsync(stream, deadline.Token).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception ex)
                {
                    token.ThrowIfCancellationRequested();
                    if (deadline.IsCancellationRequested)
                        throw new Failure("Model timed out after 90 seconds.");
                    if (ex is Failure) throw;
                    // Never propagate endpoint response bodies, URLs or network exceptions.
                    throw new Failure("模型服务无响应。请启动服务，核对地址和端口后重试。 No model response. Start the server and check its URL and port.");
                }
            }
        }

        const int ResponseLimit = 2 * 1024 * 1024;
        internal sealed class ModelStream
        {
            readonly string provider;
            readonly Action<string> progress;
            readonly StringBuilder text = new StringBuilder();
            readonly StringBuilder pending = new StringBuilder();
            readonly StringBuilder line = new StringBuilder();
            readonly UTF8Encoding utf8 = new UTF8Encoding(false, true);
            bool plain, done, notified, detected, sawCr;

            public ModelStream(string name, Action<string> onProgress)
            {
                provider = name;
                progress = onProgress;
            }

            public async Task<string> ReadAsync(Stream stream, CancellationToken token)
            {
                var bytes = new byte[4096];
                var chars = new char[utf8.GetMaxCharCount(bytes.Length)];
                var decoder = utf8.GetDecoder();
                int total = 0;
                while (!done)
                {
                    int n = await stream.ReadAsync(bytes, 0, bytes.Length, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    total += n;
                    if (total > ResponseLimit) throw new Failure("Model response is too large.");
                    int count = decoder.GetChars(bytes, 0, n, chars, 0, n == 0);
                    for (int i = 0; i < count && !done; ++i) Character(chars[i]);
                    if (n == 0)
                    {
                        if (plain) Event(pending.ToString(), true);
                        else
                        {
                            if (line.Length != 0) EndLine();
                            if (pending.Length > 0) Event(pending.ToString(), false);
                        }
                        break;
                    }
                }
                token.ThrowIfCancellationRequested();
                if (!done) throw new Failure("Interrupted model stream. No step accepted.");
                if (String.IsNullOrWhiteSpace(text.ToString())) throw new Failure("The model returned no step.");
                return text.ToString();
            }

            // SSE is UTF-8. Support split characters, CRLF, comments and multi-line events.
            void Character(char ch)
            {
                if (!detected)
                {
                    if (ch == '\uFEFF' || Char.IsWhiteSpace(ch)) return;
                    detected = true;
                    plain = ch == '{';
                }
                if (plain) { pending.Append(ch); return; }
                if (ch == '\n' || ch == '\r')
                {
                    if (!(sawCr && ch == '\n')) EndLine();
                    sawCr = ch == '\r';
                }
                else { sawCr = false; line.Append(ch); }
            }

            void EndLine()
            {
                string value = line.ToString();
                line.Clear();
                if (value.Length == 0)
                {
                    if (pending.Length != 0) Event(pending.ToString(), false);
                    pending.Clear();
                }
                else if (value.StartsWith("data:", StringComparison.Ordinal))
                {
                    if (pending.Length > 0) pending.Append('\n');
                    pending.Append(value.Substring(5).TrimStart(' '));
                }
            }

            static object Get(object obj, string key)
            {
                object field;
                var map = obj as Dict;
                return map != null && map.TryGetValue(key, out field) ? field : null;
            }

            static string Str(object obj, string key) { return Get(obj, key) as string; }
            static object[] Items(object obj, string key) { return Get(obj, key) as object[] ?? new object[0]; }

            void Add(string s)
            {
                if (String.IsNullOrEmpty(s)) return;
                if (text.Length + s.Length > 24000) throw new Failure("The proposed step is too large.");
                if (!notified && progress != null)
                {
                    progress("Receiving plan…");
                    notified = true;
                }
                text.Append(s);
            }

            static Failure Incomplete()
            {
                return new Failure("Model declined, truncated or failed the step.");
            }

            void Event(string raw, bool single)
            {
                if (String.IsNullOrWhiteSpace(raw)) return;
                bool compatible = provider != "openai" && provider != "anthropic" && provider != "gemini";
                if (compatible && raw.Trim() == "[DONE]") { done = true; return; }
                object obj;
                try { obj = Json().DeserializeObject(raw); }
                catch (Exception) { throw new Failure("Malformed provider response."); }
                string kind = Str(obj, "type");
                if (Get(obj, "error") != null || kind == "error")
                    throw new Failure("Provider returned an error. Check the model settings.");
                switch (provider)
                {
                    case "openai":
                        if (kind == "response.output_text.delta") Add(Str(obj, "delta"));
                        if (kind == "response.failed" || kind == "response.incomplete"
                            || (kind ?? "").StartsWith("response.refusal.", StringComparison.Ordinal))
                            throw Incomplete();
                        if (kind == "response.completed" || single)
                        {
                            object res = single ? obj : Get(obj, "response");
                            string status = Str(res, "status");
                            if ((status != null && status != "completed") || (single && status == null)) throw Incomplete();
                            if (text.Length == 0)
                                foreach (object item in Items(res, "output"))
                                    foreach (object piece in Items(item, "content"))
                                        if (Str(piece, "type") == "output_text") Add(Str(piece, "text"));
                            done = true;
                        }
                        break;
                    case "anthropic":
                        var delta = Get(obj, "delta");
                        string reason = Str(single ? obj : delta, "stop_reason");
                        if (reason != null && reason != "end_turn" && reason != "stop_sequence") throw Incomplete();
                        if (kind == "content_block_delta" && Str(delta, "type") == "text_delta") Add(Str(delta, "text"));
                        if (single)
                            foreach (object part in Items(obj, "content"))
                                if (Str(part, "type") == "text") Add(Str(part, "text"));
                        done = kind == "message_stop" || (single && reason != null);
                        break;
                    case "gemini":
                        if (Get(Get(obj, "promptFeedback"), "blockReason") != null) throw Incomplete();
                        var candidates = Items(obj, "candidates");
                        if (candidates.Length == 0) break;
                        var candidate = candidates[0];
                        string finish = Str(candidate, "finishReason");
                        if (finish != null && finish != "STOP") throw Incomplete();
                        foreach (object part in Items(Get(candidate, "content"), "parts"))
                            if (!Object.Equals(Get(part, "thought"), true)) Add(Str(part, "text"));
                        done = finish == "STOP";
                        break;
                    default:
                        var choices = Items(obj, "choices");
                        if (choices.Length == 0) break;
                        var choice = choices[0];
                        string stop = Str(choice, "finish_reason");
                        if (stop != null && stop.Length != 0 && stop != "stop") throw Incomplete();
                        object message = Get(choice, single ? "message" : "delta");
                        if (Get(message, "refusal") != null || Get(message, "tool_calls") != null)
                            throw Incomplete();
                        object content = Get(message, "content");
                        Add(content as string);
                        if (content is object[])
                            foreach (object part in (object[])content)
                                if (Str(part, "type") == "text") Add(Str(part, "text"));
                        done = stop == "stop";
                        break;
                }
            }
        }
    }
}
