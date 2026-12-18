using System;
using System.Globalization;
using System.Threading;

namespace AirPilot
{
    static class CheckboxRequestTests
    {
        static int accepted,refused,ordinary;
        static void Expect(string request,bool reserved,string expected=null,bool on=false)
        {
            string label;
            bool desired;
            bool parsed=CheckboxRequest.Parse(request,out label,out desired);
            if(parsed!=reserved || label!=expected || desired!=on)
                throw new Exception("Unexpected checkbox route for ["+request+"]: "+parsed+" / "+(label??"<none>")+" / "+desired);
            if(!parsed)ordinary++;
            else if(label==null)refused++;
            else accepted++;
        }

        static void Main()
        {
            Thread.CurrentThread.CurrentCulture=new CultureInfo("tr-TR");
            string label;
            bool on;
            if(!CheckboxRequest.JoinedPreview("Check Pin.","Checkpin.") ||
                !CheckboxRequest.JoinedPreview("Uncheck Auto-sync","uncheckauto-sync") ||
                CheckboxRequest.JoinedPreview("Check Pin.","Checkpan.") ||
                CheckboxRequest.JoinedPreview("Check Pin.","Uncheckpin.") ||
                CheckboxRequest.JoinedPreview("Check all","Checkall") ||
                CheckboxRequest.JoinedPreview("Checkpin.","Check pin.") ||
                (CheckboxRequest.Parse("Checkpin.",out label,out on) && label!=null))
                throw new Exception("Joined checkbox preview was executable or matched a different target.");
            foreach(var text in new[]{"取消勾选置顶。","请取消选中「置顶」","取 消 勾 选 置 顶","取消勾选Pin"})
                if(!CheckboxRequest.UncheckAfterCancel(text))throw new Exception("Missing continuation: "+text);
            foreach(var text in new[]{null,"取消","勾选置顶","取消并保存","取消勾选置顶并保存","Uncheck Pin","取消勾选这个选项"})
                if(CheckboxRequest.UncheckAfterCancel(text))throw new Exception("Unexpected continuation: "+text);
            foreach(var text in new[]{"勾选置顶","选中置顶","请帮我勾选置顶。","请，勾选「置顶」复选框！",
                "帮我选中 置顶 复选框","勾 选 置 顶","麻烦你勾选“置顶”","勾选置顶选项"})Expect(text,true,"置顶",true);
            foreach(var text in new[]{"取消勾选置顶","取消选中置顶","请取消勾选置顶复选框。","取 消 勾 选 置 顶",
                "请帮我取消选中「置顶」复选框"})Expect(text,true,"置顶");
            foreach(var text in new[]{"Check Pin","Please check Pin.","Check the Pin checkbox, please.",
                "CHECK the Pin check box!","Check 'Pin'","Check the “Pin” box","Please, check Pin.","Check Pin for me, please."})
                Expect(text,true,"Pin",true);
            foreach(var text in new[]{"Uncheck Pin","Please uncheck the Pin checkbox.","UN-CHECK Pin",
                "Un check the Pin check box","Uncheck the \"Pin\" checkbox, please."})Expect(text,true,"Pin");
            Expect("Check the Project ID checkbox",true,"Project ID",true);
            Expect("勾选 自动换行",true,"自动换行",true);
            Expect("取消勾选 版本 B7",true,"版本 B7");
            Expect("Check Grid_2",true,"Grid_2",true);
            Expect("Uncheck Auto-sync",true,"Auto-sync");
            Expect("CHECK PIN",true,"PIN",true);
            Expect("勾选"+new string('甲',64),true,new string('甲',64),true);

            foreach(var text in new[]{
                "勾选","选中","取消勾选","勾选复选框","勾选它","勾选这个选项","选中全部","勾选第二个","勾选第3项",
                "勾选置顶吗？","请不要勾选置顶","别勾选置顶","勿取消选中置顶","禁止勾选置顶","不要“勾选置顶”",
                "勾选置顶或同步","选中置顶和同步","勾选置顶并保存","取消勾选置顶后点击保存","勾选“置顶并保存”",
                "点击保存然后勾选置顶","点击保存后勾选置顶","点击保存并自动勾选置顶","勾选一个选项","选中两个复选框",
                "请在标题填入 A，然后取消勾选置顶","在备注填入“请检查”，再勾选置顶",
                "勾选另一个窗口的置顶","勾选浏览器里的置顶","选中#12","勾选置顶！取消勾选置顶",
                "Check","Uncheck","Check the checkbox","Check this box","Check it","Check both","Check 12",
                "Check a box","Check two","Check the second one","Check Pin?","Check Pin and Sync","Check Pin or Notes","Check Pin then Save",
                "Please don't check Pin","Don't uncheck Pin","Do not check Pin.","Never check Pin","Don’t “check Pin”",
                "Uncheck Pin, not Sync","Check Pin twice","Check Pin in another window","Check Pin if possible",
                "Click Save, then check Pin","Click Save; after that check Pin","Click Save and now check Pin",
                "Click Check then uncheck Pin","Fill Title with Red then check Pin",
                "Type “Check Pin”, then uncheck Sync","Click Save and please don't check Pin","Check Pin, then click Save",
                "Check \"Pin and Sync\"","Check “Pin","Check Pin”","Check Pin\n","Check\nPin","Ch\u200beck Pin",
                "Ｃｈｅｃｋ Pin","勾\u200b选置顶","勾选置\u202e顶","选中置顶\ud800","Check P\u0456n","Check Pin\ufe0f",
                "Check P\u0000in","Check "+new string('a',65),"勾选"+new string('甲',193)})Expect(text,true);

            foreach(var text in new[]{null,"","  ","停止","Cancel","切换开关置顶","切换它","Toggle Pin","Toggle it",
                "点击检查","Click Check","Click the Check button","Highlight Check","Where is the Check button?",
                "Where is the Pin checkbox?","Show me the check box","选第二个","切换窗口","语音开关 置顶",
                "开始语音开关","Voice toggle Pin","Please start voice toggle for the Pin checkbox.",
                "听写到备注","Dictate two phrases into Notes","听写到勾选","Dictate to Check",
                "在备注填入勾选置顶","备注输入取消选中置顶","填写「勾选置顶然后点击保存」","改成勾选置顶",
                "在这里填入取消勾选置顶","填入请不要勾选","Fill Notes with Check Pin","Set Notes to Uncheck Pin",
                "Type Check Pin here","Change to Check Pin","Fill Notes with “Check Pin then save”",
                "Fill Notes with “Don't check Pin”","点击保存然后在备注填入「勾选置顶」","在标题填入 Plan，然后在备注填入 Friday"
            })Expect(text,false);
            Console.WriteLine("Checkbox requests: {0} explicit, {1} locally refused, {2} routed elsewhere.",accepted,refused,ordinary);
        }
    }
}
