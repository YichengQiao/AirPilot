using System;
using System.Globalization;
using System.Threading;

namespace AirPilot
{
    internal static class WatchRequestTests
    {
        static int accepted, refused, passed;

        static void Accept(string text,string source,string destination)
        {
            WatchRequest r;
            if(!WatchRequest.Recognize(text,out r) || r==null || r.Source!=source || r.Destination!=destination)
                throw new Exception("Expected "+source+" -> "+destination+" for "+text);
            accepted++;
        }

        static void NoPlan(string text,bool handled)
        {
            WatchRequest r;
            if(WatchRequest.Recognize(text,out r)!=handled || r!=null)
                throw new Exception((handled?"Expected local refusal: ":"Unrelated request intercepted: ")+text);
            if(handled)refused++;else passed++;
        }

        static void Main()
        {
            // UI locale must not influence English case folding or overwrite label case.
            Thread.CurrentThread.CurrentCulture=new CultureInfo("tr-TR");
            Accept("等代号变化后，把新值填入备注","代号","备注");
            Accept("代号变化后把新代号填入备注","代号","备注");
            Accept("When Code changes, put the new value in Notes","Code","Notes");
            Accept("After the code changes, copy the new code to Notes","code","Notes");
            Accept("  Please WHEN the Ticket ID changes, copy the new ticket id to the Case Notes. ","Ticket ID","Case Notes");
            Accept("After Status changes put the new value into the Review Summary","Status","Review Summary");
            Accept("Once Name changes, write the new name in Display_Name!","Name","Display_Name");
            Accept("等订单编号变化后，将新的订单编号复制到说明。","订单编号","说明");
            Accept("请等到项目名称更新后, 把新值写入标题","项目名称","标题");
            Accept("代号有变化后把新值填入备注","代号","备注");
            Accept("等 Code 变化后，把新值填入 Notes。","Code","Notes");
            Accept("当前价格变化后把新值填入报价","当前价格","报价");

            foreach(var text in new[] {
                "When Code changes, put the new Title in Notes", "When Code changes, put it in Notes",
                "When Code changes, put the new value and Notes", "When Code changes, put the new value in Code",
                "After Code changes, copy the new code to the cOdE", "When Code changes, put the new value in",
                "After Code changes, put the new value in Notes or Title", "After Title or Code changes, put the new value in Notes",
                "When Code and Status changes, put the new value in Notes", "When Code changes, put the new value in Notes and Title",
                "After Code changes, put the new value in Notes in another window",
                "When the browser Code changes, put the new value in Notes",
                "When Code changes, put the new value in the text document",
                "When Code changes, do not put the new value in Notes", "If Code changes, never write the new value to Notes",
                "When Code changes, put the new value in Notes then click Save",
                "Click Change code in 4s then when Code changes, put the new value in Notes",
                "点击四秒后换代号然后等代号变化后把新值填入备注",
                "After Code changes, read the new value and copy it to Notes",
                "When Code changes, the new value in Notes", "When Code changes, change Notes to the new value",
                "Code changes, place the new value in Notes", "When Code changes, put the new value in Notes without asking",
                "Copy the new value to Notes when Code changes", "When Code changes, append the new value to Notes",
                "When Code changes, put the new value in Notes\nClick Save", "When Code changes, put the new value in Note\u200bs",
                "When #3 changes, put the new value in #2", "When Password changes, put the new value in Notes",
                "When Code changes, put the new value in Notes, not Title", "Wait for Code to change and fill Notes with the result",
                "When Code changes, copy the new value to "+new string('x',210),
                "等代号变化后，把新标题填入备注", "等代号变化后把原值填入备注", "等代号变化后把新值填入代号",
                "等代号变化后，把新值填入备注或标题", "等代号和状态变化后，把新值填入备注",
                "代号变化后把新值填入另一个窗口的备注", "等浏览器的代号变化后把新代号填入备注",
                "等代号变化后把新值填入备注然后点击保存", "等代号变化后把新值填入备注并提交",
                "等代号变化后不要把新值填入备注", "不要等代号变化后把新值填入备注", "代号变化后把新值追加到备注",
                "等代号未变化后把新值填入备注", "代号变化后，把新值到备注", "等代号变化后将备注设置为新代号",
                "等代号变化后，把新值填入", "等代号变化后填入备注", "等验证码变化后把新值填入备注",
                "等代号变化后，把新值填入备注；把新值填入标题", "等代号变化后，把新值填入备注，别保存"
            })NoPlan(text,true);

            foreach(var text in new[] {
                null, "", "  ", "Watch Title to change", "Wait for the Code to change and read the new value",
                "After the code changes, read the new code", "After the Code changes, tell me the new value.",
                "Watch Save Count to change", "After Save Count changes, read the new Save Count",
                "等代号变化后，读出新代号", "等标题变化后，读出新值", "等保存次数变化后告诉我新值",
                "Click Change code in 4s", "点击四秒后换代号", "Change code in 4s", "Set a timer for four seconds",
                "Fill Notes with Blue", "Copy Title from another window to Notes", "在备注填入变化通知",
                "Fill Notes with changes after May", "Fill Notes with changes, please", "在备注填入系统更新等内容",
                "Fill Notes with “When Code changes, put the new value in Notes”",
                "在备注填入「等代号变化后，把新值填入备注」", "Change to Green", "Next tab", "取消"
            })NoPlan(text,false);
            Console.WriteLine("Watch requests OK. Accepted {0}, refused locally {1}, unrelated {2}.",accepted,refused,passed);
        }
    }
}
