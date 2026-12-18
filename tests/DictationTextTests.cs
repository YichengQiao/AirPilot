using System;

namespace AirPilot
{
    static class DictationTextTests
    {
        static int checks,failures;
        static void Check(bool ok,string reason)
        {
            checks++;
            if(!ok) { failures++; Console.WriteLine("FAIL "+reason); }
        }
        static void Route(string s,string expected,bool owned=true)
        {
            string name;
            bool parsed=DictationText.Parse(s,out name);
            Check(parsed==owned && expected==name,"route "+s+" -> "+parsed+" / "+(name??"-"));
            Count(s,expected,expected==null?0:1,owned);
        }
        static void Count(string s,string expected,int count,bool owned=true)
        {
            string name;
            int sentences;
            bool parsed=DictationText.Parse(s,out name,out sentences);
            Check(parsed==owned && expected==name && sentences==count,
                "counted route "+s+" -> "+parsed+" / "+(name??"-")+" / "+sentences);
            if(count==2)Check(DictationText.Parse(s,out name) && name==null,"legacy route granted two phrases "+s);
        }
        static void Routing()
        {
            foreach(string s in new[]{"在备注里听写","听写到备注","在备注中开始听写。","请帮我在备注输入框里听写！",
                "请开始听写到备注里","开始在备注里听写","  在 备注 内 听写  ","语音听写到备注"})Route(s,"备注");
            Route("开始听写到标题","标题");
            Route("在会议记录里听写","会议记录");
            Route("听写到地址栏","地址栏");
            Route("在标题 2 的输入框里听写。","标题 2");
            foreach(string s in new[]{"Dictate into Notes","Dictate to Notes","Please start dictating into Notes.",
                "Begin dictation in the Notes field!","Dictate in Notes","Start dictation to the Notes text box"})
                Route(s,"Notes");
            Route("Start dictating into Title","Title");
            Route("DICTATE INTO Delivery Address 2","Delivery Address 2");
            Route("Dictate into Follow-up Notes","Follow-up Notes");
            Route("Dictate into Café","Café");
            foreach(string s in new[]{
                "听写","开始听写","听写到","听写到输入框","在这里听写","请不要在备注里听写","不要听写到备注",
                "在备注里别听写","听写到标题或备注","听写到标题和备注","请在标题里听写然后点击保存",
                "在备注里听写然后输入新的文字","听写到备注并填入内容","点击保存然后在备注里听写",
                "在备注里听写？","听写到#12","听写到123","在备注里听写。点击按钮","听写到备注\n",
                "在标题里听写到备注","取消听写","停止听写","听\u200b写到备注","开始听写到备\0注",
                "别Dictate into Notes","点击保存，再开始在标题里听写","Click OK. Start dictation in Notes",
                "Start dictation","Dictate","Please dictate to","Dictate into the field","Dictate into this field",
                "Dictate into it","Dictate here","Don't dictate into Notes","Never start dictating into Title",
                "Dictate into Notes and Title","Dictate into Notes or Title","Dictate into Notes then click Save",
                "Dictate into Notes; press Save","Dictate into Notes?","Click Save then dictate into Title",
                "Fill Title with X and dictate to Notes","Dictate into #3","Dictate to 3","Start dictation in Notes now!",
                "Dictate into Notes\t","dicta\u200bte into Notes","Dictate into No\u202etes","Dictate into "+new string('X',110),
                "Dictate into Notes\r\nCancel","Dictate into Notes then type in Title","Dictate into Notes or stop",
                "Dictate into Notes and click Save","Stop dictating","Pause dictation","Dictation?"
            })Route(s,null);
            foreach(string s in new[]{
                null,"","  ","Stop","取消","Turn on hands-free listening","选择窗口","点击听写按钮","点击开始听写",
                "高亮听写","读取听写记录","请打开听写设置","听写按钮在哪里？","在备注里填入听写到标题",
                "在备注里输入「听写到标题」","请在标题写入“开始听写”","输入开始听写到标题","把标题改成在备注里听写",
                "在听写输入框中填入测试","填写听写","追加听写到备注","把备注改为‘听写到标题然后在备注里听写’",
                "Click Dictation","Click Start dictating","Where is the Dictation button?","Highlight Dictation",
                "Read Dictation","Set Notes to Dictate to Title","Fill Title with Start dictating into Notes",
                "Fill Notes with handwriting and dictation","Type notes and examples of dictation",
                "Type Dictate into Notes","Append Dictation to Notes","Put \"Dictate to Title\" in Notes",
                "Fill Notes with \"Click Save then dictate into Title\"","Fill Dictation with X","Click Dictionary",
                "Office dictates the policy","Dictator","What is the weather?","Fill Notes with today's meeting"
            })Route(s,null,false);
        }

