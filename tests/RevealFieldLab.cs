// Isolated Edge only. The independent observer never scrolls or focuses
// the page. Only the explicit conflict cases simulate an unrelated edit.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        static string DeliveryName { get { return L("送货备注","Delivery notes"); } }
        string deliveryKey;

        // Inspect the real UIA container and its direct children, independently
        // of the production search, its cached snapshot and its provider.
        static string DeliveryProbe(Target t,bool duplicate,string key=null,string expected=null,bool change=false,Action<Action> prepare=null,bool grouped=false)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && Desktop.Current(t),"Expected the dedicated Edge process.");
            FixtureDesktop.CheckWindow(new IntPtr(t.Handle),t.Pid);
            var root=AutomationElement.FromHandle(new IntPtr(t.Handle));
            Require(root.Current.ProcessId==t.Pid,"Wrong Edge window.");
            var list=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"rows"));
            Require(list!=null && list.Current.ProcessId==t.Pid && !list.Current.IsPassword && !list.Current.IsOffscreen &&
                list.Current.Name==L("项目列表","Item list"),"Missing the fixture list.");
            var scroll=((ScrollPattern)list.GetCurrentPattern(ScrollPattern.Pattern)).Current;
            bool shown=expected!=null;
            Require(scroll.VerticallyScrollable && (shown?scroll.VerticalScrollPercent>0:scroll.VerticalScrollPercent==0),
                "Unexpected list position.");
            AutomationElement parent=list;
            if(grouped) {
                parent=list.FindFirst(TreeScope.Children,new PropertyCondition(AutomationElement.AutomationIdProperty,"delivery-group"));
                GroupMember(parent,t,"delivery-group",L("送货安排","Delivery options"),ControlType.Group);
                Require(parent.Current.IsOffscreen!=shown,"Unexpected practice group visibility.");
            }
            var fields=parent.FindAll(TreeScope.Children,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
            Require(fields.Count==(duplicate?2:1),"Incorrect number of delivery fields.");
            for(int i=0;i<fields.Count;i++) {
                var c=fields[i].Current;
                Require(c.ProcessId==t.Pid && !c.IsPassword && c.IsEnabled && c.IsOffscreen!=shown &&
                    c.AutomationId==(i==0?"delivery":"delivery-copy") && c.Name==DeliveryName,
                    "Wrong field identity, name or visibility.");
            }
            var field=fields[0];
            string actual=string.Join(",",field.GetRuntimeId());
            Require(actual.Length!=0 && (key==null || key==actual),"The delivery field was replaced.");
            if(shown) {
                var value=(ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern);
                Require(!duplicate && key!=null && list.Current.BoundingRectangle.Contains(field.Current.BoundingRectangle) &&
                    !value.Current.IsReadOnly && value.Current.Value==expected,"Wrong field position or value.");
                if(change || prepare!=null) {
                    // The synthetic speech case uses a dedicated page action so
                    // the editor's own SetValue completion cannot block the probe.
                    var external=prepare==null?null:root.FindFirst(TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.AutomationIdProperty,"change-delivery"));
                    if(prepare!=null)Require(external!=null && external.Current.ProcessId==t.Pid &&
                        external.Current.Name=="Change delivery text" && external.Current.IsEnabled &&
                        !external.Current.IsOffscreen,"Missing isolated change button.");
                    if(prepare!=null) {
                        // UIA Invoke itself may take two seconds on a private
                        // desktop. Arm before speech and observe the timed DOM
                        // change after onset. The original value must still be
                        // independently visible when the recognizer starts.
                        ((InvokePattern)external.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
                        for(int i=0;i<50 && external.Current.Name!="Edit scheduled";i++)Thread.Sleep(10);
                        Require(external.Current.Name=="Edit scheduled" && value.Current.Value=="",
                            "Could not arm the independent page edit.");
                    }
                    Action edit=()=>{
                        FixtureDesktop.CheckWindow(new IntPtr(t.Handle),t.Pid);
                        Require(expected=="" && Desktop.Current(t) && !field.Current.IsPassword && !field.Current.IsOffscreen &&
                            field.Current.ProcessId==t.Pid && field.Current.Name==DeliveryName && field.Current.AutomationId=="delivery" &&
                            string.Join(",",field.GetRuntimeId())==key,"Fixture edit lost its target.");
                        if(external==null) {
                            Require(value.Current.Value=="","Expected an empty field before the independent edit.");
                            value.SetValue("User text");
                        }
                        // Edge applies the edit asynchronously. Read back, never resend.
                        for(int attempt=0;attempt<80 && value.Current.Value!="User text";attempt++)Thread.Sleep(15);
                        Require(value.Current.Value=="User text" && !field.Current.IsOffscreen &&
                            string.Join(",",field.GetRuntimeId())==key,"Independent edit failed read-back.");
                    };
                    if(prepare==null)edit();else prepare(edit);
                }
            }
            return actual;
        }

        async Task CheckDeliveryStart(Shot initial,int id)
        {
            Require(id>=538 && id<=549 && Preferences.Isolated && demo && FixtureDesktop.PrivateWorker &&
                shortcuts==null && !takeover.Armed && prefs.Provider=="local" && SameFixture(initial) &&
                new Uri(labUrl).Query.TrimStart('?').Split('&').Contains("reveal="+id) &&
                Desktop.CompleteControlTree(initial) && !initial.Nodes.Any(n=>n.Name==DeliveryName) &&
                approvals==0 && cancellations==0 && job==null && decision==null && tracking==null,
                "Expected an untouched, isolated long form.");
            InspectSnapshot(initial,"","","");
            deliveryKey=await Task.Run(()=>DeliveryProbe(initial.Target,id==541));
        }

        async Task<Shot> CheckDeliveryValue(string value,string suffix)
        {
            var scene=await InspectLab("",""," scrolled"+suffix);
            var field=One(scene,"field",DeliveryName);
            Require(Desktop.CompleteControlTree(scene) && field.RuntimeKey==deliveryKey && field.Editable && field.Enabled &&
                !field.ValueClipped && field.Value==value && !string.IsNullOrEmpty(field.ValueHash),
                "The revealed field did not match the original control.");
            await Task.Run(()=>DeliveryProbe(scene.Target,false,deliveryKey,value));
            return scene;
        }

        async Task<Shot> CheckDeliveryGuide()
        {
            Require(job==null && decision==null && approvals==1 && cancellations==0 && !takeover.Armed,
                "Scrolling must end before any edit is proposed.");
            var scene=await CheckDeliveryValue("","");
            await VerifyGuide(scene,One(scene,"field",DeliveryName));
            return scene;
        }

        async Task ChangeDelivery(Shot scene)
        {
            Require(demo && SameFixture(scene) && One(scene,"field",DeliveryName).RuntimeKey==deliveryKey,
                "The independent change needs the original fixture.");
            await Task.Run(()=>DeliveryProbe(scene.Target,false,deliveryKey,"",true));
            await CheckDeliveryValue("User text"," delivery");
        }

        async Task RevealBoundaryLab(Shot initial,int id)
        {
            Require((id==546 || id==547 || id==549) && mode=="background" &&
                !recording && !live && !takeover.Armed,"Expected a fresh isolated list.");
            await CheckDeliveryStart(initial,id);
            string request=L("请滚动到送货备注输入框","Please scroll to the Delivery notes field");
            await SendLab(request);
            Require(job!=null && decision!=null && proposal!=null && proposal.Op=="reveal" &&
                proposal.Text==DeliveryName && SameFixture(reviewing) && tracking==null &&
                !reviewing.Nodes.Any(n=>n.Name==DeliveryName),"No scroll-only review / "+LabNotices());
            firstReview=labTimer.ElapsedMilliseconds;
            var old=SteeringApproval();
            if(id==549) {
                await Review("reveal",DeliveryName,DeliveryName);
                var visible=await CheckDeliveryGuide();
                await ChangeDelivery(visible);
                await SendLab(L("在列表中找到「送货备注」","Find the field “Delivery notes” in the list"));
                var current=await CheckDeliveryValue("User text"," delivery");
                await VerifyGuide(current,One(current,"field",DeliveryName));
                Require(approvals==1 && tracking.Anchor.Unchanged(current,One(current,"field",DeliveryName)) &&
                    !tracking.Stale,"The already visible field lost its current value.");
                SwitchClick(old);
                Require(approvals==1 && job==null && decision==null,"Old consent scrolled again.");
                await CheckDeliveryValue("User text"," delivery");
                Stop();
            } else {
                System.Windows.Window cover=null;
                var origin=reviewing;
                int samples=Volatile.Read(ref Desktop.PanelOcclusions);
                try {
                    if(id==546)await SwitchSafetyTab(origin,true,"");
                    else cover=CoverChoice(origin,One(origin,"button",L("项目 1","Item 1")));
                    await Review("reveal",DeliveryName,DeliveryName);
                    Require(job==null && decision==null && tracking==null && overlay==null && previous==null &&
                        approvals==1 && LabNotices().Contains(L("无法核实滚动位置","Cannot verify the list position")),
                        "The old scroll was not rejected / "+LabNotices());
                    if(id==547)Require(Volatile.Read(ref Desktop.PanelOcclusions)>samples,
                        "The native scroll did not encounter the covering window.");
                } finally { if(cover!=null)cover.Close(); }
                SwitchClick(old);
                await Task.Delay(500);
                if(id==546) {
                    var other=await SafetyPage(target,OtherLabUrl,"");
                    await Task.Run(()=>DeliveryProbe(other.Target,false));
                    await SwitchSafetyTab(other,false,"");
                }
                await InspectLab("","","");
                await Task.Run(()=>DeliveryProbe(target,false,deliveryKey));
                Require(job==null && decision==null && tracking==null && approvals==1 && !takeover.Armed,
                    "A lost approval revived on the original list.");
            }
            elapsed=labTimer.ElapsedMilliseconds;
        }

        async Task RevealGrammarLab(Shot initial)
        {
            Require(FixtureDesktop.PrivateWorker && demo && !recording && !live &&
                mode=="background" && SameFixture(initial),"Expected a private local fixture.");
            string name;
            foreach(var invalid in new[] { "滚动列表，找到送货备注然后填写口令","滚动列表，找到验证码",
                    "滚动列表，找到送货备注\n提交","滚动列表，找到送货备\u200B注","滚动列表，找到",
                    "Scroll the list to Delivery notes then submit","Scroll the list to Password",
                    "Scroll the list to #20","Scroll the list to Delivery notes and click Save",
                    "Scroll the list to \"Delivery notes","Scroll to the Delete field" }) {
                Require(FieldSearchRequest(invalid,out name) && name==null,"Unsafe or incomplete field lookup was accepted.");
                await SendLab(invalid);
                Require(job==null && decision==null && tracking==null && !takeover.Armed &&
                    LabNotices().Contains(L("请只指定列表","Name a single text field")),
                    "Incomplete field lookup left the local refusal path / "+LabNotices());
            }
            foreach(var ordinary in new[] { "滚动列表，找到并点击项目 24","Scroll the list and click Item 24",
                    "Fill Notes with Scroll the list to Delivery notes","语音滚动项目列表","Voice scroll Item list" })
                Require(!FieldSearchRequest(ordinary,out name),"A list action was misrouted.");
            await InspectLab("","","");
            Require(approvals==0 && cancellations==0,"An incomplete search needed approval.");
            elapsed=labTimer.ElapsedMilliseconds;
        }

        async Task RevealFieldLab(Shot initial,int id)
        {
            Require(id>=538 && id<=543 && mode=="background" && !recording && !live,"Expected a typed background request.");
            await CheckDeliveryStart(initial,id);
            string request=L("滚动列表，找到送货备注","Scroll the list to Delivery notes");
            string reply=L("在这里填入 Blue","Fill this with Blue");
            if(id==538) {
                Welcome();
                var example=Elements(feed).OfType<System.Windows.Controls.Button>().Single(b=>b.ToolTip as string==request);
                SwitchClick(example);
                Require(input.Text==request && input.SelectedText==DeliveryName && decision==null && job==null,
                    "Field example failed to select just the replaceable name.");
            }
            if(id==540)SelectMode("preview");
            await SendLab(request);
            if(id==540 || id==541) {
                Require(mode==(id==540?"preview":"background") && job==null && decision==null &&
                    LabNotices().Contains(id==540?L("未滚动或填写","No scroll or edit"):L("找不到唯一","Cannot locate one")),
                    "Missing preview or duplicate-field refusal / "+LabNotices());
            } else {
                Require(job!=null && decision!=null && proposal!=null && proposal.Op=="reveal" && proposal.Text==DeliveryName &&
                    SameFixture(reviewing) && !decision.Task.IsCompleted && tracking==null && approvals==0,
                    "Expected an independent scroll-only approval / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                var consent=decision;
                await InspectLab("","","");
                await Task.Run(()=>DeliveryProbe(initial.Target,false,deliveryKey));
                await Review("reveal",DeliveryName,DeliveryName,id==539);
                Require(consent.Task.IsCompleted && consent.Task.Result==(id!=539) && job==null && decision==null,
                    "Unexpected result or extra approval after the scroll decision.");
            }
            if(id>=539 && id<=541) {
                await Task.Delay(600);
                Require(job==null && decision==null && tracking==null && overlay==null && approvals==0 &&
                    cancellations==(id==539?1:0) && !takeover.Armed,"An unapproved search created a follow-up.");
                await InspectLab("","","");
                await Task.Run(()=>DeliveryProbe(initial.Target,id==541,deliveryKey));
            } else {
                var shown=await CheckDeliveryGuide();
                var guide=tracking;
                var mark=overlay;
                if(id==538) {
                    await SendLab(reply);
                    Require(decision!=null && !decision.Task.IsCompleted && tracking==null && approvals==1 &&
                        proposalAnchor==guide.Anchor && Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey,
                        "The edit lost the original guide or did not need independent approval.");
                    await CheckDeliveryValue("","");
                    await Review("set",DeliveryName,"Blue");
                    Require(approvals==2 && previous!=null && previous.RuntimeKey==deliveryKey && previous.Text=="Blue" &&
                        LabNotices().Contains(L("已读回并核对文字","Text verified")),"Missing confirmed delivery edit.");
                } else {
                    if(id==542) {
                        await ChangeDelivery(shown);
                        await GuideWait(()=>guide.Stale,"The guide did not invalidate the changed field.");
                    } else {
                        int before=Volatile.Read(ref Desktop.PanelOcclusions);
                        var cover=CoverChoice(shown,One(shown,"field",DeliveryName));
                        try {
                            await GuideWait(()=>tracking==null && overlay==null,"The covered field was still marked.",7000);
                            Require(!mark.IsVisible && Volatile.Read(ref Desktop.PanelOcclusions)>before,
                                "No observed occlusion before guide retirement.");
                        } finally { cover.Close(); }
                        await Task.Delay(600);
                        Require(CurrentGuide()==null && overlay==null,"Removing the cover revived the guide.");
                    }
                    await SendLab(reply);
                    Require(job==null && decision==null && previous==null && tracking==null && approvals==1 &&
                        (LabNotices().Contains(L("请先高亮","Highlight one control")) ||
                         LabNotices().Contains(L("标注目标不再匹配","The highlighted target changed"))),
                        "The stale guide still authorized an edit / "+LabNotices());
                }
                await Task.Delay(650);
                await CheckDeliveryValue(id==538?"Blue":id==542?"User text":"",id==543?"":" delivery");
                Require(job==null && decision==null && !takeover.Armed && !recording && cancellations==0 &&
                    approvals==(id==538?2:1),"Unexpected extra action or review.");
            }
            elapsed=labTimer.ElapsedMilliseconds;
            Console.WriteLine("Reveal field case={0} lang={1} approvals={2} cancellations={3} events=[{4}]",
                id,L("zh","en"),approvals,cancellations,events);
        }
    }
}
