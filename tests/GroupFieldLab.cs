// Dedicated Edge fixture. Observe the actual UIA parent chain independently
// of the production search. Only a fully revealed field may be read.
using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        sealed class GroupProof
        {
            internal string Field,Group,Section,List,Outer;
            internal double Position;
            internal System.Windows.Rect FieldBox,ListBox;
        }

        int groupedCase;
        bool groupChanged;
        string groupSurface;
        GroupProof groupStart,groupShown;

        static string GroupMember(AutomationElement item,Target t,string id,string name,ControlType kind=null)
        {
            Require(item!=null && item.Current.ProcessId==t.Pid && !item.Current.IsPassword &&
                item.Current.AutomationId==id && item.Current.Name==name && item.Current.IsEnabled &&
                (kind==null || item.Current.ControlType==kind),"Unexpected grouped fixture member: "+id);
            string key=string.Join(",",item.GetRuntimeId());
            Require(key.Length>0,"Missing grouped control identity.");
            return key;
        }

        static AutomationElement GroupRoot(Target t)
        {
            Require(FixtureDesktop.PrivateWorker && Preferences.Isolated && Desktop.Current(t),"Expected private Edge.");
            FixtureDesktop.CheckWindow(new IntPtr(t.Handle),t.Pid);
            Desktop.CheckCopySource(t);
            var root=AutomationElement.FromHandle(new IntPtr(t.Handle));
            Require(root.Current.ProcessId==t.Pid,"Unexpected grouped fixture window.");
            return root;
        }

        static GroupProof GroupProbe(Target t,int id,bool changed,string expected)
        {
            var root=GroupRoot(t);
            var rows=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"rows"));
            var p=new GroupProof();
            p.List=GroupMember(rows,t,"rows",L("项目列表","Item list"));
            p.ListBox=rows.Current.BoundingRectangle;
            var scroll=((ScrollPattern)rows.GetCurrentPattern(ScrollPattern.Pattern)).Current;
            p.Position=scroll.VerticalScrollPercent;
            bool shown=expected!=null;
            Require(!rows.Current.IsOffscreen && scroll.VerticallyScrollable &&
                (shown && id!=555?p.Position>0 && p.Position<=100:p.Position==0),"Unexpected inner list position.");
            var walker=TreeWalker.ControlViewWalker;
            if(id==559 || id==563 || id==564) {
                var outer=walker.GetParent(rows);
                p.Outer=GroupMember(outer,t,"outer-rows",changed?L("配送历史","Delivery history"):L("配送清单","Delivery list"));
                var other=((ScrollPattern)outer.GetCurrentPattern(ScrollPattern.Pattern)).Current;
                var box=outer.Current.BoundingRectangle;
                Require(!outer.Current.IsOffscreen && other.VerticallyScrollable && other.VerticalScrollPercent==0 &&
                    (id==563?box.Bottom<p.ListBox.Bottom && box.Bottom>p.ListBox.Top:box.Contains(p.ListBox)),
                    "Unexpected outer position or inner viewport clipping.");
            }
            var edits=rows.FindAll(TreeScope.Descendants,new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit));
            Require(edits.Count==(id==556?2:1),"Wrong number of grouped delivery fields.");
            for(int i=0;i<edits.Count;i++) {
                var edit=edits[i];
                string fieldId=i==0?"delivery":"delivery-copy";
                string key=GroupMember(edit,t,fieldId,DeliveryName,ControlType.Edit);
                Require(edit.Current.IsOffscreen!=shown,"Wrong grouped edit visibility.");
                var inner=walker.GetParent(edit);
                bool renamed=changed && id!=558 && id!=564;
                string owner=GroupMember(inner,t,fieldId+"-group",renamed?L("配送时段","Delivery schedule"):
                    L("送货安排","Delivery options"),ControlType.Group);
                var parent=walker.GetParent(inner);
                string section=null;
                if(id!=553 && !(id==558 && changed)) {
                    section=GroupMember(parent,t,fieldId+"-section",L("配送信息","Shipping details"),ControlType.Group);
                    parent=walker.GetParent(parent);
                }
                Require(GroupMember(parent,t,"rows",L("项目列表","Item list"))==p.List,
                    "Group not attached directly to the intended scroll container.");
                if(i!=0) {
                    Require(key!=p.Field && owner!=p.Group && section!=p.Section,"Duplicate must be in a separate group.");
                    continue;
                }
                p.Field=key;p.Group=owner;p.Section=section;p.FieldBox=edit.Current.BoundingRectangle;
                if(!shown)continue;
                Require(!p.FieldBox.IsEmpty && p.ListBox.Contains(p.FieldBox) && !inner.Current.IsOffscreen &&
                    !edit.Current.IsOffscreen && !edit.Current.IsPassword,"The revealed field is clipped.");
                var value=(ValuePattern)edit.GetCurrentPattern(ValuePattern.Pattern);
                Require(!value.Current.IsReadOnly && value.Current.Value==expected,"The grouped field value differs.");
            }
            return p;
        }

        async Task CheckGroupStart(Shot initial,int id)
        {
            Require(id>=553 && id<=564 && Preferences.Isolated && FixtureDesktop.PrivateWorker && demo &&
                shortcuts==null && mode=="background" && !takeover.Armed && prefs.Provider=="local" &&
                job==null && decision==null && tracking==null && approvals==0 && cancellations==0 &&
                SameFixture(initial) && Desktop.CompleteControlTree(initial) && !string.IsNullOrEmpty(initial.Surface) &&
                labUrl.Split('&').Contains("reveal="+id),"Expected a fresh grouped field fixture.");
            InspectSnapshot(initial,"","","");
            groupedCase=id;groupChanged=false;groupSurface=initial.Surface;
            groupStart=await Task.Run(()=>GroupProbe(initial.Target,id,false,id==555?"":null));
            deliveryKey=groupStart.Field;
            groupShown=id==555?groupStart:null;
            Require(id==555?One(initial,"field",DeliveryName).RuntimeKey==deliveryKey:
                !initial.Nodes.Any(n=>n.Role=="field" && n.Name==DeliveryName),"Wrong initial grouped field visibility.");
        }

        Task<Shot> CheckGroupHidden() { return CheckGroupValue(null,""); }

        async Task<Shot> CheckGroupValue(string value,string log=" scrolled delivery")
        {
            var page=await InspectLab("","",log);
            Require(page.Surface==groupSurface && Desktop.CompleteControlTree(page),"The grouped form changed page.");
            var p=await Task.Run(()=>GroupProbe(page.Target,groupedCase,groupChanged,value));
            Require(p.Field==deliveryKey && p.Group==groupStart.Group && p.List==groupStart.List &&
                p.Outer==groupStart.Outer && p.ListBox==groupStart.ListBox &&
                (groupedCase==558 && groupChanged?p.Section==null && groupStart.Section!=null:p.Section==groupStart.Section),
                "The field, scroll area or original parent identities changed.");
            if(value==null) {
                Require(p.FieldBox==groupStart.FieldBox && !page.Nodes.Any(n=>n.Role=="field" && n.Name==DeliveryName),
                    "A hidden field moved or became visible.");
            } else {
                var n=One(page,"field",DeliveryName);
                Require(n.RuntimeKey==deliveryKey && n.Enabled && n.Editable && !n.ValueClipped && n.ValueHash!=null &&
                    n.Value==value,"Wrong grouped field on the latest page.");
                if(groupShown==null)groupShown=p;
                Require(p.Position==groupShown.Position && p.FieldBox==groupShown.FieldBox,
                    "The grouped edit moved after it was revealed.");
            }
            return page;
        }

        async Task<Shot> CheckGroupGuide()
        {
            bool visible=groupedCase==555;
            Require(job==null && decision==null && !takeover.Armed && approvals==(visible?0:1) && cancellations==0,
                "Locating the grouped field did more than reveal it.");
            var shown=await CheckGroupValue("",visible?"":" scrolled");
            await VerifyGuide(shown,One(shown,"field",DeliveryName));
            return shown;
        }

        // The only fixture mutation is a real Invoke on the isolated page's
        // change button. For pending reviews even the event text stays fixed.
        async Task RenameDeliveryGroup(Shot shown,string expected="")
        {
            int id=groupedCase;
            Require((id==557 || id==558 || id==561 || id==562 || id==564) && !groupChanged && demo &&
                SameFixture(shown) && shown.Surface==groupSurface && (expected=="" || (id==562 && expected=="Blue")),
                "No authorized group mutation in this fixture.");
            // A post-send barrier may already have observed the real write.
            // Compare against that state, never the earlier empty form.
            if(expected!="")shown=await CheckGroupValue(expected);
            await Task.Run(()=>{
                var root=GroupRoot(shown.Target);
                var action=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"change-group"));
                GroupMember(action,shown.Target,"change-group","Change delivery group",ControlType.Button);
                Require(!action.Current.IsOffscreen,"Missing the independent change action.");
                ((InvokePattern)action.GetCurrentPattern(InvokePattern.Pattern)).Invoke();
            });
            await Task.Delay(200);
            groupChanged=true;
            var changed=id==561 || id==562?await CheckGroupValue(expected,
                id==561?" scrolled changed":expected==""?" scrolled":" scrolled delivery"):
                await CheckGroupHidden();
            if(id!=561)Require(Desktop.ChoiceStamp(changed)==Desktop.ChoiceStamp(shown),
                "An unrelated visible form change invalidated the test.");
        }

        // Simulate an external edit and restore without using the product
        // writer. Verify the exact isolated control and its value both times.
        async Task ExternalGroupEdit(string before,string after,string log)
        {
            var page=await CheckGroupValue(before,log);
            await Task.Run(()=>{
                var root=GroupRoot(page.Target);
                var field=root.FindFirst(TreeScope.Descendants,new PropertyCondition(AutomationElement.AutomationIdProperty,"delivery"));
                Require(GroupMember(field,page.Target,"delivery",DeliveryName,ControlType.Edit)==deliveryKey &&
                    !field.Current.IsOffscreen && field.Current.BoundingRectangle==groupShown.FieldBox,
                    "Changed or hidden fixture field.");
                var pattern=(ValuePattern)field.GetCurrentPattern(ValuePattern.Pattern);
                Require(!pattern.Current.IsReadOnly && pattern.Current.Value==before,"Unexpected external edit baseline.");
                pattern.SetValue(after);
            });
            await Task.Delay(200);
            await CheckGroupValue(after,log+" delivery");
        }

        async Task GroupFieldLab(Shot initial,int id)
        {
            bool correction=id==567 || id==568 || id==571;
            Require((id>=553 && id<=559 || id>=562 && id<=564 || correction) && !recording && !live && Desktop.FieldEditProbe==null,
                "Expected the private, typed grouped field cases.");
            await CheckGroupStart(initial,correction?562:id);
            var trace=new ConcurrentQueue<string>();
            Desktop.FieldEditProbe=trace.Enqueue;
            try {
                await SendLab(L("滚动列表，找到送货备注","Scroll the list to Delivery notes"));
                bool reject=id==556 || id==563,changed=id==557 || id==558 || id==564;
                var scroll=decision;
                System.Windows.Controls.Button old=null;
                if(reject) {
                    Require(job==null && decision==null && approvals==0 && tracking==null && overlay==null &&
                        LabNotices().Contains(L("找不到唯一","Cannot locate one")),"An ambiguous or clipped region was offered.");
                } else if(id!=555) {
                    Require(job!=null && scroll!=null && !scroll.Task.IsCompleted && SameFixture(reviewing) &&
                        proposal!=null && proposal.Op=="reveal" && proposal.Text==DeliveryName && tracking==null &&
                        GroupButton()==null && approvals==0,"No independent grouped scroll approval / "+LabNotices());
                    firstReview=labTimer.ElapsedMilliseconds;
                    old=SteeringApproval();
                    await CheckGroupHidden();
                    if(changed)await RenameDeliveryGroup(reviewing);
                    Require(decision==scroll && !scroll.Task.IsCompleted && SteeringApproval()==old && trace.IsEmpty,
                        "The original pending approval changed.");
                    await Review("reveal",DeliveryName,DeliveryName);
                    if(changed) {
                        Require(job==null && decision==null && tracking==null && overlay==null && previous==null &&
                            approvals==1 && LabNotices().Contains(L("无法核实滚动位置","Cannot verify the list position")),
                            "A changed ancestor retained scroll authority / "+LabNotices());
                        SwitchClick(old);
                    }
                }
                if(reject || changed) {
                    await Task.Delay(650);
                    await CheckGroupHidden();
                    Require(trace.IsEmpty && approvals==(reject?0:1),"A refused group triggered an edit or new approval.");
                } else {
                    var shown=await CheckGroupGuide();
                    var guide=CurrentGuide();
                    Require(guide!=null && guide.Anchor.Resolve(shown)==One(shown,"field",DeliveryName) && trace.IsEmpty,
                        "The group search did not end on the original field.");
                    await SendLab(L("在这里填入 Blue","Fill this with Blue"));
                    var edit=decision;
                    Require(edit!=null && edit!=scroll && !edit.Task.IsCompleted && tracking==null &&
                        proposalAnchor==guide.Anchor && proposal!=null && proposal.Op=="set" && proposal.Text=="Blue" &&
                        SameFixture(reviewing) && Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey && GroupButton()==null,
                        "The guided review did not bind the same edit / "+LabNotices());
                    if(id==555)firstReview=labTimer.ElapsedMilliseconds;
                    string log=id==555?"":" scrolled";
                    await CheckGroupValue("",log);
                    var accept=SteeringApproval();
                    if(old!=null)SwitchClick(old);
                    if(id==562)await RenameDeliveryGroup(reviewing);
                    Require(decision==edit && !edit.Task.IsCompleted && SteeringApproval()==accept && trace.IsEmpty,
                        "The retired scroll approval authorized the edit or replaced its review.");
                    await Review("set",DeliveryName,"Blue");
                    SwitchClick(accept);
                    await Task.Delay(650);
                    bool blocked=id==562;
                    await CheckGroupValue(blocked?"":"Blue",log+(blocked?"":" delivery"));
                    bool verified=LabNotices().Contains(L("已读回并核对文字","Text verified"));
                    Require(approvals==(id==555?1:2) && (blocked?
                        !verified && previous==null && trace.All(x=>x=="bound" || x=="ready"):
                        verified && previous!=null && previous.RuntimeKey==deliveryKey && previous.Text=="Blue" &&
                        string.Join(" ",trace)==DirectEditStages),"Unexpected grouped field dispatch or readback / "+LabNotices());
                    if(correction) {
                        // The highlight and its approval are gone. The next
                        // utterance must still address the same group.
                        var before=await CheckGroupValue("Blue");
                        var history=recent.ToArray();
                        var saved=prefs.History.ToArray();
                        if(id==568)await RenameDeliveryGroup(before,"Blue");
                        if(id==571)await ExternalGroupEdit("Blue","External"," scrolled delivery");
                        await SendLab(L("改成 Green","Change to Green"));
                        Require(history.SequenceEqual(recent) && saved.SequenceEqual(prefs.History) && lastTyped=="",
                            "The contextual correction was retained for replay.");
                        if(id==571) {
                            Require(previous==null && decision==null && job==null && approvals==2,
                                "The mismatched field retained the preceding edit.");
                            await ExternalGroupEdit("External","Blue"," scrolled delivery delivery");
                            await SendLab(L("改成 Green","Change to Green"));
                            Require(previous==null && decision==null && job==null && approvals==2 &&
                                LabNotices().Contains(L("找不到仍然有效的上一步","No matching previous step")) &&
                                string.Join(" ",trace)==DirectEditStages,"Restoring a value revived the lost group.");
                            await CheckGroupValue("Blue"," scrolled delivery delivery delivery");
                        } else if(id==568) {
                            Require(previous==null && job==null && decision==null &&
                                LabNotices().Contains(L("列表或分组已变化","The list or group changed")) &&
                                string.Join(" ",trace)==DirectEditStages && approvals==2,
                                "A changed parent retained the post-write context / "+LabNotices());
                            await CheckGroupValue("Blue");
                        } else {
                            Require(decision!=null && decision!=edit && proposalAnchor!=null &&
                                proposal!=null && proposal.Text=="Green" && approvals==2 &&
                                Rules.Bound(reviewing,proposal).RuntimeKey==deliveryKey,
                                "The safe correction lost its field / "+LabNotices());
                            await Review("set",DeliveryName,"Green");
                            await CheckGroupValue("Green"," scrolled delivery delivery");
                            Require(approvals==3 && previous!=null && previous.Text=="Green" &&
                                string.Join(" ",trace)==DirectEditStages+" "+DirectEditStages,
                                "The correction needed a separate, verified edit.");
                        }
                    }
                }
                Require(job==null && decision==null && tracking==null && !takeover.Armed && !recording &&
                    cancellations==0 && target.Handle==initial.Target.Handle,"An extra task or approval survived.");
                elapsed=labTimer.ElapsedMilliseconds;
                Console.WriteLine("Grouped field case={0} lang={1} start={2:F2} end={3:F2} approvals={4} stages=[{5}] events=[{6}]",
                    id,L("zh","en"),groupStart.Position,(groupShown??groupStart).Position,approvals,string.Join(" ",trace),events);
            } finally { Desktop.FieldEditProbe=null; }
        }
    }
}
