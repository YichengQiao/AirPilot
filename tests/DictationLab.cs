using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        readonly List<string> verifiedDrafts=new List<string>();
        string verifiedPhrase;
        long firstDraft=-1;
        partial void OnDictationVerified(bool final,string text)
        {
            if(final)verifiedPhrase=text;
            else {
                if(firstDraft<0)firstDraft=labTimer.ElapsedMilliseconds;
                verifiedDrafts.Add(text);
            }
            Console.WriteLine("Dictation "+(final?"final":"draft")+" verified at "+labTimer.ElapsedMilliseconds+" ms ["+text+"]");
        }

        static string Words(string text)
        {
            return Regex.Replace(text??"", @"[\s\p{P}]","").ToLowerInvariant();
        }

        async Task<Shot> DictationFieldLab(string value,int count)
        {
            return await InspectLab("",value,string.Concat(Enumerable.Repeat(" notes",count)));
        }

        async Task DictationLab(Shot initial,int id)
        {
            Require(demo && Preferences.Isolated && shortcuts==null && SameFixture(initial) && mode=="background",
                "Only the isolated Edge fixture can be used.");
            var label=L("备注","Notes");
            var request=L("听写到备注","Dictate into Notes");
            string permission=L("允许听写一句","Dictate one phrase");
            var expected=L("明天上午我们一起讨论新的项目计划和下周的工作安排",
                "Tomorrow morning we will review the new project plan and prepare the meeting notes");
            bool audioCase=id==701 || id==713;
            var data=audioCase?await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,expected)):null;
            if(audioCase)Require(prefs.Bilingual,"Use the local bilingual services for spoken dictation.");
            else {
                prefs.PreferWindowsSpeech=false;
                prefs.SpeechEndpoint=Preferences.LocalVoiceUrl;
                prefs.SpeechModel="whisper-1";
            }
            string transcript=null;
            int starts=0,finals=0,hints=0;
            long captureEnd=-1,asrEnd=-1;
            voice.DictationCaptured+=()=>{captureEnd=labTimer.ElapsedMilliseconds;Console.WriteLine("Source closed at "+captureEnd+" ms");};
            voice.SpeechStarted+=delegate {starts++;};
            voice.PhrasePartial+=(number,text)=>{ hints++; Console.WriteLine("Partial "+number+" at "+
                labTimer.ElapsedMilliseconds+" ms ["+text+"]"); };
            voice.Final+=text=>{transcript=text;finals++;asrEnd=labTimer.ElapsedMilliseconds;Console.WriteLine("Raw transcript "+text);};
            voice.Error+=error=>Console.WriteLine("Voice error "+error);
            try {
                if(id==713) {
                    var spoken=new SpokenRun();
                    voice.SpeechStarted+=()=>{spoken.Starts++;spoken.Onset=labTimer.ElapsedMilliseconds;};
                    voice.Final+=text=>{spoken.Finals++;spoken.Final=labTimer.ElapsedMilliseconds;};
                    voice.PhraseMissed+=phrase=>spoken.Error="Missing command";
                    var start=await Task.Run(()=>SpokenDesktop.Synthesize(Ui.Chinese,request));
                    await OpenLabSpeech();
                    await SayLab(spoken,request,start);
                    Require(starts==1 && finals==1 && live && recording,"Missing initial spoken request.");
                    starts=finals=hints=0;transcript=null;
                } else if(id==702) {
                    SelectMode("preview");
                    await SendLab(request);
                    Require(!recording && job==null && decision==null && dictation==null &&
                        overlay!=null && Elements(feed).OfType<Button>().Any(b=>L("切换到后台并核对","Review in Background").Equals(b.Content)),
                        "Preview started audio or did not offer review / "+LabNotices());
                    var review=Elements(feed).OfType<Button>().Single(b=>L("切换到后台并核对","Review in Background").Equals(b.Content));
                    review.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await WaitLab();
                } else await SendLab(request);
                feed.UpdateLayout();
                Require(decision!=null && overlay!=null && recording==(id==713) && dictation==null && !takeover.Armed &&
                    LabNotices().Contains(label) && LabNotices().Contains("35") && mode=="background",
                    "No bounded dictation consent / "+LabNotices());
                firstReview=labTimer.ElapsedMilliseconds;
                var allow=Elements(feed).OfType<Button>().Single(b=>permission.Equals(b.Content));
                if(!allow.IsEnabled) {
                    allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Require(!decision.Task.IsCompleted && recording==(id==713) && !takeover.Armed,"Click-through consent.");
                }
                if(id==702) {
                    await LabConsent(permission,true);
                    await SendLab(L("听写到备注然后点击保存","Dictate into Notes then click Save"));
                    Require(decision==null && job==null && !recording && voiceGeneration==0 && dictation==null &&
                        LabNotices().Contains(L("空白文本框","empty text field")),"Invalid request escaped.");
                    elapsed=labTimer.ElapsedMilliseconds;
                    await DictationFieldLab("",0);
                    return;
                }
                await GuideWait(()=>allow.IsEnabled && overlay.Painted,"Approval never became available.");
                if(id==701)Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dictation-review-"+L("zh","en")+".png"),1.5);
                if(id==712) {
                    var step=new Step {Op="set",Id=One(initial,"field",label).Id,Text="Before"};
                    await Task.Run(()=>Desktop.Execute(initial,step,false,CancellationToken.None));
                }
                allow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));approvals++;
                await GuideWait(()=>dictation!=null || job==null,"No recording after approval.",8500);
                if(id==712) {
                    Require(!recording && !takeover.Armed && dictation==null && job==null && starts==0 && verifiedDrafts.Count==0,
                        "Accepted an edited field.");
                    elapsed=labTimer.ElapsedMilliseconds;
                    await DictationFieldLab("Before",1);
                    return;
                }
                Require(recording && live && dictation!=null && takeover.Armed && job!=null && decision==null,
                    "No recording / "+LabNotices());
                var d=dictation;
                long audio=labTimer.ElapsedMilliseconds;
                if(audioCase) {
                    labSpeech.Say(data);
                    long end=audio+labSpeech.SpeechEnd;
                    await GuideWait(()=>verifiedDrafts.Count>0 || job==null,"No transcription progress.",18000);
                    if(job!=null)Ui.ToPng(frame,Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"dictation-live-"+L("zh","en")+".png"),1.5);
                    await GuideWait(()=>job==null,"Long dictation did not settle.",24000);
                    elapsed=labTimer.ElapsedMilliseconds;
                    Console.WriteLine("Audio start "+audio+" ms, final transcript "+asrEnd+" ms");
                    Console.WriteLine("Speech end "+end+" ms, first verified draft "+(firstDraft-end)+
                        " ms, final result "+(elapsed-end)+" ms relative to end");
                    Require(starts==1 && finals==1 && hints>=2 && firstDraft>=audio && firstDraft<end &&
                        verifiedDrafts.Count>0 && transcript==verifiedPhrase && d.Verified &&
                        captureEnd>=end && captureEnd<=asrEnd,
                        "No verified in-speech text / "+LabNotices());
                    int writes=verifiedDrafts.Count+(verifiedDrafts.Last()==transcript?0:1);
                    await DictationFieldLab(transcript,writes);
                    Require(Words(transcript)==Words(expected),"Unexpected recognition / "+transcript);
                } else if(id==714) {
                    await GuideWait(()=>job==null,"Dictation did not expire.",38000);
                    elapsed=labTimer.ElapsedMilliseconds;
                    long delay=elapsed-audio;
                    Console.WriteLine("No-speech cutoff "+delay+" ms");
                    Require(delay>34500 && delay<37000 && starts==0 && !d.Attempted && !d.Verified,
                        "Unexpected recording deadline.");
                    await DictationFieldLab("",0);
                } else {
                    SpeechBegan(1);
                    DictationPartial(2,"Wrong phrase");
                    Require(!d.Attempted && d.Pending==null,"Unrelated phrase accepted.");
                    if(id==709) {
                        SpeechReady(1,L("停止","Stop"));
                        await WaitLab();
                        elapsed=labTimer.ElapsedMilliseconds;
                        await DictationFieldLab("",0);
                    } else {
                        DictationPartial(1,"First draft here");
                        DictationPartial(1,"First draft grows");
                        await GuideWait(()=>verifiedDrafts.Count==1 || job==null,"No stable draft.",8000);
                        Require(job!=null && verifiedDrafts.SequenceEqual(new[]{"First draft"}),
                            "Wrong draft / "+string.Join("|",verifiedDrafts)+" / "+LabNotices());
                        var current=await DictationFieldLab("First draft",1);
                        string value="First draft";
                        int writes=1;
                        if(id==703) {
                            value=L("点击保存，然后改成周一。","Click Save, then change to Monday.");
                            SpeechReady(1,value);writes++;
                        } else if(id==704) {
                            value="External";
                            var step=new Step{Op="set",Id=One(current,"field",label).Id,Text=value};
                            await Task.Run(()=>Desktop.Execute(current,step,false,CancellationToken.None));writes++;
                            SpeechReady(1,"Must not overwrite");
                        } else if(id==705 || id==706) {
                            var lease=job.Token;
                            takeover.Observe(id==706,id==706?256:512,0);
                            Require(!takeover.Armed && lease.IsCancellationRequested,"Input did not interrupt immediately.");
                        } else if(id==707) {
                            var button=Elements(feed).OfType<Button>().Single(b=>L("停止听写","Stop dictation").Equals(b.Content));
                            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        } else if(id==708) {
                            var revoke=takeover.Revoke();Require(revoke!=null,"Second onset retained input.");
                            revoke();SpeechBegan(2);
                        } else if(id==710) {
                            var step=new Step {Op="click",Id=One(current,"button","Change lab address").Id};
                            await Task.Run(()=>Desktop.Execute(current,step,false,CancellationToken.None));
                            labUrl+="#changed";
                            SpeechReady(1,"Changed page");
                        } else if(id==711) {
                            SpeechMissed(1);
                        }
                        await GuideWait(()=>job==null,"Did not release the writer.",8500);
                        elapsed=labTimer.ElapsedMilliseconds;
                        DictationPartial(1,"Late draft");
                        SpeechReady(1,"Late transcript");
                        await Task.Delay(800);
                        await DictationFieldLab(value,writes);
                        Require((id==703)==d.Verified && (id==703?verifiedPhrase==value:verifiedPhrase==null),
                            "Incorrect final outcome / "+LabNotices());
                    }
                }
                Require(!recording && !live && !takeover.Armed && job==null && decision==null && overlay==null &&
                    dictation==null && heardViews.Count==0 && !recent.Contains(verifiedPhrase) && input.Text=="",
                    "Recording, command or permission survived / "+LabNotices());
                if(firstDraft>=audio)firstVerifiedMark=firstDraft;
            } finally {Stop();}
        }
    }
}
