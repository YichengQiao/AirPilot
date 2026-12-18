using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    static class ToggleSpeechTests
    {
        static int checks;
        static void Check(bool success,string context)
        {
            if(!success)throw new InvalidOperationException(context);
            checks++;
        }
        static void Route(string request,string expected,bool reserved=true)
        {
            string name;
            bool handled=ToggleSpeech.Parse(request,out name);
            Check(handled==reserved && name==expected,"Route: "+request+" -> "+handled+" / "+(name??"<null>"));
        }
        static void Words(string name,string expected,params string[] texts)
        {
            foreach(string text in texts)
                foreach(bool partial in new[]{true,false}) {
                    var actual=ToggleSpeech.Control(text,name,partial);
                    Check(actual==expected,"Control: "+text+" / "+name+" -> "+(actual??"<null>"));
                }
        }

        static void Grammar()
        {
            foreach(var text in new[]{"语音开关","开始语音开关模式。","Voice toggle","Please start voice toggle."})
                Route(text,"");
            foreach(var text in new[]{"语音开关 置顶","语音开关置顶","请启动语音开关：置顶复选框。","语 音 开 关 “置顶”"})
                Route(text,"置顶");
            foreach(var text in new[]{"Voice toggle Pin","Please start voice toggle for the Pin checkbox.",
                "Voice toggle: Pin","Voice-toggle “Pin”","Voice toggle Pin, please."})Route(text,"Pin");
            Route("Voice toggle Pin note","Pin note");
            Route("语音开关 自动换行","自动换行");
            Route("语音开关 酒吧","酒吧");
            foreach(var text in new[]{"不要语音开关置顶","语音开关这个","语音开关全部","语音开关置顶吗？","语音开关置顶和同步",
                "语音开关置顶，然后点击保存","开启语音开关置顶并输入文本","点击保存然后语音开关置顶","语音开关：",
                "Voice toggle:","Voice toggle it","Voice toggle on","Voice toggle Pin?","Voice toggle Pin and Sync",
                "Voice toggle Pin then click Save","Click Save, then start voice toggle Pin","Don't start voice toggle Pin",
                "Voice toggle not Pin","Voice toggle Pin or Sync","Voice toggle Pin\n","Voice\u200btoggle Pin",
                "Voice toggle Pin; Submit","Voice toggle “Pin and Save”","Voice toggle "+new string('a',65)})Route(text,null);
            foreach(var text in new[]{null,"","toggle Pin","Check Pin","Where is the Voice toggle checkbox?",
                "Click Voice toggle","How do I use voice toggle?","Type Voice toggle Pin here","Fill Notes with “Voice toggle Pin”",
                "点击语音开关","切换语音开关","语音开关在哪里？","语音开关按钮是什么","把语音开关填入备注",
                "在备注输入语音开关置顶","在标题填入“请启动语音开关”","勾选置顶","Voice scrolling","听写到备注"})
                Route(text,null,false);
            foreach(var name in new[]{"Pin","Pin note","置顶A1","自动换行","Keep-private","Autosync_2"})
                Check(ToggleSpeech.Label(name),"Rejected label: "+name);
            foreach(var name in new[]{null,""," "," Pin","Pin ","Pin\r","P\u200bin","Pin\u202e","P\u0456n","\u03a1in",
                "Ｐｉｎ","P\u0131n","P\u0301in","Pin\ufe0f","Pin\u0000","Pin\u00a0note","Pin.*","Pin)","this box","it","选项",
                "Check Pin","关闭置顶","Pin and Submit","Pin_Save","Delete","取消勾选","置顶并删除","1",new string('x',65)}) {
                Check(!ToggleSpeech.Label(name),"Unsafe label: "+name);
                Words(name,null,"Check this box","勾选这个选项");
            }
            Words("置顶","on","勾选置顶","打开置顶。","请帮我勾选这个选项","请帮我勾选置顶这个选项",
                "勾选置顶复选框","勾选这个复选框","请，勾选置顶这个选项吧！","勾 选 置 顶","勾选这个选项，谢谢。");
            Words("置顶","off","取消勾选置顶","关闭置顶","取消勾选这个选项","请帮我取消勾选置顶这个选项。",
                "取消勾选置顶复选框","取 消 勾 选 置 顶","取消勾选这个选项谢谢！");
            Words("Pin","on","Check Pin","Check the Pin checkbox, please.","Please check this box for me",
                "Check this box, please","Turn on Pin","Turn the Pin checkbox on","Check PIN.","check this check box");
            Words("Pin","off","Uncheck Pin","Please uncheck this box for me.","Turn off Pin","Turn the Pin checkbox off",
                "Uncheck the Pin checkbox, please","Un-check Pin","Un check Pin","Uncheck this box",
                "Uncheck this box for me. Please.","Uncheck this box. Please!");
            Words("Pin note","on","Check Pin note","Please check the Pin note checkbox.");
            Words("酒",null,"勾选酒吧");
            Words("Pin",null,"Pin","Check","turn on","Check other","Check Pin note","Pin is checked","uncheck this box?",
                "check Pin?","Check Pin, then uncheck Pin","Please check Pin if possible","Can you check this box?",
                "Check this box and save","Check Pin, not that one","Check the box","Click Pin","Toggle Pin","check it",
                "Uncheck this box for me. Please check Pin.","Check Pin. Please don't.","Uncheck this box. Please?",
                "Check Pin. Please save it.","Uncheck this box. Don't.",
                "Check P\u0456n","Check P\u0131n","Check Pin\0","Please check\nPin","Don't stop","Stopwatch","Cancel check Pin");
            Words("置顶",null,"勾选","取消勾选","勾选同步","勾选这个选项吗","勾选置顶吗？","勾选置顶然后点击保存",
                "勾选置顶，还是取消勾选置顶","勾选置顶并提交","勾选它","勾选置顶，先不要","打开","置顶","请问勾选这个选项",
                "勾选这个选项，谢谢然后提交","勾选这个选项，谢谢吗","不要，谢谢");
            Words("Pin","stop","Stop","Cancel.","Stop voice toggle","Please stop","Don't check Pin","do not uncheck",
                "Don't check","Dont check","停止","不要勾选","别取消勾选置顶","停止语音开关");
            Check(ToggleSpeech.Control("取消","置顶",true)==null && ToggleSpeech.Control("取消","置顶",false)=="stop",
                "Ambiguous beginning of an uncheck command");
        }

        static void Intent(bool on)
        {
            string right=on?"on":"off",wrong=on?"off":"on";
            var intent=new ToggleIntent(on);
            intent.Listen(1,right,true,0);
            Check(!intent.Ready && !intent.Claim(),"Recognition without an onset");
            intent.Freeze(1);
            foreach(int n in new[]{0,0,-1,16000,16000,15200})intent.Listen(1,right,false,n);
            Check(intent.Proposal==1 && !intent.Ready && !intent.Claim(),"Missing, repeated or late PCM voted");
            intent.Listen(1,null,false,16000);
            Check(intent.Proposal==0,"A withdrawn first read was still eligible");
            intent.Listen(1,right,false,16800);
            Check(!intent.Ready && intent.Proposal==2,"Nonadjacent votes paired");
            intent.Listen(1,right,false,17600);
            Check(intent.Ready && intent.Proposal==3,"Two fresh votes did not pair");
            intent.Listen(1,null,false,17600);
            Check(!intent.Ready && !intent.Claim(),"An empty correction did not revoke a pair");
            intent.Listen(1,right,true,0);
            intent.Listen(1,null,false,19200);
            Check(intent.Ready && intent.Proposal==4 && intent.Claim() && intent.Claimed && intent.Ended &&
                intent.Proposal==0 && !intent.Ready && !intent.Claim(),
                "Final failed to authorize exactly once");
            foreach(string reason in new[]{"opposite","stop","miss","wrong","new","end"}) {
                var s=new ToggleIntent(on);
                s.Freeze(1);
                s.Listen(1,right,false,800);
                s.Listen(1,right,false,1600);
                if(reason=="new")s.Freeze(2);
                else if(reason=="end")s.End();
                else s.Listen(1,reason=="stop"?"stop":reason=="miss"?null:wrong,reason=="wrong" || reason=="miss",1600);
                s.Freeze(1);
                s.Listen(1,right,false,2400);
                s.Listen(1,right,true,0);
                Check(s.Ended && !s.Ready && !s.Claim() && !s.Claimed,"Revoked intent reopened: "+reason);
            }
            var denied=new ToggleIntent(on);
            denied.Freeze(1);
            denied.Listen(1,ToggleSpeech.Control(on?"Don't check Pin":"不要取消勾选","Pin",true),false,800);
            denied.Listen(1,right,true,0);
            Check(denied.Ended && !denied.Claim(),"A final dropped a spoken prohibition");
            var single=new ToggleIntent(on);
            single.Freeze(1);
            single.Listen(1,right,true,0);
            Check(single.Ready && single.Claim(),"A matching independent final was not sufficient");
        }

        static void Ending(bool on)
        {
            string word=on?"Check this box.":"Uncheck this checkBOX.";
            var s=new ToggleIntent(on);
            s.Freeze(1);
            // These are also plausible intermediate results for "bot".
            foreach(int ms in new[]{725,750,775,800,825,825,725}) {
                s.Hear(1,word,"Pin",false,ms*32);
                Check(!s.Ready && !s.Claim(),"A clipped consonant was accepted");
            }
            s.Hear(1,"Check this bot.","Pin",false,850*32);
            Check(s.Proposal==0 && !s.Claim(),"Correction kept a speculative read alive");
            s.Hear(1,word,"Pin",false,850*32);
            s.Hear(1,word,"Pin",false,875*32);
            s.Hear(1,word,"Pin",false,975*32);
            Check(!s.Claim(),"Stale or withdrawn progress joined the new votes");
            s.Hear(1,word,"Pin",false,1000*32);
            Check(s.Ready && s.Claim() && !s.Claim(),"Fresh ending did not authorize exactly once");
            s=new ToggleIntent(on);
            s.Freeze(1);
            s.Hear(1,word,"Pin",false,800*32);
            s.Hear(1,on?"Check Pin":"Uncheck Pin","Pin",false,825*32);
            Check(!s.Claim(),"A different form bypassed a pending ending check");
            s.Hear(1,word,"Pin",true,0);
            Check(s.Claim(),"No confirmation by an independent complete phrase");
        }

        static void ChineseEnding(bool on)
        {
            string action=on?"勾选":"取消勾选";
            string text=action+"这个选项。";
            // Actual voiced offsets from two 25 ms alignments of 选集.
            foreach(var samples in new[]{new[]{1325,1375},new[]{1250,1300,1350}}) {
                var s=new ToggleIntent(on);
                s.Freeze(1);
                foreach(int ms in samples) {
                    s.Hear(1,text,"置顶",false,ms*32);
                    Check(!s.Ready && !s.Claim(),"An unfinished 选集 sounded like 选项");
                }
                s.Hear(1,action+"这个选集。","置顶",false,(samples[samples.Length-1]+50)*32);
                s.Hear(1,action+"这个选集。","置顶",true,0);
                Check(s.Ended && !s.Claim(),"The corrected ending authorized a toggle");
            }
            var fresh=new ToggleIntent(on);
            fresh.Freeze(1);
            fresh.Hear(1,action+"这 个 选 项","置顶",false,950*32);
            fresh.Hear(1,action+"置顶","置顶",false,1000*32);
            fresh.Hear(1,text,"置顶",false,1075*32-1);
            Check(!fresh.Ready && !fresh.Claim(),"Spaced or mixed forms bypassed the ending check");
            fresh.Hear(1,text,"置顶",false,1075*32);
            Check(fresh.Ready && fresh.Claim() && !fresh.Claim(),"Fresh 选项 did not confirm exactly once");
        }

        static void Prepare(bool on)
        {
            string cue=on?"勾选这个选。":"请取消勾选这个复选";
            string complete=on?"勾选这个选项":"取消勾选这个复选框";
            var s=new ToggleIntent(on);
            s.Freeze(1);
            foreach(string prefix in new[]{"勾选这个","勾选这个选手","不要动","Check this",
                on?"取消勾选这个选":"勾选这个选"}) {
                s.Hear(1,prefix,"Pin",false,3200);
                Check(s.Proposal==0 && !s.Claim(),"Unrelated fragment triggered a read");
            }
            s.Hear(1,cue,"Pin",false,4000);
            Check(s.Proposal==1 && s.PreparationDelay>0 && !s.Ready && !s.Claim(),"Cue authorized a click");
            s.Hear(1,cue,"Pin",false,4800);
            Check(s.Proposal==1 && !s.Claim(),"Repeated cue allowed another read");
            s.Hear(1,complete,"Pin",false,5600);
            Check(s.Proposal>1 && !s.Claim(),"Fragment was counted as a complete vote");
            s.Hear(1,complete,"Pin",false,6400);
            if(on) {
                Check(!s.Claim(),"A read-only cue shortened the 选项 ending");
                s.Hear(1,complete,"Pin",false,9600);
            }
            Check(s.PreparationDelay==0 && s.Claim(),"Two complete votes failed after the cue");
            s=new ToggleIntent(on);
            s.Freeze(1);
            s.Hear(1,cue,"Pin",false,4000);
            s.Hear(1,"","Pin",false,4000);
            s.Hear(1,cue,"Pin",false,4800);
            Check(s.Proposal==0 && !s.Claim(),"More than one speculative cue per phrase");
            s=new ToggleIntent(on);
            s.RequireFinal();s.Freeze(1);
            s.Hear(1,cue,"Pin",false,4000);
            Check(s.Proposal==0 && !s.Claim(),"Full-phrase preference admitted a partial read");
        }

        static void Recheck(bool on)
        {
            string action=on?"勾选":"取消勾选";
            string cue=action+"这个选。",word=action+"这个选项。";
            var s=new ToggleIntent(on);
            s.Freeze(1);
            Check(s.PreparationDelay<0 && !s.BeginInspection(),"No input started an inspection");
            // Recorded offsets from case 1410. The first read is still
            // running when the two complete 50 ms-apart hypotheses arrive.
            s.Hear(1,cue,"置顶",false,1175*32);
            Check(s.PreparationDelay==30 && s.BeginInspection() && !s.BeginInspection(),"Duplicate cue inspection");
            s.Hear(1,word,"置顶",false,1225*32);
            Check(s.PreparationDelay==75 && !s.Claim(),"A cue substituted for a complete match");
            s.Hear(1,word,"置顶",false,1275*32);
            Check(!s.Ready && !s.Claim() && s.PreparationDelay==75,"A second read started two frames too early");
            s.Hear(1,word,"置顶",false,1300*32-1);
            Check(s.PreparationDelay==75,"The final preview window started early");
            s.Hear(1,word,"置顶",false,1300*32);
            Check(!s.Ready && !s.Claim() && s.PreparationDelay==0 && s.BeginInspection(),
                "A fresh second inspection was delayed or authorized");
            foreach(int ms in new[]{1275,1225,1300}) {
                s.Hear(1,word,"置顶",false,ms*32);
                Check(s.PreparationDelay<0 && !s.BeginInspection() && !s.Claim(),"Repeated audio restarted a check");
            }
            s.Hear(1,word,"置顶",false,1325*32);
            Check(s.PreparationDelay==75 && !s.Claim(),"Speculation was expedited more than once");
            s.Hear(1,word,"置顶",false,1350*32);
            Check(s.PreparationDelay==0 && s.Ready && s.BeginInspection() && !s.BeginInspection() &&
                s.Claim() && !s.Claim() && !s.BeginInspection(),"New evidence failed to interrupt the delay exactly once");

            s=new ToggleIntent(on);
            s.Freeze(1);
            s.Hear(1,word,"置顶",false,500*32);
            s.Hear(1,word,"置顶",false,550*32);
            Check(s.PreparationDelay==75 && s.BeginInspection(),"The initial inspection lost its spacing");
            s.Hear(1,"","置顶",false,550*32);
            Check(s.PreparationDelay<0 && !s.BeginInspection() && !s.Claim(),"An empty correction kept a check alive");
            s.Hear(1,word,"置顶",false,600*32);
            s.Hear(1,word,"置顶",false,650*32);
            Check(s.PreparationDelay==75 && !s.Ready && !s.Claim(),"A correction reused previous preparation");
            s.Hear(1,word,"置顶",true,0);
            Check(s.PreparationDelay==0 && s.BeginInspection() && !s.BeginInspection() && s.Claim(),
                "A final did not bypass the delay with an independent inspection");

            foreach(string withdrawal in new[]{"stop","new","other","miss","end"}) {
                s=new ToggleIntent(on);
                s.Freeze(1);
                s.Hear(1,word,"置顶",false,500*32);
                Check(s.BeginInspection(),"Missing initial check");
                s.Hear(1,word,"置顶",false,575*32);
                Check(s.PreparationDelay==0 && !s.Claim(),"No pending early recheck");
                if(withdrawal=="new")s.Freeze(2);
                else if(withdrawal=="end")s.End();
                else s.Listen(1,withdrawal=="stop"?"stop":withdrawal=="other"?(on?"off":"on"):null,
                    withdrawal=="miss",600*32);
                Check(s.Ended && s.PreparationDelay<0 && !s.BeginInspection() && !s.Claim(),
                    "A retired command started a new check: "+withdrawal);
            }
        }

        static void WholePhrase(bool on)
        {
            string word=on?"Check this box.":"取消勾选这个选项";
            foreach(string finish in new[]{"match","extra","veto","opposite","new","empty"}) {
                var s=new ToggleIntent(on);
                Check(!s.FinalOnly,"Choice carried over from a previous review");
                s.RequireFinal();
                s.Freeze(1);
                foreach(int ms in new[]{700,825,950}) {
                    s.Hear(1,word,"Pin",false,ms*32);
                    Check(s.FinalOnly && !s.Ready && s.Proposal==0 && !s.BeginInspection() && !s.Claim(),
                        "Premature full-phrase action");
                }
                if(finish=="veto")s.Hear(1,"Don't check","Pin",false,1000*32);
                if(finish=="opposite")s.Hear(1,on?"Uncheck Pin":"Check Pin","Pin",false,1000*32);
                if(finish=="new")s.Freeze(2);
                s.Hear(1,finish=="empty"?null:finish=="extra"?(on?"Check this box office":"取消勾选这个选项卡"):word,
                    "Pin",true,0);
                Check((s.Proposal>0)==(finish=="match") && s.Claim()==(finish=="match") &&
                    !s.Claim() && s.Ended,"Full-phrase decision was incorrect: "+finish);
            }
        }

        static void Races()
        {
            var s=new ToggleIntent(true);
            s.Freeze(1);
            s.Listen(1,"on",false,800);
            s.Listen(1,"on",false,1600);
            int calls=0;
            Parallel.For(0,128,i=>{if(s.BeginInspection())Interlocked.Increment(ref calls);});
            Check(calls==1,"Workers inspected the same audio more than once");
            calls=0;
            Parallel.For(0,128,i=>{if(s.Claim())Interlocked.Increment(ref calls);});
            Check(calls==1 && s.Claimed && !s.Ready,"Workers claimed more than one toggle");
            for(int i=0;i<100;i++) {
                var pending=new ToggleIntent(false);
                pending.Freeze(1);
                pending.Listen(1,"off",false,800);
                Parallel.Invoke(()=>pending.Freeze(2),()=>pending.Listen(1,"off",false,1600),
                    ()=>pending.Listen(1,"off",true,0));
                Check(pending.Ended && !pending.Claim(),"A second onset lost to a queued callback");
            }
        }
        static int Main()
        {
            try {
                Grammar();Intent(true);Intent(false);Ending(true);Ending(false);Prepare(true);Prepare(false);
                ChineseEnding(true);ChineseEnding(false);Recheck(true);Recheck(false);
                WholePhrase(true);WholePhrase(false);Races();
                Console.WriteLine("PASS voice toggle grammar and single-use intent ({0} checks)",checks);
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e.Message);return 1; }
        }
    }
}
