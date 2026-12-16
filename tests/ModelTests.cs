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
        // Non-square, odd physical dimensions make it easy to detect swapped axes
        // or a division by 1000 that sends the final coordinate outside the client.
        var large = Form();
        large.Width = 1921; large.Height = 1201; large.Left = -2000; large.Top = 300;
        var drag = Planner.ParseProposal(Json(new { op="drag", x=0, y=0, x2=1000, y2=1000 }),
            large,"drive",true,true);
        Check(drag.X==0 && drag.Y==0 && drag.X2==1920 && drag.Y2==1200, "window-relative corners");
        var point = Planner.ParseProposal(Json(new { op="point", x=250,y=750 }),large,"guide",true,true);
        Check(point.X==480 && point.Y==900, "scale each physical axis independently");
        var raw = Planner.ParseProposal(Json(new { op="click", x=1500, y=999 }),large,"drive",true);
        Check(raw.X==1500 && raw.Y==999, "physical coordinate path");
        Check(Planner.Context(Form(),"point","","guide",true,false,true).Contains("\"bounds\":[72,75,95,84]"),
            "normalized UIA bounds cover original control");
        foreach (var item in new [] {Json(new {op="click", x=1001, y=500}),
            Json(new {op="point", x=500}), Json(new {op="click", id=2, x=-1, y=-1}),
            Json(new {op="click", id=0, x=500,y=500}), Json(new {op="point", x=0, y=0, x2=-1}),
            Json(new {op="highlight",x=0,y=0,x2=500,y2=1001}), Json(new {op="drag",x=1,y=2,x2=3})})
            Reject(()=>Planner.ParseProposal(item,large,"preview",true,true),"invalid grid or ambiguous target");
        Reject(()=>Planner.ParseProposal(Json(new {op="point",x=0,y=0}),large,"guide",false,true),
            "grid requires an image");
        var tiny=Form(); tiny.Width=60; tiny.Height=60;
        Reject(()=>Planner.ParseProposal(Json(new {op="drag",x=0,y=0,x2=1,y2=1}),tiny,"drive",true,true),
            "collapsed drag");
    }
    static void Loopback(int status, bool cancel, bool sensitive, bool image)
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
                var form = Form();
                form.Sensitive = sensitive;
                var events = new List<string>();
                cts.CancelAfter(5000);
                var next = Planner.NextAsync(c, form, Request, "", "preview", s => events.Add(s), cts.Token);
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
                    Check(sent.Contains(Secret) == !sensitive, "wire values");
                    Check(sent.Contains("base64,") == (image && !sensitive), "wire images");
                    string data = status == 200 ? Chat(Answer.Substring(0,6),null) : Key;
                    if (status == 200 && !cancel) data += Chat(Answer.Substring(6),"stop");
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
                        Check(next.GetAwaiter().GetResult().Text == "下午三点" && events.Count>=2, "stream end to end");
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
        Proposals();
        Loopback(200,false,false,true);
        Loopback(200,false,false,false);
        Loopback(200,false,true,true);
        Loopback(302,false,false,false);
        Loopback(401,false,false,false);
        Loopback(200,true,false,false);
        Console.WriteLine("Model checks passed: " + passed);
        return 0;
    }
}
