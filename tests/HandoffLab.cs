// Control callback order around a real WPF drawing and a fresh private Edge
// page. The recognizer is exercised separately by SpokenHandoffLab.
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        async Task HandoffLab(Shot initial,int id)
        {
            Require(Preferences.Isolated && demo && shortcuts==null && SameFixture(initial) &&
                prefs.Provider=="local" && !recording && mode=="background" && job==null &&
                decision==null && overlay==null,"Expected the isolated form before any utterance.");
            string name=L("备注","Notes"),mark=L("高亮备注","Highlight Notes");
            string reply=L("在这里填入周五","Type Friday here"),value=L("周五","Friday");
            if(id==1213)reply=L("在这里追加周五","Append Friday here");
            if(id==1215)reply=L("再标一下","Highlight it again");
            var field=One(initial,"field",name);
            string log="";
            prefs.KeepHistory=true;
            recording=live=true;
            Refresh();
            labTimer.Start();
            try {
                await SteeringOnset(1);
                HearPartial(mark);
                await GuideWait(()=>fieldHint!=null && overlay!=null && overlay.Painted &&
                    overlay.HintPaintedAt>0 && overlay.InPlace,"No visible provisional field.");
                await CheckHighlight(initial,field);
                firstVerifiedMark=labTimer.ElapsedMilliseconds;
                var hint=fieldHint;
                var layer=overlay;
                Require(hint!=null && !hint.Confirmed && tracking==null && decision==null && job==null &&
                    layer.SpeechHint && hint.Id==field.Id && hint.Matches(initial,field),
                    "A partial started work or identified a different field.");
                if(id==1202) {
                    SpeechReady(1,mark);
                    Require(job!=null && tracking==null && layer==overlay && hint.Confirmed,
                        "First final discarded the already painted label before its fresh read.");
                }
                if(id==1214 || id==1215) {
                    long began=layer.HintPaintedAt+1;
                    Require(hint.Created>0 && hint.Created<=layer.HintPaintedAt && layer.HintPaintedAt-hint.Created<
                        System.Diagnostics.Stopwatch.Frequency*26/10,"The field hint expired before first paint.");
                    SpeechReady(1,mark);
                    await WaitLab();
                    await GuideWait(()=>CurrentGuide()!=null && overlay==layer && layer.FollowingPaintedAt>began,
                        "The provisional outline was not promoted in place.");
                    SpeechBegan(2,began);
                    Require(await heardViews[2]!=null && spokenTurn.Guide==null,
                        "A later Following label was available to earlier speech.");
                } else if(id==1210) {
                    // Simulate the audio worker detecting onset before OnRender
                    // and the dispatcher running the callback afterwards.
                    SpeechBegan(2,layer.HintPaintedAt-1);
                    Require(await heardViews[2]!=null,"Missing second onset.");
                } else if(id==1212) {
                    // Cover only the private field during the second baseline,
                    // then remove the obstruction before either final arrives.
                    var cover=new Window { Width=120,Height=60,WindowStyle=WindowStyle.None,
                        ShowActivated=false,ShowInTaskbar=false,Background=Brushes.DimGray };
                    try {
                        var handle=new WindowInteropHelper(cover);
                        handle.Owner=new IntPtr(initial.Target.Handle);
                        cover.Show();
                        Require(PlaceGuideLab(handle.Handle,IntPtr.Zero,initial.Left+field.X,
                            initial.Top+field.Y,field.W,field.H,0x10),"Could not cover test field.");
                        await SteeringOnset(2);
                        Require(hint.Invalid,"A covered field remained eligible for a reply.");
                    } finally { cover.Close(); }
                } else await SteeringOnset(2);
                Require(spokenTurn!=null && (spokenTurn.Early==hint)==(id!=1210) && decision==null &&
                    !takeover.Armed,"Wrong label passed to the adjacent phrase.");
                await WaitLab();
                if(id==1204)SpeechMissed(1);
                else if(id==1205) {
                    SpeechReady(2,reply);
                    SpeechReady(1,mark);
                } else if(id!=1202 && id!=1214 && id!=1215)SpeechReady(1,id==1203?L("点击保存","Click Save"):mark);
                Require(job==null && decision==null && !takeover.Armed,"A late first transcript dispatched independently.");
                if(id==1206) {
                    var baseline=await heardViews[2];
                    var page=await InspectLab("","","");
                    var edit=new Step { Op="set",Id=One(page,"field",name).Id,Text="Transient" };
                    var done=await Task.Run(()=>Desktop.Execute(page,edit,false,CancellationToken.None));
                    Require(done.Verified,"Could not write the independent fixture value.");
                    await GuideWait(()=>SampledEdit(baseline,field),"A transient edit escaped the observer.");
                    page=await InspectLab("","Transient"," notes");
                    edit=new Step { Op="set",Id=One(page,"field",name).Id,Text="" };
                    done=await Task.Run(()=>Desktop.Execute(page,edit,false,CancellationToken.None));
                    Require(done.Verified,"Could not restore the independent fixture value.");
                    log=" notes notes";
                }
                if(id==1207) {
                    await SteeringOnset(3);
                    SpeechReady(2,reply);
                    SpeechReady(3,reply);
                } else if(id==1208) {
                    input.Text="Keep this draft";
                    SpeechReady(2,reply);
                    Require(input.Text=="Keep this draft","A late final overwrote a typed draft.");
                    input.Clear();
                } else if(id!=1205) {
                    SpeechReady(2,id==1209?L("在这里填入周五，然后点击保存","Type Friday here, then click Save"):reply);
                }
                await WaitLab();
                if(id==1213) {
                    Require(decision!=null && proposal!=null && proposalAnchor==hint.Anchor &&
                        GroupButton()==null && approvals==0 && SameFixture(reviewing) &&
                        Rules.SameControl(field,Rules.Bound(reviewing,proposal)),"Missing separate append review.");
                    firstReview=labTimer.ElapsedMilliseconds;
                    await InspectLab("","","");
                    await Review("append",name,value);
                    log=" notes";
                } else if(id==1201 || id==1202 || id==1214) {
                    await CheckLabReview(name,value,"","","");
                    Require(proposalAnchor==hint.Anchor && GroupButton()==null && approvals==0 &&
                        Rules.SameControl(field,Rules.Bound(reviewing,proposal)),
                        "The two transcripts did not produce a single bound review.");
                    await ApproveLabText(name,value,"","","");
                    log=" notes";
                }
                elapsed=labTimer.ElapsedMilliseconds;
                await Task.Delay(500);
                bool wrote=id==1201 || id==1202 || id==1213 || id==1214;
                await InspectLab("",wrote?value:"",log);
                if(id==1215)Require(tracking==null && overlay==null &&
                    LabNotices().Contains(L("请先高亮一个明确的控件","Highlight one control first")),
                    "An early phrase inherited an unavailable guide action.");
                Require(!takeover.Armed && recording && live && approvals==(wrote?1:0) && decision==null &&
                    job==null && fieldHint==null && heardViews.Count==0 && sampling==null &&
                    !recent.Any() && !prefs.History.Any(),"Unexpected approval, history entry or late work / "+LabNotices());
            } finally { Stop(); }
        }
    }
}
