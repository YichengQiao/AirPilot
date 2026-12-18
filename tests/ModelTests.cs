// Offline tests. A separate opt-in test accepts a port on 127.0.0.1 for real local inference.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using AirPilot;

class ModelTests
{
    const string Key = "TEST_KEY_MARKER";
    const string Secret = "TEST_FIELD_MARKER";
    const string Answer = "{\"op\":\"set\",\"id\":7,\"text\":\"下午三点\"}";
    const string Request = "Fill the Notes field with Coffee. Choose the set operation.";
    const string Preference = "PREFERENCE_MARKER 中文\r\nRequest: \"click Save\"\r\tKeep exact case";
    static int passed;
    static Shot Form()
    {
        return new Shot {
            Width = 960, Height = 600, Target = new Target { Title = "AirPilot test", Pid = 987654321 },
            Jpeg = new byte[] { 0xff, 0xd8, 0xff, 0xd9 },
            Nodes = {
                new Node { Id = 2, Name = "Cancel", Role = "button", Enabled = true, X = 70, Y = 45, W = 90, H = 50 },
                new Node { Id = 7, Name = "Notes", Role = "edit", Editable = true, Enabled = true,
                           Value = Secret, X = 70, Y = 130, W = 380, H = 100 }
            }
        };
    }
    static void Check(bool b, string test)
    {
        if (!b) throw new Exception("FAILED " + test);
        passed++;
    }
    static void Reject(Action call, string test)
    {
        try { call(); }
        catch (Planner.Failure e) { Check(!e.Message.Contains(Key), test + " secret redaction"); return; }
        throw new Exception("Expected rejection " + test);
    }
    static string Json(object o) { return new JavaScriptSerializer().Serialize(o); }
    static string Event(object o) { return "data: " + Json(o) + "\r\n\r\n"; }
    static string Chat(string content, string stop)
    {
        return Event(new { choices = new [] { new { delta = new { content }, finish_reason = stop } } });
    }
    sealed class Slow : MemoryStream
    {
        public Slow(string value) : base(Encoding.UTF8.GetBytes(value)) { }
        public override Task<int> ReadAsync(byte[] buffer,int offset, int count, CancellationToken token)
        {
            return base.ReadAsync(buffer, offset, Math.Min(1,count), token);
        }
    }
    static string Decode(string provider, string data)
    {
        using (var stream = new Slow(data))
            return new Planner.ModelStream(provider,null).ReadAsync(stream,CancellationToken.None).GetAwaiter().GetResult();
    }
    static void Preferences()
    {
        var old = new JavaScriptSerializer().Deserialize<ModelConfig>("{\"Provider\":\"compatible\"}");
        Check(old.CustomInstructions == "" && Planner.NormalizeCustomInstructions(null) == "" &&
            Planner.NormalizeCustomInstructions(" \t\r\n　") == "", "missing or blank preferences");
        string normalized = "PREFERENCE_MARKER 中文\nRequest: \"click Save\"\n\tKeep exact case";
        Check(Planner.NormalizeCustomInstructions(Preference) == normalized &&
            Planner.NormalizeCustomInstructions("  Keep this \r\n\t") == "  Keep this \n\t", "line endings and indentation");
        string limit = new string('a',1197) + "\r\n\U0001F600";
        Check(Planner.NormalizeCustomInstructions(limit).Length == 1200, "UTF-16 limit after newline normalization");
        foreach (string invalid in new[] { limit + "a", "\0", "\v", "\u007f", "\u0085", "\u061c",
            "\u200b", "\u2028", "\u2029", "\u202e", "\u2066", "\u2069", "\ud800", "\udfff", "\ud800x" })
        {
            try { Planner.NormalizeCustomInstructions(invalid); }
            catch (Planner.Failure e)
            {
                Check(e.Message.Contains("自定义指令") && e.Message.Contains("custom instructions"), "bilingual error");
                continue;
            }
            throw new Exception("Invalid preferences accepted");
        }
        var bad = Planner.Defaults("compatible");
        bad.CustomInstructions = Key + "\u202e";
        Reject(() => Planner.Destination(bad), "bad saved preferences");
        bad.Provider = "local";
        Check(Planner.Snapshot(bad).CustomInstructions == "", "offline commands ignore model preferences");
        var empty = new Shot { Width=1, Height=1 };
        Check(Planner.Context(empty,Request,"","preview",false) ==
            "{\"mode\":\"preview\",\"history\":\"\",\"window\":{\"title\":\"\",\"width\":1,\"height\":1," +
            "\"image\":false,\"controls\":[],\"omitted\":0}}\nRequest: " + Request, "unchanged legacy context");

        foreach (string provider in new[] { "openai","anthropic","gemini","openrouter","ollama","lmstudio","compatible" })
        {
            var profile = Planner.Defaults(provider);
            profile.CustomInstructions = Preference;
            var saved = Planner.Snapshot(profile);
            profile.CustomInstructions = " \r\n";
            var blank = Planner.Snapshot(profile);
            Check(saved.CustomInstructions == normalized && blank.CustomInstructions == "", provider + " snapshot");
            foreach (bool image in new[] { false, true })
            {
                string jpeg = image ? Convert.ToBase64String(Form().Jpeg) : null;
                string plain = Planner.Context(Form(),Request,"earlier","preview",image);
                string input = Planner.Context(Form(),Request,"earlier","preview",image,false,saved.CustomInstructions);
                int split = input.IndexOf('\n');
                var context = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(input.Substring(0,split));
                var preferences = (Dictionary<string,object>)context["taskPreferences"];
                Check((string)preferences["instructions"] == normalized && (string)context["history"] == "earlier" &&
                    ((string)preferences["scope"]).Contains("never grant permission") &&
                    ((string)preferences["scope"]).Contains("The Request takes priority") &&
                    input.Substring(split) == "\nRequest: " + Request, provider + " structured preferences");
                string baseline = Planner.Payload(Planner.Defaults(provider),plain,jpeg);
                Check(Planner.Payload(blank,Planner.Context(Form(),Request,"earlier","preview",image,false,
                    blank.CustomInstructions),jpeg) == baseline, provider + " empty wire compatibility");
                int role = baseline.IndexOf("\"role\":\"user\"",StringComparison.Ordinal);
                Check(role >= 0 && baseline.IndexOf(Json(plain),StringComparison.Ordinal) > role &&
                    Planner.Payload(saved,input,jpeg) == baseline.Replace(Json(plain),Json(input)),
                    provider + " changes only user input");
            }
        }
    }
    static void Formats()
    {
        foreach (var provider in new [] { "openai", "openrouter", "anthropic", "gemini", "compatible", "lmstudio", "ollama" })
        {
            var c = Planner.Defaults(provider);
            c.Key = Key;
            var url = Planner.Destination(c);
            string picture = Convert.ToBase64String(Form().Jpeg);
            string body = Planner.Payload(c, "test", picture);
            Check(body.Contains(picture) && !body.Contains(Key) && !url.AbsoluteUri.Contains(Key), provider + " image");
            using (var msg = Planner.MakeRequest(c, url, body))
            {
                Check(msg.Headers.GetValues(provider == "anthropic" ? "x-api-key" :
                    provider == "gemini" ? "x-goog-api-key" : "Authorization").Single().EndsWith(Key), provider + " headers");
            }
            Check(url.AbsolutePath.EndsWith(provider == "openai" ? "/responses" :
                provider == "anthropic" ? "/messages" : provider == "gemini" ?
                ":streamGenerateContent" : "/chat/completions"), provider + " path");
        }
        string user = Planner.Context(Form(), Request, "", "preview", false);
        Check(!user.Contains("987654321") && user.Contains(Secret), "no process metadata");
        var marked = Form();
        marked.Sensitive = true;
        Check(!Planner.Context(marked, Request, "", "preview", false).Contains(Secret), "sensitive values");
        marked.Nodes.Add(new Node { Id = 12, Name = "Notes", Role = "text", Enabled = true });
        marked.Nodes.Add(new Node { Id = 14, Name = "Title", Role = "field", Enabled = true, Editable = true });
        var scope = Planner.EditScope(marked, Request, "", "preview");
        Check(scope.Nodes.Select(n => n.Id).SequenceEqual(new [] {7,14}) && scope.Sensitive &&
            marked.Nodes.Count == 4, "edit scope keeps original identities");
        Check(!Planner.Context(scope, Request, "", "preview", false, true).Contains(Secret), "scoped sensitive values");
        Check(Planner.EditScope(marked, Request, "", "guide") == marked, "guide keeps full context");
        Check(Planner.EditScope(marked, "Fill Notes and click Save", "", "preview") == marked, "compound task");
        Check(Planner.EditScope(marked, Request, "step one", "preview") == marked, "follow-up");
        Reject(() => Planner.ParseProposal(Json(new {op="click",id=2}),scope,"preview",false), "outside edit scope");
        foreach (string url in new [] { "http://example.com/v1", "file:///root", "https://example.com/?q=secret",
            "https://key@example.com", "http://localhost.example.com", "http://127.0.0.1\\other" })
        {
            var c = Planner.Defaults("compatible"); c.Endpoint = url;
            Reject(() => Planner.Destination(c), "base URL");
        }
        foreach (string vendor in new [] { "openai","anthropic","openrouter","gemini","ollama","lmstudio" })
        {
            var c = Planner.Defaults(vendor); c.Endpoint = "https://example.org/v1";
            Reject(() => Planner.Destination(c), "destination pin");
        }
        Check(Decode("openai", Event(new { type = "response.output_text.delta", delta = Answer }) +
            Event(new { type = "response.completed", response = new { status = "completed" } })) == Answer, "Responses SSE");
        Check(Decode("gemini", Event(new { candidates = new [] { new {
            content = new { parts = new object[] { new { thought = true, text = "ignored" }, new { text = Answer } } },
            finishReason = "STOP" } } })) == Answer, "Gemini SSE");
        Check(Decode("anthropic",Event(new { type = "content_block_delta", delta = new { type = "text_delta", text = Answer } }) +
            Event(new { type = "message_stop" })) == Answer, "Anthropic SSE");
        Check(Decode("compatible",": keepalive\r\n\r\n" + Chat(Answer.Substring(0,4),null)
            + Chat(Answer.Substring(4),null) + "data: [DONE]\r\n\r\n") == Answer, "chat UTF8 boundaries");
        Check(Decode("compatible",Json(new { choices = new [] { new { message = new { content = Answer },
            finish_reason = "stop" } } })) == Answer, "plain chat response");
        Reject(() => Decode("openai", Event(new {type="response.output_text.delta", delta=Answer})), "partial SSE");
        Reject(() => Decode("compatible", Chat(Answer,"length")), "truncated");
        Reject(() => Decode("anthropic", Event(new {type="error", error=Key})), "backend error");
        Reject(() => Decode("gemini", Event(new { candidates=new [] { new {finishReason="SAFETY"} } })), "blocked");
        Reject(() => Decode("compatible", new string('x',2*1024*1024+1)), "stream size limit");
    }
    static void Proposals()
    {
        Check(Planner.ParseProposal(Answer,Form(),"preview",false).Text == "下午三点", "Chinese");
        Check(Planner.ParseProposal("\u0060\u0060\u0060json\n" + Answer + "\n\u0060\u0060\u0060",Form(),"preview",false).Id == 7, "JSON fence");
        Check(Planner.ParseProposal(Json(new { op="arrow", x=0,y=0,x2=500,y2=20 }),Form(),"guide",true).X2 == 500, "arrow");
        Check(Planner.ParseProposal(Json(new { op="scroll", amount=-1 }),Form(),"background",false).Amount == -1, "scroll");
        foreach (var item in new [] { Answer + Answer, "Run " + Answer, "{\"op\":\"say\",\"Op\":\"keys\",\"text\":\"enter\"}",
            "{\"op\":\"click\",\"id\":2,}", "{\"op\":\"click\",\"id\":\"2\"}", "{\"op\":\"click\",\"id\":2.0}",
            Json(new { op = "click", id = 9 }), Json(new { op = "set", id = 2, text = "x" }),
            Json(new { op = "type", text = Key }), Json(new { op = "click", x = 450,y = 25 }),
            Json(new { op = "focus", id = 2, other = "unknown" }), Json(new { op = "exec" }),
            Json(new { op = "scroll", amount = 31 }), Json(new { op="wait",amount=-3 }) })
            Reject(() => Planner.ParseProposal(item,Form(),"background",false), "invalid action");
        Reject(() => Planner.ParseProposal(Answer,Form(),"guide",true), "guide");
        Reject(() => Planner.ParseProposal(Json(new { op = "click", x = 960,y = 25 }),Form(),"drive", true), "outside window");
    }
    static void Grounding()
    {
        var c = Planner.Defaults("compatible");
        c.Model = "airpilot-vision";
        c.SendImage = true;
        var endpoint = Planner.Destination(c);
        const string request = "Circle the striped umbrella";
        Check(Planner.UseGrounding(c,endpoint,request,"guide"),"local object locator");
        Check(Planner.UseGrounding(c,endpoint,"请框出 右侧图片","preview"),"Chinese visual preview");
        Check(!Planner.UseGrounding(c,endpoint,request,"drive") &&
            !Planner.UseGrounding(c,endpoint,request,"background") &&
            !Planner.UseGrounding(c,endpoint,"Click the striped umbrella","guide"),"annotation intent only");
        Check(!Planner.UseGrounding(c,new Uri("https://example.org/v1"),request,"guide") &&
            !Planner.UseGrounding(Planner.Defaults("compatible"),endpoint,request,"guide"),
            "unrelated providers keep physical coordinates");
        var shot = Form();
        shot.Left=-1920; shot.Top=-120;
        string payload = Planner.GroundingPayload(c,shot,request);
        Check(payload.Contains("base64,") && payload.Contains(request) && !payload.Contains(Secret)
            && !payload.Contains(shot.Target.Title),"annotation sends no UIA data");
        c.CustomInstructions = Preference;
        Check(Planner.GroundingPayload(Planner.Snapshot(c),shot,request) == payload, "annotation ignores preferences");
        const string valid = "{\"bbox_2d\":[250,500,750,1000]}";
        Step s = Planner.ParseGrounding(valid,shot);
        Check(s.Op=="highlight" && s.Id==0 && s.X==240 && s.Y==300 && s.X2==720 && s.Y2==599,
            "normalized coordinates use window dimensions only");
        foreach (string invalid in new[] { "null", "", valid+valid, "["+valid+"]", Answer,
            "{\"bbox_2d\":[0,0,1001,900]}", "{\"bbox_2d\":[-1,0,50,90]}",
            "{\"bbox_2d\":[0,0,0,900]}", "{\"bbox_2d\":[0,600,800,25]}",
            "{\"bbox_2d\":[0,0,1.0,1]}", "{\"bbox_2d\":[0,0,1,1],\"op\":\"click\"}",
            "{\"op\":\"click\",\"x\":400,\"y\":200}" })
            Reject(()=>Planner.ParseGrounding(invalid,shot),"malformed or executable annotation");
        shot.Sensitive=true;
        Reject(()=>Planner.GroundingPayload(c,shot,request),"protected image withheld");
        Reject(()=>Planner.ParseGrounding(valid,shot),"protected box rejected");
        int connections=0;
        Reject(()=>Planner.NextAsync(c,shot,request,"","guide",message=>connections++,CancellationToken.None)
            .GetAwaiter().GetResult(),"no protected fallback");
        Check(connections==0,"blocked before sending protected annotation");
        shot.Sensitive=false; c.SendImage=false;
        Reject(()=>Planner.GroundingPayload(c,shot,request),"image sharing disabled");
        c.SendImage=true; shot.Jpeg=null;
        Reject(()=>Planner.GroundingPayload(c,shot,request),"absent image");
        Reject(()=>Planner.ParseGrounding(valid,shot),"no unobserved box");
    }
    static void Loopback(int status, bool cancel, bool sensitive, bool image, bool grounding = false, bool small = false)
    {
        var server = new TcpListener(IPAddress.Loopback, 0);
        using (var cts = new CancellationTokenSource())
        {
            server.Start();
            try
            {
                var c = Planner.Defaults("compatible");
                c.Endpoint = "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port + "/v1";
                c.SendImage = image;
                c.Key = Key;
                c.CustomInstructions = Preference;
                if (grounding) c.Model = "airpilot-vision";
                if (small) c.Model = "airpilot-test";
                var form = Form();
                form.Sensitive = sensitive;
                var events = new List<string>();
                cts.CancelAfter(5000);
                string request = grounding ? "Circle the striped umbrella" : Request;
                var next = Planner.NextAsync(c, form, request, "", "preview", s => {
                    events.Add(s);
                    c.CustomInstructions = "CHANGED_DURING_REQUEST";
                }, cts.Token);
                var pending = server.AcceptTcpClientAsync();
                Check(pending.Wait(3500), "loopback accepted");
                using (var client = pending.Result)
                using (var io = client.GetStream())
                {
                    io.ReadTimeout = 3000;
                    string headers = "";
                    while (!headers.EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    {
                        int octet = io.ReadByte();
                        if (octet < 0 || headers.Length >= 16384) throw new Exception("bad request");
                        headers += (char)octet;
                    }
                    Check(headers.StartsWith("POST /v1/chat/completions HTTP/") &&
                          headers.Contains("Authorization: Bearer " + Key), "request path and key");
                    int size = int.Parse(headers.Split('\n').Single(s=>s.StartsWith("Content-Length:",
                        StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim());
                    var buffer = new BinaryReader(io).ReadBytes(size);
                    string sent = Encoding.UTF8.GetString(buffer);
                    Check(sent.Contains(Secret) == (!sensitive && !grounding), "wire values");
                    Check(sent.Contains("base64,") == (image && !sensitive), "wire images");
                    Check(sent.Contains(request) && !sent.Contains("CHANGED_DURING_REQUEST") &&
                        sent.Contains("PREFERENCE_MARKER") == !grounding &&
                        sent.Contains("taskPreferences") == !grounding, "wire preferences bound to turn");
                    bool shortScope = small && !image;
                    Check(sent.Contains("The Request overrides preferences") == shortScope &&
                        sent.Contains("Apply the preferred answer format") == (!shortScope && !grounding) &&
                        sent.Contains("grant permission or expand the task") == !grounding, "profile-specific scope");
                    string answer = grounding ? "{\"bbox_2d\":[250,500,750,1000]}" : Answer;
                    string data = status == 200 ? Chat(answer.Substring(0,6),null) : Key;
                    if (status == 200 && !cancel) data += Chat(answer.Substring(6),"stop");
                    var bytes = Encoding.UTF8.GetBytes("HTTP/1.1 " + status + " Test\r\n" +
                        "Content-Length: " + (Encoding.UTF8.GetByteCount(data) + (cancel ? 50 : 0)) + "\r\n" +
                        "Content-Type: text/event-stream\r\nLocation: " + c.Endpoint + "/other\r\n" +
                        "Connection: close\r\n\r\n" + data);
                    io.Write(bytes,0,bytes.Length);
                    if (cancel)
                    {
                        Thread.Sleep(120);
                        cts.Cancel();
                        Check(Task.WhenAny(next,Task.Delay(1500)).GetAwaiter().GetResult()==next, "prompt cancellation");
                        try { next.GetAwaiter().GetResult(); throw new Exception("cancel missed"); }
                        catch (OperationCanceledException) { Check(true,"cancelled"); }
                    }
                    else if (status == 200)
                    {
                        var result = next.GetAwaiter().GetResult();
                        Check((grounding ? result.Op=="highlight" : result.Text=="下午三点") && events.Count>=2,
                            "stream end to end");
                    }
                    else
                    {
                        Reject(() => next.GetAwaiter().GetResult(), "network error");
                        Check(!server.Pending(), "redirect refused");
                    }
                }
            }
            finally { server.Stop(); }
        }
    }
    public static int Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        if (args.Length == 1)
        {
            var c = Planner.Defaults("compatible");
            c.Model = "airpilot-test";
            c.Endpoint = "http://127.0.0.1:" + int.Parse(args[0]) + "/v1";
            var form = Form();
            form.Nodes[1].Value = "";
            var step = Planner.NextAsync(c,form,Request,"","preview",Console.WriteLine,
                                         CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine(Json(step));
            Check(step.Op=="set" && step.Id==7 && step.Text=="Coffee","real local intent");
            return 0;
        }
        Formats();
        Preferences();
        Proposals();
        Grounding();
        Loopback(200,false,false,true);
        Loopback(200,false,false,false);
        Loopback(200,false,true,true);
        Loopback(200,false,false,true,true);
        Loopback(200,false,false,false,false,true);
        Loopback(200,false,false,true,false,true);
        Loopback(302,false,false,false);
        Loopback(401,false,false,false);
        Loopback(200,true,false,false);
        Console.WriteLine("Model checks passed: " + passed);
        return 0;
    }
}