        static void CountedRouting()
        {
            foreach(string s in new[]{"听写一句到备注","在备注里听写一句话","在备注听写一","听写1到备注","请在备注听写 1 句。",
                "请帮我开始听写1句话到备注输入框里"})Route(s,"备注");
            foreach(string s in new[]{"Dictate one sentence into Notes","Dictate 1 phrase to Notes.",
                "Begin dictating one phrase in the Notes field","Please dictate 1 sentence into Notes!"})Route(s,"Notes");
            foreach(string s in new[]{"听写两句到备注","在备注听写两句","请帮我在备注输入框里开始听写两句话。",
                "请听写 2 句到备注","在备注里语音听写二句","听写2句话至备注","开始实时听写两句在备注里！"})
                Count(s,"备注",2);
            foreach(string s in new[]{"Dictate two sentences into Notes","Dictate 2 phrases to Notes.",
                "Please start dictating two phrases into the Notes text box!","BEGIN DICTATION 2 SENTENCES IN Notes"})
                Count(s,"Notes",2);
            Count("听写两句到项目2","项目2",2);
            Count("Dictate two sentences into Delivery Address 2","Delivery Address 2",2);
            foreach(string s in new[]{"听写两句","在备注听写三句","听写十句到备注","听写两段到备注","听写两句半到备注",
                "听写零句到备注","听写一两句到备注","在备注里听写两句或三句","听写到备注两句话","听写到备注3句",
                "听写两句到三句","听写两句到两百元","听写两句到2","听写两句到这里","听写两句到标题和备注",
                "听写到人民币一百","听写到两百个","在备注三条听写","听写到三十","听写到备注五分钟",
                "在备注听写两句然后发送","请不要在备注听写两句","听写两句到备注再听写一句到标题","听写两\u200b句到备注",
                "Dictate two sentences","Dictate three sentences into Notes","Dictate two paragraphs to Notes",
                "Dictate into Notes for two sentences","Dictate into Notes twice","Dictate two sentences into two",
                "Dictate two sentences into 20 dollars","Dictate two sentences into Notes or Title",
                "Dictate to thirty-five","Dictate to 20 USD","Dictate to EUR50","Dictate into Notes for 3",
                "Don't dictate two sentences into Notes","Dictate 2 sentences into Notes then click Save",
                "Dictate two phrases to Notes and dictate one phrase into Title","Dictate two sentences into this field",
                "Dictate two sentences into Notes\n","Dictate two phrases into Notes?"})Route(s,null);
            foreach(string s in new[]{"在标题填入听写两句到备注","在标题输入“听写两句到备注”",
                "Put 'Dictate two sentences into Notes' in Title","Type Dictate two phrases into Notes"})Route(s,null,false);
        }

        static void Joining()
        {
            Check(DictationText.Join(null,"  Meet  Friday.  ")=="Meet  Friday.","first phrase trim");
            Check(DictationText.Join("  Meet  Friday.  ","  Bring  notes!  ")=="Meet  Friday. Bring  notes!","English spacing");
            Check(DictationText.Join("下周开会","请带好资料")=="下周开会请带好资料","Han spacing");
            Check(DictationText.Join("下周开会。","  请带好资料。")=="下周开会。请带好资料。","Chinese punctuation");
            Check(DictationText.Join("会议结束！","Click Save.")=="会议结束！ Click Save.","literal command");
            Check(DictationText.Join("A2","明天见")=="A2 明天见","mixed scripts");
            Check(DictationText.Join("见\U00020000","\U00020001好")=="见\U00020000\U00020001好","supplementary Han");
            Check(DictationText.Join("👩‍💻","☀️")=="👩‍💻 ☀️","emoji boundaries");
            foreach(string invalid in new[]{""," ","\n","A\tB","X\u200bY","\ud800","\udc00","\u0301","停止听写。",
                "Please stop dictating!","Never mind.",new string('x',513)}) {
                Check(DictationText.Join(null,invalid)==null,"invalid initial phrase "+invalid);
                Check(DictationText.Join(invalid,"Next")==null,"invalid first phrase "+invalid);
                Check(DictationText.Join("First",invalid)==null,"invalid second phrase "+invalid);
            }
            Check(DictationText.Join("First",null)==null,"missing second phrase");
            Check(DictationText.Join("Never","mind.")==null,"split cancellation");
            string han=new string('字',256),en=new string('x',256);
            Check(DictationText.Join(han,han)==han+han,"512 contiguous units");
            Check(DictationText.Join(han,han+"字")==null,"contiguous overflow");
            Check(DictationText.Join(en,en.Substring(1))==en+" "+en.Substring(1),"512 units including space");
            Check(DictationText.Join(en,en)==null,"space would overflow");
        }

