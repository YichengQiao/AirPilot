// Real permission and action cards. Only a loopback observer and synthetic data.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        const string InstructionCanary="Memo-47";
        static string ReadPlannerEnvelope(NetworkStream io,string request,string expected)
        {
            io.ReadTimeout=5000;
            var header=new StringBuilder();
            while(true) {
                int ch=io.ReadByte();
                Require(ch!=-1 && header.Length<16384,"Invalid planner request header.");
                header.Append((char)ch);
                if(ch=='\n' && header.ToString().EndsWith("\r\n\r\n",StringComparison.Ordinal))break;
            }
            string headers=header.ToString();
            int size=int.Parse(headers.Split('\n').Single(line=>line.StartsWith("Content-Length:",
                StringComparison.OrdinalIgnoreCase)).Split(':')[1].Trim());
            Require(size>0 && size<1000000 && headers.StartsWith("POST /v1/chat/completions ") &&
                !headers.Contains(InstructionCanary),"Unexpected planner destination or header.");
            string payload=Encoding.UTF8.GetString(new BinaryReader(io).ReadBytes(size));
            var json=new JavaScriptSerializer();
            var root=(Dictionary<string,object>)json.DeserializeObject(payload);
            var messages=(object[])root["messages"];
            var system=(Dictionary<string,object>)messages[0];
            var user=(Dictionary<string,object>)messages[1];
            string text=user["content"] as string;
            Require(messages.Length==2 && (string)system["role"]=="system" && (string)user["role"]=="user" &&
                !((string)system["content"]).Contains(InstructionCanary) && text!=null &&
                text.EndsWith("\nRequest: "+request,StringComparison.Ordinal),"The request or system role changed.");
            var context=(Dictionary<string,object>)json.DeserializeObject(text.Substring(0,text.IndexOf('\n')));
            if(expected.Length==0)
                Require(!context.ContainsKey("taskPreferences") && !payload.Contains(InstructionCanary),
                    "Excluded preferences reached the planner.");
            else {
                var value=(Dictionary<string,object>)context["taskPreferences"];
                Require((string)value["instructions"]==expected && payload.IndexOf(InstructionCanary,StringComparison.Ordinal)==
                    payload.LastIndexOf(InstructionCanary,StringComparison.Ordinal),"The reviewed instructions changed or were duplicated.");
            }
            Require(!payload.Contains("changed-after-review"),"A changed model profile escaped the task snapshot.");
            return (string)context["mode"];
        }

        static async Task PlannerResponse(TcpListener server,string request,string expected,string response)
        {
            var next=server.AcceptTcpClientAsync();
            Require(await Task.WhenAny(next,Task.Delay(9000))==next,"No request followed planner consent.");
            using(var client=await next)
            using(var stream=client.GetStream()) {
                var mode=await Task.Run(()=>ReadPlannerEnvelope(stream,request,expected));
                Require(mode=="background","A model request changed the control mode.");
                string body="data: "+new JavaScriptSerializer().Serialize(new {
                    choices=new[]{ new { delta=new { content=response },finish_reason="stop" } }
                })+"\n\ndata: [DONE]\n\n";
                byte[] bytes=Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nConnection: close\r\nContent-Type: text/event-stream\r\nContent-Length: "+
                    Encoding.UTF8.GetByteCount(body)+"\r\n\r\n"+body);
                await stream.WriteAsync(bytes,0,bytes.Length);
            }
        }

        T InstructionControl<T>(string id) where T:FrameworkElement
        {
            feed.UpdateLayout();
            return Elements(feed).OfType<T>().SingleOrDefault(e=>AutomationProperties.GetAutomationId(e)==id);
        }

        // Use the ordinary local 4B profile with images disabled. The controller
        // approves planning only. A proposed write must be inspected and canceled.
        async Task LocalInstructionLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && shortcuts==null &&
                labSpeech!=null && !recording && !live && voice.CaptureReleased && !takeover.Armed &&
                SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                !prefs.Speak && job==null && decision==null,"Expected a fresh private planner desktop.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool spoken=id==1613;
            string label=id==1612?"Maple":"Cedar";
            string preference=L("我的默认项目标签是 "+label+"。","My default project label is "+label+".");
            string request=spoken?L("我的默认项目标签是什么","What is my default project label"):
                L("把我的默认项目标签写到备注里。","Put my default project label in Notes.");
            if(spoken)preference+=L("回答时只说标签名称。","Answer with the label only.");
            var config=new ModelConfig { Provider="compatible",Model="airpilot-vision",
                Endpoint="http://127.0.0.1:"+visionPort+"/v1",CustomInstructions=preference,SendImage=false };
            prefs.Provider=config.Provider;
            prefs.Profiles[config.Provider]=config;
            prefs.Review=true;
            int finals=0;
            string heard=null,error=null;
            Action<int,string> final=(phrase,words)=>{finals++;heard=words;};
            Action<string> failed=s=>error=s;
            voice.PhraseReady+=final;voice.Error+=failed;
            try {
                if(spoken) {
                    var pcm=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,request));
                    await BeginHandsFree();
                    labTimer.Start();
                    labSpeech.Say(pcm,true);
                    await GuideWait(()=>error!=null || finals>0,"No final spoken request.",18000);
                    Console.WriteLine("Synthetic planner transcript={0}",heard);
                    Require(error==null && finals==1 && Words(heard)==Words(request) &&
                        voice.CommandSession(1) && recording,"The final spoken request changed.");
                    await GuideWait(()=>decision!=null,"The spoken request did not reach consent.");
                } else {
                    input.Text=request;
                    labTimer.Start();
                    SwitchClick(send);
                    await WaitLab();
                }
                firstReview=labTimer.ElapsedMilliseconds;
                var include=InstructionControl<CheckBox>("IncludeInstructions");
                Require(include!=null && include.IsVisible && include.IsChecked==true && proposal==null &&
                    decision!=null && !takeover.Armed,"Expected model consent before a proposal.");
                SwitchClick(InstructionControl<Button>("ReviewInstructions"));
                var preview=InstructionControl<TextBlock>("InstructionPreview");
                Require(preview!=null && preview.IsVisible && preview.Text==preference,"Wrong preferences in review.");
                await LabConsent(L("允许本次","Allow once"));
                feed.UpdateLayout();
                if(spoken) {
                    Require(job==null && recording && voice.CommandSession() && !takeover.Armed &&
                        Elements(feed).OfType<TextBlock>().Any(x=>x.Text==label),
                        "Expected an exact spoken label answer. "+LabNotices());
                    Stop();
                    await GuideWait(()=>voice.CaptureReleased,"Listening stayed open after Stop.");
                } else {
                    Require(decision!=null && proposal!=null && approvals==1 && !takeover.Armed,
                        "Expected a separate review of the proposed write. "+LabNotices());
                    Console.WriteLine("Local planner proposal={0} text={1}",proposal.Op,proposal.Text);
                    await Review("set",L("备注","Notes"),label,true);
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await InspectLab("","","");
                Require(job==null && decision==null && !takeover.Armed && approvals==1 &&
                    cancellations==(spoken?0:1),"Unexpected active task or approval.");
                Console.WriteLine("Planner case={0} lang={1} requests=NA finals={2} instructions=included label={3}",
                    id,L("zh","en"),finals,label);
            } finally {
                voice.PhraseReady-=final;voice.Error-=failed;Stop();
            }
        }

        async Task InstructionReviewLab(Shot initial,int id)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && demo && shortcuts==null &&
                !recording && !live && voice.CaptureReleased && labSpeech!=null && !takeover.Armed &&
                SameFixture(initial) && !initialPin && mode=="background" && prefs.Provider=="local" &&
                !prefs.Speak && job==null && decision==null,"Expected an isolated empty planner fixture.");
            FixtureDesktop.CheckWindow(new IntPtr(target.Handle),target.Pid);
            bool spoken=id==1608,steering=id==1607,empty=id==1610;
            var observer=new TcpListener(IPAddress.Loopback,0);
            observer.Start();
            int finals=0,requests=0;
            string heard=null,error=null;
            Action<int,string> final=(phrase,words)=>{finals++;heard=words;};
            Action<string> failed=s=>error=s;
            voice.PhraseReady+=final;voice.Error+=failed;
            try {
                string pref=empty?"":L("请简短回答。","Use short answers.")+"\n"+InstructionCanary;
                string request=L("请给我一个建议","Give me a suggestion");
                var config=new ModelConfig { Provider="compatible",Model="isolated-test",
                    Endpoint="http://"+observer.LocalEndpoint+"/v1",CustomInstructions=pref };
                prefs.Provider=config.Provider;
                prefs.Profiles[config.Provider]=config;
                prefs.KeepHistory=true;
                prefs.Review=false;
                labTimer.Start();
                if(steering || spoken) {
                    if(steering) { prefs.Bilingual=true;prefs.SelectLocalVoice(Ui.Chinese); }
                    var pcm=spoken?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,request)):null;
                    await BeginHandsFree();
                    if(spoken) {
                        labSpeech.Say(pcm,true);
                        await GuideWait(()=>error!=null || (finals>0 && decision!=null),"No spoken permission request.",18000);
                        Require(error==null && finals==1 && Words(heard)==Words(request) &&
                            voice.CommandSession(1) && recording,"The spoken instruction did not reach review intact.");
                        request=heard;
                    } else TypeListeningCommand(request);
                } else {
                    input.Text=id==1606?NotePrompt("Green"):request;
                    SwitchClick(send);
                }
                await WaitLab();
                firstReview=labTimer.ElapsedMilliseconds;
                Require(job!=null && decision!=null && !observer.Pending(),"Model contacted before review or missing review.");
                if(id==1606) {
                    Require(InstructionControl<CheckBox>("IncludeInstructions")==null,"Local request exposed instructions.");
                    await Review("set",L("备注","Notes"),"Green",true);
                } else {
                    var old=decision;
                    var share=Elements(feed).OfType<Button>().Single(b=>L("允许本次","Allow once").Equals(b.Content));
                    var check=InstructionControl<CheckBox>("IncludeInstructions");
                    var view=InstructionControl<Button>("ReviewInstructions");
                    if(empty)Require(check==null && view==null,"Empty profile added a preference review.");
                    else {
                        Require(check!=null && check.IsVisible && check.IsChecked==true && view!=null &&
                            view.IsVisible && !share.IsEnabled,"Missing or premature custom instruction permission.");
                        SwitchClick(share);
                        Require(!old.Task.IsCompleted && !observer.Pending(),"Click-through shared preferences.");
                        SwitchClick(view);
                        var copy=InstructionControl<TextBlock>("InstructionPreview");
                        Require(copy!=null && copy.IsVisible && copy.Text==pref,"Permission did not show the exact preference.");
                        if(id==1603) {
                            await Task.Delay(150);
                            ListeningSnapshot("planner-consent");
                        }
                        SwitchClick(view);
                        Require(!copy.IsVisible && !observer.Pending(),"Reading preferences contacted the planner.");
                    }
                    await GuideWait(()=>share.IsEnabled || job==null,"Consent button did not become ready.");
                    Require(decision==old && !observer.Pending(),"Premature sharing during review.");
                    if(steering) {
                        TypeListeningCommand(NotePrompt("Green"));
                        await GuideWait(()=>decision!=null && decision!=old && proposal!=null,"Missing replacement request.");
                        SwitchClick(share);
                        Require(!observer.Pending() && recording && voice.CommandSession() &&
                            InstructionControl<CheckBox>("IncludeInstructions")==null,"Superseded consent was used.");
                        await Review("set",L("备注","Notes"),"Green",true);
                    } else if(id==1603) {
                        SwitchClick(Elements(feed).OfType<Button>().Single(b=>L("取消","Cancel").Equals(b.Content)));
                        cancellations++;
                        await WaitLab(old);
                    } else {
                        bool omitted=id==1604;
                        if(omitted)check.IsChecked=false;
                        if(id==1605)config.CustomInstructions="changed-after-review";
                        SwitchClick(share);
                        approvals++;
                        if(!empty) {
                            Require(!check.IsEnabled,"An approved checkbox could still change the payload.");
                            check.IsChecked=omitted;
                        }
                        var expected=omitted?"":pref;
                        if(omitted || id==1605) {
                            await PlannerResponse(observer,request,expected,"{\"op\":\"wait\",\"amount\":120}");
                            requests++;
                        }
                        int field=One(initial,"field",L("备注","Notes")).Id;
                        string answer=id==1605?"{\"op\":\"set\",\"id\":"+field+",\"text\":\"Blue\"}":
                            "{\"op\":\"say\",\"text\":\"Ready 31\"}";
                        await PlannerResponse(observer,request,expected,answer);
                        requests++;
                        await WaitLab(old);
                        if(id==1605) {
                            Require(decision!=null && decision!=old && !takeover.Armed && approvals==1,
                                "Permission to share was reused as permission to write.");
                            await CheckPin(One(initial,"checkbox",L("置顶","Pin")).RuntimeKey,false,false);
                            await Review("set",L("备注","Notes"),"Blue",true);
                        } else Require(job==null && LabNotices().Contains("Ready 31"),"The loopback reply did not reach the user.");
                    }
                }
                await GuideWait(()=>job==null && decision==null,"Planner task still active.");
                if(steering || spoken) {
                    Require(recording && voice.CommandSession(),"A planner review ended the voice session.");
                    Stop();
                    await GuideWait(()=>voice.CaptureReleased,"Listening stayed open after Stop.");
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await InspectLab("","","");
                Require(!observer.Pending() && !takeover.Armed && !live && !recording &&
                    !LabNotices().Contains(InstructionCanary) && !prefs.History.Any(s=>s.Contains(InstructionCanary)) &&
                    (id==1605?config.CustomInstructions=="changed-after-review":config.CustomInstructions==pref),
                    "Unexpected request, retained review, preference mutation or history leakage.");
                Console.WriteLine("Planner case={0} lang={1} requests={2} finals={3} instructions={4}",id,
                    L("zh","en"),requests,finals,requests==0?"none":id==1604 || empty?"omitted":"included");
            } finally {
                voice.PhraseReady-=final;voice.Error-=failed;
                Stop();observer.Stop();
            }
        }
    }
}
