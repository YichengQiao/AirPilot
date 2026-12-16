using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using AirPilot;

static class BridgeTests
{
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    static string Send(Process client, object value, string expected)
    {
        client.StandardInput.WriteLine(value as string ?? Json.Serialize(value));
        string answer = client.StandardOutput.ReadLine();
        Check(answer != null && answer.Contains(expected), "Expected " + expected + " got " + answer);
        Json.DeserializeObject(answer);
        return answer;
    }

    static Process Client()
    {
        var runner = Process.GetCurrentProcess().MainModule.FileName;
        return Process.Start(new ProcessStartInfo(runner, "--mcp") {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardOutputEncoding = new UTF8Encoding(false)
        });
    }

    static object Call(string text)
    {
        return new { jsonrpc = "2.0", id = 3, method = "tools/call",
            @params = new { name = "airpilot_propose", arguments = new { text } } };
    }

    static int Main(string[] args)
    {
        if (args.Contains("--mcp")) return Bridge.RunStdio();
        Console.InputEncoding = new UTF8Encoding(false);
        var messages = new ConcurrentQueue<string>();
        using (var client = Client())
        {
            string init = "{\"jsonrpc\":\"2.0\",\"id\":\"init\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-11-25\"}}";
            string discover = "{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"server/discover\",\"params\":{\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}}}}";
            Send(client, Call("before initialization"), "-32602");
            Send(client, discover, "supportedVersions");
            Send(client, discover.Replace("2026-07-28", "2031-11-22"), "-32022");
            Send(client, init, "2025-11-25");
            client.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            Send(client, new { jsonrpc = "2.0", id = 2, method = "tools/list" }, "airpilot_propose");
            Send(client, new { jsonrpc = "2.0", id = 4, method = "execute" }, "-32601");
            Send(client, "{", "-32700");
            Send(client, new string('x', 65537), "Message too large");
            using (var bridge = new Bridge(text => { messages.Enqueue(text); return text != "busy"; }))
            {
                Send(client, Call("高亮标题"), "\"isError\":false");
                Send(client, Call("busy"), "\"isError\":true");
                Send(client, Call("Highlight Notes"), "\"isError\":false");
                foreach (string invalid in new[] { "", "  ", "注\n入", "hide\u202e", "control\u0000char", new string('a', 1025) })
                    Send(client, Call(invalid), "\"isError\":true");
                Send(client, new { jsonrpc = "2.0", id = 5, method = "tools/call", @params = new {
                    name = "airpilot_propose", arguments = new { text = "extra", execute = true } } }, "\"isError\":true");
                client.StandardInput.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"tools/call\",\"params\":{\"name\":\"airpilot_propose\",\"arguments\":{\"text\":\"notify\"}}}");
                Send(client, new { jsonrpc = "2.0", id = 9, method = "ping" }, "\"id\":9");
                Check(messages.SequenceEqual(new[] { "高亮标题", "busy", "Highlight Notes" }), "Unexpected proposal");
            }
            Send(client, Call("closed"), "\"isError\":true");
            client.StandardInput.Close();
            Check(client.WaitForExit(3000) && client.ExitCode == 0, "Unexpected subprocess exit");
        }
        Console.WriteLine("PASS BridgeTests");
        return 0;
    }
}
