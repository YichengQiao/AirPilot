using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AirPilot
{
    // This capability terminates at a review card. No API to read the screen,
    // select a target, approve, initiate inference or execute input is exposed.
    public sealed class Bridge : IDisposable
    {
        const int MaxChars = 1024;
        const int MaxBytes = 4096;
        const int MaxRpcBytes = 65536;
        const string Tool = "airpilot_propose";
        const string Modern = "2026-07-28";
        const string MetaPrefix = "io.modelcontextprotocol/";
        static readonly string[] Versions = { Modern, "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly object Info = new { name = "AirPilot", version = ReleaseLabel() };

        static string ReleaseLabel()
        {
            var assembly=typeof(Bridge).Assembly;
            var label=Attribute.GetCustomAttribute(assembly,typeof(System.Reflection.AssemblyInformationalVersionAttribute))
                as System.Reflection.AssemblyInformationalVersionAttribute;
            return label==null?assembly.GetName().Version.ToString(3):label.InformationalVersion;
        }
        static readonly object Capabilities = new { tools = new { listChanged = false } };
        readonly NamedPipeServerStream pipe;
        readonly Func<string, bool> propose;
        volatile bool closing;

        static SecurityIdentifier User
        {
            get { using (var account = WindowsIdentity.GetCurrent()) return account.User; }
        }

        static string PipeName
        {
            get
            {
                using (var process = Process.GetCurrentProcess())
                    return "AirPilot.Proposals." + User.Value + "." + process.SessionId;
            }
        }

        public Bridge(Func<string, bool> propose)
        {
            if (propose == null) throw new ArgumentNullException("propose");
            this.propose = propose;
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(User);
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            security.AddAccessRule(new PipeAccessRule(User, PipeAccessRights.FullControl, AccessControlType.Allow));
            pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous, MaxBytes + 4, 1, security);
            Task.Run((Action)Listen);
        }

        static bool Valid(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || text.Length > MaxChars) return false;
            for (int i = 0; i < text.Length; ++i)
            {
                UnicodeCategory kind = CharUnicodeInfo.GetUnicodeCategory(text, i);
                if (kind == UnicodeCategory.Control || kind == UnicodeCategory.Format ||
                    kind == UnicodeCategory.LineSeparator || kind == UnicodeCategory.ParagraphSeparator ||
                    kind == UnicodeCategory.Surrogate) return false;
                if (Char.IsSurrogatePair(text, i)) ++i;
            }
            return true;
        }

        // A client that writes an incomplete frame cannot hold the pipe open indefinitely.
        static byte[] Read(PipeStream channel, int count)
        {
            var buffer = new byte[count];
            int pos = 0;
            var time = Stopwatch.StartNew();
            while (pos < count)
            {
                int left = 1200 - (int)time.ElapsedMilliseconds;
                if (left <= 0) throw new TimeoutException();
                IAsyncResult operation = channel.BeginRead(buffer, pos, count - pos, null, null);
                if (!operation.AsyncWaitHandle.WaitOne(left)) throw new TimeoutException();
                int n = channel.EndRead(operation);
                if (n < 1) throw new EndOfStreamException();
                pos += n;
            }
            return buffer;
        }

        void Listen()
        {
            while (!closing)
            {
                try
                {
                    pipe.WaitForConnection();
                    int length = BitConverter.ToInt32(Read(pipe, 4), 0);
                    if (length <= 0 || length > MaxBytes) continue;
                    string text = Utf8.GetString(Read(pipe, length));
                    bool queued = Valid(text) && !closing && propose(text);
                    pipe.WriteByte((byte)(queued ? 1 : 0));
                    // Wait for the peer to consume the acknowledgement before disconnecting.
                    Read(pipe, 1);
                }
                catch (Exception) { /* Reject invalid frames and disconnected clients without logging their data. */ }
                finally
                {
                    try { if (!closing) pipe.Disconnect(); }
                    catch (InvalidOperationException) { }
                    catch (IOException) { }
                }
            }
        }

        public void Dispose()
        {
            closing = true;
            pipe.Dispose();
        }

        static bool Offer(string text)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                    PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
                {
                    client.Connect(450);
                    if (!User.Equals(client.GetAccessControl().GetOwner(typeof(SecurityIdentifier)))) return false;
                    byte[] data = Utf8.GetBytes(text);
                    client.Write(BitConverter.GetBytes(data.Length), 0, 4);
                    client.Write(data, 0, data.Length);
                    bool accepted = Read(client, 1)[0] == 1;
                    client.WriteByte(0);
                    return accepted;
                }
            }
            catch (Exception) { return false; }
        }

        static object Get(Dictionary<string, object> obj, string key)
        {
            object value;
            return obj != null && obj.TryGetValue(key, out value) ? value : null;
        }
        static object Failure(object id, int code, string message)
        {
            return new { jsonrpc = "2.0", id, error = new { code, message } };
        }
        static object Result(object id, object result) { return new { jsonrpc = "2.0", id, result }; }
        static object ToolResult(object id, bool success, string message)
        {
            return Result(id, new { isError = !success, content = new[] { new { type = "text", text = message } } });
        }

        static object Respond(Dictionary<string, object> request, ref bool legacy)
        {
            string method = Get(request, "method") as string;
            object id = Get(request, "id");
            if ((Get(request, "jsonrpc") as string) != "2.0" || String.IsNullOrWhiteSpace(method))
                return Failure(null, -32600, "Invalid Request");
            if (!request.ContainsKey("id")) return null; // Never forward a notification as an instruction.
            if (!(id is string || id is int || id is long))
                return Failure(null, -32600, "Invalid request id");
            var args = Get(request, "params") as Dictionary<string, object>;
            if (method == "initialize")
            {
                if (legacy) return Failure(id, -32600, "Already initialized");
                string requested = Get(args, "protocolVersion") as string;
                if (String.IsNullOrEmpty(requested)) return Failure(id, -32602, "Missing protocolVersion");
                legacy = true;
                string protocolVersion = Array.IndexOf(Versions, requested) > 0 ? requested : Versions[1];
                return Result(id, new { protocolVersion, capabilities = Capabilities, serverInfo = Info });
            }
            if (!legacy)
            {
                var meta = Get(args, "_meta") as Dictionary<string, object>;
                string requested = Get(meta, MetaPrefix + "protocolVersion") as string;
                if (requested == null) return Failure(id, -32602, "Missing protocol metadata or initialize");
                if (requested != Modern)
                    return new { jsonrpc = "2.0", id, error = new { code = -32022,
                        message = "Unsupported protocol version", data = new { supported = Versions, requested } } };
                if (!(Get(meta, MetaPrefix + "clientCapabilities") is Dictionary<string, object>))
                    return Failure(id, -32602, "Missing client capabilities");
                if (method == "server/discover")
                    return Result(id, new { supportedVersions = Versions, capabilities = Capabilities,
                        _meta = new Dictionary<string, object> { { MetaPrefix + "serverInfo", Info } } });
            }
            if (method == "ping") return Result(id, new object());
            if (method == "tools/list")
                return Result(id, new { tools = new[] { new {
                    name = Tool, title = "Propose a task in AirPilot",
                    description = "Put a single-line task in AirPilot for a person to review. Acknowledgement only. Never executes or returns screen contents.",
                    inputSchema = new {
                        type = "object", additionalProperties = false, required = new[] { "text" },
                        properties = new { text = new { type = "string", minLength = 1, maxLength = MaxChars } }
                    }
                } } });
            if (method != "tools/call") return Failure(id, -32601, "Method not found");
            if (Get(args, "name") as string != Tool) return Failure(id, -32602, "Unknown tool");
            var input = Get(args, "arguments") as Dictionary<string, object>;
            string text = Get(input, "text") as string;
            if (!Valid(text) || input.Count != 1)
                return ToolResult(id, false, "Expected a single plain-text line of up to 1024 characters.");
            return Offer(text) ? ToolResult(id, true, "Queued for review in AirPilot. No action has been executed.")
                               : ToolResult(id, false, "Unavailable or busy. Check AirPilot and the local bridge setting.");
        }

        public static int RunStdio()
        {
            using (var input = new BufferedStream(Console.OpenStandardInput()))
            using (var output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" })
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxRpcBytes, RecursionLimit = 12 };
                var buffer = new byte[MaxRpcBytes];
                bool legacy = false;
                while (true)
                {
                    int next, count = 0;
                    bool over = false;
                    while ((next = input.ReadByte()) != -1 && next != '\n')
                    {
                        if (count < buffer.Length) buffer[count++] = (byte)next;
                        else over = true;
                    }
                    if (count == 0 && next == -1) return 0;
                    object response;
                    try
                    {
                        if (over) response = Failure(null, -32600, "Message too large");
                        else response = Respond(serializer.DeserializeObject(Utf8.GetString(buffer, 0, count))
                            as Dictionary<string, object>, ref legacy);
                    }
                    catch (Exception) { response = Failure(null, -32700, "Parse error"); }
                    if (response != null) output.WriteLine(serializer.Serialize(response));
                }
            }
        }
    }
}