        static void Fidelity()
        {
            foreach(var text in new[]{"停止听写！","请取消本次听写。","  Stop dictation. ","Please stop!",
                "Friday, cancel dictation.","Never mind.","停止操作","停下","别动","Pause dictation."})
                Check(DictationText.IsHalt(text),"missed dictation stop "+text);
            foreach(var text in new[]{null,"","  ","A\tB","The bus stop is here.","Stop by the store.",
                "取消明天的会议。","Click Save","这周请停止加班","We will stop tomorrow."})
                Check(!DictationText.IsHalt(text),"misclassified dictation stop "+text);
            string max=new string('字',512);
            foreach(string s in new[]{max,new string('x',510)+"\U0001f60a","周五，10:30。请核实！",
                "Meeting   on  Friday, at 9:15.","L'été, Cafe\u0301 & 🍎.","The bus stop is here.","Stop by the store.",
                "不要把标点去掉。","取消明天的会议。","Meeting canceled.","Click Save then close the app.",
                "明天下午三点，改到四点。","\U00020000去散步","🍊","🖐🏾","🇨🇳","晴天 ☀️，Friday!","👩‍💻","👨‍👩‍👧‍👦",
                "1️⃣ ❤️","👍🏽","🧑‍💻","👩🏽‍💻","🧡","🫶","🎉🥳","🦆"})
                Check(DictationText.Final("   "+s+"  ")==s,"literal or Unicode changed "+s+" at U+"+
                    char.ConvertToUtf32(s,0).ToString("X"));
            foreach(string s in new[]{null,""," ","\u3000","\n","\r\nHello","Hi\n","Hello\tworld","A\0B",
                "\ud800","A\udc00","\ud800\ud800","X\u2028Y","X\u2029Y","X\u202eY","\u200b","a\ufeff",
                "\u2066abc\u2069","A\ufffdB","X\uffff","\U0010ffff",max+"A",new string('x',511)+"\U0001f60a",
                "A\u200dB","👩\u200d","👩\u200dA","👩\u200d\ud800","\u200d👩","\ufe0f","X\ufe0f","密\ufe0f码","☀\ufe0f\ufe0f",
                "\u0301"," \u0301X","\u034f","\ue000","A\u00a0B","\u2800","\u3164","\u115f","\u17b4","\u180b",
                "\U0001faff","\U0001fa7d","\U0001fadd","\U0001f6d9",
                "Stop!","  STOP. ","Please stop dictating.","Stop dictation now","Pause dictation.",
                "Cancel","Cancel this dictation.","Never mind!","Undo","Stop listening","Stop typing","Stop, please!",
                "Cancel the current dictation","Don't type","Hello. Stop dictation.","Stop writing now.",
                "停止！","取消。","请停止听写！","请取消本次听写","暂停","暂停听写","停止操作","停","停下",
                "别动","别写了","算了","不要再听写了","结束听写","停下录音","暂停一下","会议在周五，取消听写。","Friday, cancel dictation."})
                Check(DictationText.Final(s)==null,"accepted unsafe content "+s);
        }
        static void Step(DictationText text,string partial,string expected)
        {
            string actual=text.Preview(partial);
            Check(actual==expected,"partial "+partial+" expected "+(expected??"-")+" received "+(actual??"-"));
        }
        static void Stability()
        {
            var en=new DictationText();
            Step(en,"Meet Fr",null);
            Step(en,"Meet Friday","Meet");
            Step(en,"Meet Friday",null);
            Step(en,"Meet Friday at nine","Meet Friday");
            Step(en,"Meet Friday at noon","Meet Friday at");
            Step(en,"Meet Friday at noon.", "Meet Friday at noon");
            Step(en,"Meet Monday at noon",null);
            Step(en,"Meet Friday at noon in Paris",null);
            Step(en,"Meet Friday at noon in Paris today",null);
            Check(DictationText.Final(" Meet Monday at noon. ")=="Meet Monday at noon.","final revision lost");
            foreach(var text in new[]{"放弃当前任务。","放弃这个任务","放弃这一步！","Drop this task","Drop the current task."})
                Check(DictationText.Final(text)==text,"Task interruption changed dictation text: "+text);
            var zh=new DictationText();
            Step(zh,"明天写",null);
            Step(zh,"明天开会","明天");
            Step(zh,"明天开会，上午","明天开会");
            Step(zh,"明天开会，下午","明天开会，");
            Step(zh,"明天开会，下午三点","明天开会，下午");
            Step(zh,"今天改期",null);
            Step(zh,"今天改期到周五",null);
            var comma=new DictationText();
            Step(comma,"Tomorrow, meet at",null);
            Step(comma,"Tomorrow, meet with","Tomorrow, meet");
            Step(comma,"Tomorrow meet with Alice",null);
            Check(comma.Frozen,"comma dropout must prevent an in-flight draft");
            Step(comma,"Tomorrow, meet with Alice",null);
            Step(comma,"Tomorrow, meet with Alice at",null);
            Step(comma,"Tomorrow, meet with Alice at noon","Tomorrow, meet with Alice");
            Check(!comma.Frozen,"exact prefix never resumed after a transient comma");
            Step(comma,"Tomorrow meet with Bob instead",null);
            for(int i=0;i<4;i++)Step(comma,"Tomorrow, meet with Alice at noon for lunch",null);
            Check(comma.Frozen,"word correction resumed drafts");
            var insert=new DictationText();
            Step(insert,"周六上午开会",null);
            Step(insert,"周六上午讨论","周六上午");
            Step(insert,"周六，上午讨论计划",null);
            for(int i=0;i<3;i++)Step(insert,"周六，上午讨论计划安排",null);
            Check(insert.Frozen,"changed punctuation alone authorized a changed prefix");
            Step(insert,"周六上午讨论下周",null);
            Step(insert,"周六上午讨论下周的",null);
            Step(insert,"周六上午讨论下周的安排","周六上午讨论下周");
            foreach(var pair in new[]{new[]{"Pay 1200","Pay 1,200 today"},new[]{"Pay 1,200","Pay 1200 today"},
                new[]{"abc name","a,bd name here"},new[]{"Hello there","Hello. there now"}}) {
                var strict=new DictationText();
                Step(strict,pair[0]+" now",null);
                Step(strict,pair[0]+" here",pair[0]);
                Step(strict,pair[1],null);
                for(int i=0;i<4;i++)Step(strict,pair[0]+" here and now",null);
                Check(strict.Frozen,"a non-comma change was treated as punctuation");
            }
            var retry=new DictationText();
            Step(retry,"Frid",null);
            Step(retry,"Friday",null);
            Step(retry,"Friday",null);
            Step(retry,"Saturday",null);
            Step(retry,"Saturday  afternoon","Saturday");
            Step(retry,"Saturday  afternoon at two","Saturday  afternoon");
            var noisy=new DictationText();
            Step(noisy,"Echo one",null);
            Step(noisy,"Echo\nnew",null);
            Step(noisy,"Echo now",null);
            Step(noisy,"Echo again","Echo");
            Step(noisy,"Stop.",null);
            Step(noisy,"Echo once",null);
            Step(noisy,"Echo once more","Echo once");
            var partials=new[]{new[]{"Can","Can't wait"},new[]{"co","co-author"},new[]{"3","3.14"},
                new[]{"No","Notes"},new[]{"Go here","Gone away"},new[]{"Stop today","Stop tomorrow"}};
            foreach(var pair in partials) {
                var t=new DictationText();
                Step(t,pair[0],null);Step(t,pair[1],null);
            }
            foreach(var pair in new[]{new[]{"记录👍🏻好","记录👍🏽好"},new[]{"记录🇨🇳X","记录🇨🇦Y"},
                new[]{"记录🍏甲","记录🍊乙"},new[]{"记录a\u0301甲","记录a\u0300乙"},
                new[]{"记录☀\ufe0e甲","记录☀\ufe0f乙"},new[]{"记录\U00020001甲","记录\U00020002乙"},
                new[]{"记录👩‍💻甲","记录👩‍🍳乙"},new[]{"记录👨‍👩‍👧‍👦甲","记录👨‍👩‍👦乙"}}) {
                var t=new DictationText();
                Step(t,pair[0],null);Step(t,pair[1],"记录");
            }
            var unicode=new DictationText();
            Step(unicode,"Café  🍊 for",null);
            Step(unicode,"Café  🍊 and","Café  🍊");
            Step(unicode,"Café  🍊 and tea","Café  🍊 and");
        }
        static int Main()
        {
            Routing(); CountedRouting(); Joining(); Fidelity(); Stability();
            Console.WriteLine("{0} dictation routing, transcript and stable prefix checks, {1} failures",checks,failures);
            return failures==0?0:1;
        }
    }
}
