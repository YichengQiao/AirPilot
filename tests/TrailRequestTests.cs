using System;
using System.Linq;
using AirPilot;

internal static class TrailRequestTests
{
    static int count;
    static void Check(bool ok,string text)
    {
        if(!ok)throw new Exception("Unexpected trail result for “"+text+"”");
        count++;
    }
    static void Request(string text,params string[] names)
    {
        TrailRequest result;
        Check(TrailRequest.Parse(text,out result) && result!=null && result.Names.SequenceEqual(names),text);
    }
    static void Route(bool refuse,params string[] requests)
    {
        foreach(var text in requests) {
            TrailRequest result;
            Check(TrailRequest.Parse(text,out result)==refuse && result==null,text);
        }
    }
    static void Control(string expected,params string[] controls)
    {
        foreach(var text in controls)Check(TrailRequest.Control(text)==expected,text);
    }
    static int Main()
    {
        try {
            TrailRequest heard;
            Check(TrailRequest.Parse("代我填写表单。",out heard,true) && heard!=null && heard.Names.Length==0,
                "Speech-only homophone for read-only form guide");
            Route(false,"代我填写表单。");
            Check(!TrailRequest.Parse("代我填写表单，然后发送",out heard,true) || heard==null,"No inferred actions");
            Check(TrailRequest.Control("and guide.",true)=="end" && TrailRequest.Control("and guide.")==null,
                "An acoustic substitution can only close a spoken guide");
            Check(TrailRequest.Control("And guide me to Save.",true)==null,"No compound speech");
            foreach(string s in new[]{"带我填写表单","带我填表","一步步教我填这张表","请一步一步带我填写这份表单。",
                "带 我 填 表。","一步步，教我填这张表。","Walk me through this form","PLEASE walk me through the form.",
                "Guide me through filling out this form, step by step.","Show me how to fill in this form."})Request(s);
            Request("依次标注标题、备注和保存","标题","备注","保存");
            Request("请依次标注，标题，备注，以及保存。","标题","备注","保存");
            Request("依次，标注「标题」输入框和「备注」字段。","标题","备注");
            Request("把标题和备注圈出来","标题","备注");
            Request("请把标题输入框和保存按钮都圈起来。","标题","保存");
            Request("从标题画箭头到备注","标题","备注");
            Request("从标题，画箭头，到备注。","标题","备注");
            Request("从「标题」画一条箭头指向「备注」。","标题","备注");
            Request("从标题到备注画箭头","标题","备注");
            Request("Show me Title, Notes and Save in order","Title","Notes","Save");
            Request("Show me, Title, Notes, and Save, in order.","Title","Notes","Save");
            Request("Show me Title, Notes and Save. In order.","Title","Notes","Save");
            Request("Draw an arrow from Title to Notes","Title","Notes");
            Request("Draw an arrow, from the Title field, to the Save button.","Title","Save");
            Request("Circle Title and Notes","Title","Notes");
            Request("Circle “Case ID” and \"ID-78\"","Case ID","ID-78");
            Request("Circle the “Title” field and the ‘To-do’ checkbox.","Title","To-do");
            Request("Highlight Name, Email, Status, Priority, Pin and Save.","Name","Email","Status","Priority","Pin","Save");
            Request("依次标注 Title、备注 和 Save。","Title","备注","Save");
            Route(true,"依次标注标题","依次标注","依次标注标题、标题","依次标注标题、密码","把标题和备注圈出来并提交",
                "不要依次标注标题和备注","从标题画箭头到","从标题画箭头到备注和保存","从标题画箭头到备注，然后点击保存",
                "从标题画箭头到备注并写入甲","把标题和备注圈出来再填入乙","Circle Title\nand Notes","Walk\tme through this form",
                "带我填表并提交","带我填表，标题填入甲","依次标注标题、点击保存","依次标注标题、\u202e备注",
                "Walk me through this form and save","Do not circle Title and Notes","Show me Title in order",
                "Circle Title and title","Circle Title and the Title field","Circle it and Notes",
                "Circle Title or Notes","Circle Title and","把标题或者备注圈出来",
                "Circle A, B, C, D, E, F, G","Circle Title,,Notes","Circle Name and Password",
                "Draw an arrow from Title","Draw an arrow from Title to Notes and click Save",
                "Show me Title, Notes and click Save in order","Circle Title and Notes\n","Circle A and "+new string('B',65));
            Route(false,null,"","高亮标题","圈出绿色三角形","点击保存","标题输入框在哪里？","从标题到备注","复制标题到备注",
                "在标题填入带我填表","把标题改成把标题和备注圈出来","在标题填入 A，然后在备注填入 B","把标题和备注复制到正文",
                "把纯文本文档的正文填入浏览器的备注","把标题填入备注","如何填写这张表？",
                "Show me Title","Highlight Title","Circle the green triangle","Show me what changed and why",
                "Highlight “Save and Close”","Show me \"Last name, first name\"","圈出「研究和开发」",
                "Fill Title with Circle Title and Notes","Fill Title with A, then fill Notes with B",
                "Click Save","Stop","Draw an arrow to Notes","Walk me through this code","Where is the Save button?");
            Control("next","下一步","下一个","Next.","Next step","Go to the next step.");
            Control("back","上一步","返回上一个","Back.","Go back","Previous step");
            Control("first","回到第一步","重新开始","从头开始","Restart","Start over.","Back to the first step","Go back to step one");
            Control("end","结束指引","退出引导","停止指引","End the guide","Stop this walkthrough.","Finish the tour");
            Control("1","第一步","Step one");Control("2","第二个","第 2 步","Go to step two");
            Control("3","跳到第三步","Third step");Control("4","第4项","Step 4.");
            Control("5","第五个","The fifth one.");Control("6","第六步","Go to the 6th step");
            Control(null,null,"","停止","别动","暂停","取消","stop","Stop!","Cancel","第几个","第七步","step 7",
                "去下一步再保存","Next and save","Go back and click Submit","Next\nstep","第\u200b二步","Press Next");
            Console.WriteLine("PASS "+count+" bilingual trail requests, local refusals, ordinary commands and navigation");
            return 0;
        } catch(Exception e) { Console.Error.WriteLine(e);return 1; }
    }
}
