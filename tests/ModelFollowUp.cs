using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        // Local model fixture. Each request must still go through the desktop
        // consent flow and the real streaming parser and executor.
        static string AnswerTurn(TcpListener listener,object proposal)
        {
            if (!listener.Pending()) throw new Exception("Missing planner request");
            using (var client=listener.AcceptTcpClient())
            using (var stream=client.GetStream())
            {
                stream.ReadTimeout=3500;
                var headers=new StringBuilder();
                while(true)
                {
                    int b=stream.ReadByte();
                    if (b<0 || headers.Length>16384) throw new Exception("Malformed headers");
                    headers.Append((char)b);
                    int n=headers.Length;
                    if (n>=4 && headers[n-4]=='\r' && headers[n-3]=='\n' &&
                        headers[n-2]=='\r' && headers[n-1]=='\n') break;
                }
                int length=int.Parse(headers.ToString().Split('\n').Single(line=>
                    line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase)).Split(':')[1]);
                if (length<1 || length>262144) throw new Exception("Unexpected content length");
                string body=Encoding.UTF8.GetString(new BinaryReader(stream).ReadBytes(length));
                var json=new JavaScriptSerializer();
                string content=json.Serialize(proposal);
                string data="data: "+json.Serialize(new {choices=new[]{new {delta=new {content},finish_reason="stop"}}})+
                    "\n\ndata: [DONE]\n\n";
                byte[] bytes=Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/event-stream\r\n"+
                    "Content-Length: "+Encoding.UTF8.GetByteCount(data)+"\r\nConnection: close\r\n\r\n"+data);
                stream.Write(bytes,0,bytes.Length);
                return body;
            }
        }

        async Task ExerciseModelFollowUp()
        {
            var server=new TcpListener(IPAddress.Loopback,0);
            var old=prefs;
            server.Start();
            try {
                prefs=prefs.SettingsDraft();
                var config=Planner.Defaults("compatible");
                config.Endpoint="http://127.0.0.1:"+((IPEndPoint)server.LocalEndpoint).Port+"/v1";
                prefs.Provider="compatible";
                prefs.Profiles["compatible"]=config;
                var shot=await Snapshot(target,false,CancellationToken.None);
                var save=Local.Find(shot,L("保存","Save"),false);
                var click=new {op="click",id=save.Id};
                for(int pass=0;pass<2;pass++)
                {
                    await SendExample(L("请帮我完成这份练习并检查处理结果","Complete this practice exercise and report the result"));
                    Check(decision!=null && !server.Pending(),"No model contact before sharing consent");
                    ChooseAnswer(L("允许本次","Allow once"));
                    await Until(server.Pending);
                    string initial=await Task.Run(()=>AnswerTurn(server,click));
                    Check(!initial.Contains("base64,"),"Control-only consent");
                    await Until(()=>decision!=null || job==null);
                    await NextApproval();
                    var observed=await Snapshot(target,false,CancellationToken.None);
                    Check(observed.Nodes.Any(n=>n.Name.Contains("·  "+(2+pass))) && !server.Pending(),
                        "One click and no model contact while awaiting outcome");
                    if(pass==0)
                    {
                        ChooseAnswer(L("取消","Cancel"));
                        await Until(()=>job==null);
                        Check(!server.Pending(),"Declining outcome review ended the planner");
                        continue;
                    }
                    ChooseAnswer(L("已核对，继续","Verified, continue"));
                    await Until(server.Pending);
                    // An adversarial repeat of the same click must stop without a
                    // second approval prompt or click.
                    string fresh=await Task.Run(()=>AnswerTurn(server,click));
                    Check(fresh.Contains("user confirmed") && fresh.Contains("·  3"),
                        "New observation and confirmation sent to planner");
                    await Until(()=>job==null);
                    var result=await Snapshot(target,false,CancellationToken.None);
                    Check(decision==null && !server.Pending() && result.Nodes.Any(n=>n.Name.Contains("·  3")),
                        "Repeated model action stopped before a duplicate save");
                }
            } finally { prefs=old;server.Stop(); }
        }
    }
}
