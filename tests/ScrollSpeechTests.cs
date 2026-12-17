using System;

namespace AirPilot
{
    static class ScrollSpeechTests
    {
        static int checks,failures;
        static void Check(bool ok,string reason)
        {
            checks++;
            if(!ok) { failures++;Console.WriteLine("FAIL "+reason); }
        }
        static void Route(string request,string expected,bool owned=true)
        {
            string name;
            bool hit=ScrollSpeech.Parse(request,out name);
            Check(hit==owned && name==expected,"route "+request+" -> "+hit+" / "+(name??"<null>"));
        }
        static void Routing()
        {
            foreach(string s in new[]{"开始语音滚动","开启语音滚动","语音滚动","请启动语音滚动模式。",
                "打开语音滚动","启用语音滚屏！","请帮我开始语音控制滚动","进入语音滚动模式",
                "Start voice scrolling","Start voice scrolling.","Please, enable voice scrolling!",
                "Voice scroll","Turn on voice scrolling mode","Begin voice-controlled scrolling"})Route(s,"");
            foreach(string s in new[]{"语音滚动项目列表","开启语音滚动项目列表","请语音滚动：项目列表。",
                "在项目列表里开启语音滚动","请在项目列表中开始语音滚动","语音滚动「项目列表」"})Route(s,"项目列表");
            foreach(string s in new[]{"Voice scroll Item list","Start voice scrolling in Item list",
                "Please start voice scrolling on the Item list.","Voice scroll: Item list","Voice scroll \"Item list\"",
                "Enable voice scrolling for the Item list"})Route(s,"Item list");
            Route("Voice scroll To-do list 2","To-do list 2");
            Route("语音滚动待办列表 3","待办列表 3");
            Route("Voice scroll Café orders","Café orders");
            Route("Voice scroll 项目列表","项目列表");
            Route("语音滚动页面","页面");
            Route("Voice scroll the page","page");
            Route("Start voice scrolling on the whole page","whole page");
            foreach(var name in new[]{"页面","网页","整页","整个网页","Page","WHOLE PAGE","Web page","Entire page"})
                Check(ScrollSpeech.WholePage(name),"page command "+name);
            foreach(var name in new[]{null,"","网页列表","Page 2","Page settings","Item list","The page button"})
                Check(!ScrollSpeech.WholePage(name),"ambiguous page command "+name);
            foreach(string s in new[]{
                "停止语音滚动","不要开始语音滚动","先别开启语音滚动","开始语音滚动吗","开始语音滚动？",
                "语音滚动这个列表","语音滚动到第二项","语音滚动列表和页面","语音滚动列表或页面","语音滚动向下",
                "语音滚动项目列表一直往下滚动","语音滚动，点击保存","开启语音滚动再选择项目","语音滚动列表并输入 A",
                "点击保存，然后开启语音滚动","输入 X 然后开始语音滚动","语音滚动#3","语音滚动 3","开始语音滚动：",
                "语音滚动\r\n项目列表","开始语\u200b音滚动","开启语音滚动\0","语音滚动项目\u202e列表","开始语音滚动。下一步",
                "Don't start voice scrolling","Never enable voice scrolling","Disable voice scrolling","Voice scroll here",
                "Start voice scrolling down","Start voice scrolling in","Start voice scrolling in the","Voice scroll #3",
                "Voice scroll 123","Voice scroll it","Voice scroll this list","Voice scroll Item list and Title",
                "Voice scroll Notes or Body","Voice scroll Item list then click Apply","Start voice scrolling?",
                "Click Save then start voice scrolling","Fill Notes with X and enable voice scrolling","Voice scroll: ",
                "Start voice scrolling. Then click Yes.","Voice scroll Item list\n","Start vo\u200bice scrolling",
                "Start voice\tscrolling","Voice scroll "+new string('z',200),"Voice scroll Item list; press OK",
                "Could you start voice scrolling?","Voice scrolling is enabled","I want to start voice scrolling."})
                Route(s,null);
            foreach(string s in new[]{null,"","  ","向下滚动","向上翻页","滚动3格","滚动列表，找到并点击项目 7",
                "滚动项目列表找到并点击语音滚动","点击语音滚动按钮","高亮“开始语音滚动”","语音滚动按钮在哪里？",
                "在备注里填入开始语音滚动","在标题里输入“语音滚动项目列表”","追加语音滚动","把正文改成开启语音滚动",
                "填写「点击保存然后开启语音滚动」","开启语音识别","语音听写到标题","继续","暂停","停止",
                "Scroll down","Scroll up 4 steps","Scroll the list to find and click Item 17",
                "Scroll to find and click Voice scrolling","Click Start voice scrolling","Where is the Voice scroll button?",
                "Fill Notes with Start voice scrolling","Type Voice scroll Item list","Set Title to Voice scrolling",
                "Append \"Start voice scrolling then stop\" to Notes","Fill Notes with \"Save then start voice scrolling\"",
                "Start dictating into Title","Voice input","voice scrollable","Invoice scroll","Resume","Stop"})
                Route(s,null,false);
        }
        static void Expect(string answer,bool partial,bool single,params string[] phrases)
        {
            foreach(string s in phrases) {
                string p=ScrollSpeech.Control(s,true),f=ScrollSpeech.Control(s,false);
                Check(p==(partial?answer:null),"partial "+s+" -> "+p);
                Check(f==answer,"final "+s+" -> "+f);
                Check(ScrollSpeech.SingleStep(s)==single,"count "+s);
            }
        }
        static void Movement()
        {
            Expect("down",true,false,"向下滚动","往下滚","请向下滚动。","向下滚动列表","向下滚动，慢一点",
                "向下滚动, 慢一点。","向 下 滚 动 ！","向下滚动列表一直往下滚动。","请向下滚动列表，一直向下滚动！",
                "Scroll down","Please scroll down.","SCROLL DOWN THE LIST","Scroll down the page",
                "Scroll down the page, please.","Scroll down a little more slowly.","Please , scroll down!","Scroll down,please.");
            Expect("up",true,false,"向上滚动","往上滚动列表","向上翻页","往上滚动页面，快一点！",
                "向上滚动列表一直往上滚动。","请向上滚动，慢一点。","Scroll up","Please, scroll up!",
                "Scroll up the list","Scroll up the page");
            Expect("down",true,true,"向下滚动一点","向下滚动一些","向下滚动一下","往下滚一点点","向下滚动列表一点儿。",
                "Scroll down a little","Scroll down a little further","Scroll down a little more",
                "Scroll down the page a little","Scroll down the page a little more.","Scroll down a bit, please.",
                "Scroll down a little bit","Scroll down the page a little bit more.");
            Expect("up",true,true,"向上滚动一下","向上滚动一小段","向上滚动，一点点","Scroll up a little more",
                "Scroll up the page a little further","Scroll up the page a little more.","Scroll up a bit farther");
            Expect("down",false,false,"向下","往下","下滚","下翻页","再向下滚动","Down","Go down","Keep scrolling down",
                "Keep going down","继续向下","滚动向下");
            Expect("up",false,false,"向上","往上","上滚","继续往上滚动","Up","Move up","Continue scrolling up","滚动向上");
            Expect("up",false,true,"往上一点","再向上滚动一些","Go up a bit");
            Expect("down",false,true,"向下一些","Down a little more");
        }
        static void OtherControls()
        {
            Expect("stop",true,false,"停，停！","停止停止","停下，停下，停下。","Stop stop","Stop, stop!","Stop. Stop. Stop!");
            Expect(null,false,false,"不要停，停","Stop, stop then click","Don't stop stop","Scroll down then stop");
            Expect("stop",true,false,"停","停止","停下","停下来","别动","取消","停止滚动","停止语音滚动！",
                "退出语音滚动模式。","Stop.","Please stop!","Stop scrolling","Cancel","End voice scrolling");
            Expect("pause",true,false,"暂停","暂停一下","暂停滚动。","停一下","Pause","Pause scrolling, please.");
            Expect("pause",false,false,"等一下","先暂停","停一会儿","Hold on","Wait","Pause for a moment.");
            Expect("resume",false,false,"继续","继续滚动","恢复","恢复滚动","请接着滚","Continue","Resume!",
                "Resume scrolling","Continue scrolling","Keep scrolling","Keep going");
            Expect("slower",false,false,"慢一点","请慢一些","再慢一点儿","滚动慢点","减速","减慢滚动速度",
                "Slower","Please slow down","Slow it down","Scroll slower","A little slower","Decrease the speed","Scroll more slowly.");
            Expect("faster",false,false,"快一点","快点","再快一点","加速","加快一点","加快滚动速度","速度调快一点",
                "Faster","A bit faster","Speed up","Speed it up","Scroll faster","Increase the scrolling speed.","Scroll more quickly.");
        }
        static void Rejections()
        {
            Expect(null,false,false,null,"","   ","下","上","请","滚动","语音滚动","开始语音滚动","向下滚动吗",
                "别滚动","不能向下滚动","不要向上滚动","请不要停","先别暂停","不要继续","别快一点","不要加速",
                "向下滚动一下然后点击","向下滚动，暂停","向下滚动列表一直往上滚动。","向上滚动继续往下滚动",
                "往下滚动，不对","向上滚动然后向下滚动","向下滚动并点击保存","向下滚动列表到末尾","向下滚动三格",
                "向下滚动，慢一点，快一点","语音提示是向下滚动","请问向下滚动？","我刚才说继续","此处应该暂停",
                "向下滚动\r","向下\n滚动","向下\u200b滚动","向下滚动，","向下滚动……","向下滚动。停止。",
                "Click Save","Voice scroll Item list","Scrolling down","I said scroll down","It is scrolling up",
                "Don't scroll down","Please do not scroll up.","Never scroll down the page","Not faster",
                "Don't stop","Do not pause","do not continue","We should resume","It is faster","Go up?",
                "Scroll down the page a little more and click Save","Scroll down a little bit then stop",
                "Scroll down then up","Scroll down and keep scrolling up","Scroll up, scroll down","Scroll up or down",
                "Scroll down the list to the last row","Scroll down until I say stop","Scroll down the list and",
                "Scroll down a little more, no.","Scroll down, don't","Scroll down 3 steps","Scroll down the",
                "Scroll down a","Scroll down the page a","Scroll down the page a little m","Scroll do","Upstairs",
                "scroll down,","Scroll down?","Scroll down! Stop.","\tScroll down","Scroll\0 down","Scroll\u202e down",
                "slow up","speed down","increase it","Stopwatch","A bit","a little","一点","请快一点然后点击",
                "Stop and type X","Pause, then resume","Continue, please press Save","Speed up, then scroll down");
        }
        static int Main()
        {
            Routing();Movement();OtherControls();Rejections();
            Check(ScrollSpeech.Pace("向上滚动，慢一点。")==-1 && ScrollSpeech.Pace("向下滚动快一点")==1,
                "Qualified Chinese direction lost its pace");
            Check(ScrollSpeech.Pace("Scroll down a little more slowly.")==-1 &&
                ScrollSpeech.Pace("Scroll down a little more.")==0,"English distance vs speed");
            Check(ScrollSpeech.Pace("快一点然后点击保存")==0 && ScrollSpeech.Pace("Slow down")==0,
                "No direction qualifier outside a complete movement");
            Console.WriteLine("{0} bilingual voice scroll checks, {1} failures",checks,failures);
            return failures==0?0:1;
        }
    }
}
