using System;
using System.Globalization;
using System.Threading;

namespace AirPilot
{
    // No workers, window enumeration, UI Automation, microphones or HTTP.
    internal static class TransferRequestTests
    {
        static int accepted,refused,ordinary;

        static void Pair(string text,string source,string destination)
        {
            TransferRequest r;
            if(!TransferRequest.PairedIntent(text) || !TransferRequest.Recognize(text,out r) ||
                r==null || !r.Paired || !r.Outbound || r.Kind!=TransferKind.Replace ||
                r.Source!=source || r.Destination!=destination || TransferRequest.CanClarifyCopy(text))
                throw new Exception("Incorrect paired copy: "+text);
            accepted++;
        }

        static void Reject(string text)
        {
            TransferRequest r;
            if(!TransferRequest.PairedIntent(text) || !TransferRequest.Recognize(text,out r) ||
                r!=null || TransferRequest.CanClarifyCopy(text))
                throw new Exception("Expected local refusal without a picker: "+text);
            refused++;
        }

        static void Ordinary(string text,bool? outbound=null)
        {
            TransferRequest r;
            if(TransferRequest.PairedIntent(text) || TransferRequest.Recognize(text,out r)!=outbound.HasValue ||
                (outbound.HasValue && (r==null || r.Paired || r.Outbound!=outbound.Value)))
                throw new Exception("Existing command changed: "+text);
            ordinary++;
        }

        static int Main()
        {
            try { Check();return 0; }
            catch(Exception e) {
                Console.Error.WriteLine(e.GetType().Name+" "+e.Message.Replace("\0","\\0"));
                return 1;
            }
        }

        static void Check()
        {
            Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("tr-TR");
            const string zh="把代号复制到配对窗口的备注";
            const string en="Copy Code to Notes in the paired window";
            Pair(zh,"代号","备注");
            Pair("请把当前窗口的代号拷贝到已配对的窗口里的备注。","代号","备注");
            Pair("将项目编号复制到配对的窗口的标题","项目编号","标题");
            Pair(en,"Code","Notes");
            Pair("Please copy the Ticket ID from this window into the Case Notes in the paired window.",
                "Ticket ID","Case Notes");
            Pair("COPY CODE TO TITLE IN PAIRED WINDOW.","CODE","TITLE");
            Pair("Copy File_ID from the current window to Record ID in the paired window","File_ID","Record ID");

            foreach(var text in new[] {
                "不要"+zh,"别"+zh,"已取消"+zh,zh+"然后保存",zh+"并发送",zh+"或标题",zh+"但别写入",
                zh+"？","把代号追加到配对窗口的备注","从配对窗口的代号复制到备注",
                "把密码复制到配对窗口的备注","把代号复制到配对窗口的密码","把它复制到配对窗口的备注",
                "把代号复制到配对窗口","把代号复制到配对窗口的","复制到配对的那个窗口",
                zh+"吗",zh+"还是标题",zh+"等等","把代号复制到上一个窗口的备注",
                "把代号复制到未配对窗口的备注","把代号复制到配队窗口的备注","把代号复制到配对应用的备注",
                "把代号复制到配对窗口和另一个窗口的备注","把另外一个窗口的代号复制到配对窗口的标题",
                "把代号复制到配\u200b对窗口的备注","把代号复制到配对窗\n口的备注","把代号复制到配对窗口的备\u202e注",
                "在备注填入「蓝色」然后"+zh, zh+"然后在标题填入「同意」",
                "Do not "+en,"Don't "+en,"Never "+en,en+" and save",en+" then click Save",en+"?",
                "Copy Code and Title to Notes in the paired window","Copy Code to Notes or Title in the paired window",
                "Copy File_No from the current window to Record ID in the paired window",
                "Copy Password to Notes in the paired window","Copy Code to API key in the paired window",
                "Copy Code to Address bar in the paired window","Copy #3 to Notes in the paired window",
                "Copy Code into it in the paired window","Copy that to Notes in the paired window",
                "Copy Code from the paired window to Notes","Copy Code to Notes in a paired window",
                "Copy Code to Notes in the paired windows","Copy Code to Notes in the pair window",
                "Copy Code to Notes in the unpaired window","Copy Code to Notes in the paired app",
                "Copy Code to Notes in the linked window","Copy Code to Notes in the pared window",
                "Copy code denotees in the paired window.","Copy Code to Notes in the previous window",
                "Copy anything to Notes in the paired window","Copy Code to any field in the paired window",
                "Copy Code to Notes in the paired","Append Code to Notes in the paired window",
                "Copy Code from another window to Notes in the paired window",
                "Copy Code to Notes in the other window and the paired window",
                "Fill Notes with \"hello\" then "+en,en+" then fill Notes with \"approved\"",
                "Copy Code to Notes in the pa\u200bired window","Copy Code to Notes in the pai\0red window",
                "Copy Code to Notes in the paired\twindow","Copy Code to Notes in the paired-wi ndow",
                "Copy Code to "+new string('A',49)+" in the paired window",en+new string(' ',201)
            })Reject(text);

            Ordinary("把代号复制到另一个窗口的备注",true);
            Ordinary("Copy Code to Notes in another window",true);
            Ordinary("Copy Repair Date to Notes in another window",true);
            Ordinary("Copy Code from the browser to Notes",false);
            Ordinary("把浏览器的代号填入备注",false);
            foreach(var text in new[] { "Switch back to the previous window","切回上一个窗口，然后高亮备注",
                "改填标题","Use Title instead","Fill Notes with a pair of shoes","在备注填入配对成功",
                "Fill Notes with “"+en+"”.","在备注填入「"+zh+"」。","Type \"paired window\"",
                "Dictate two sentences into Notes","勾选这个选项",null,"" })Ordinary(text);
            var first=new Node { Name="Code" };
            var alias=new Node { Name="代号：" };
            if(TransferRequest.Unique(new[]{first},"代号")!=first ||
                TransferRequest.Unique(new[]{first,alias},"Code")!=null)
                throw new Exception("Alias collision did not block the paired source.");
            Console.WriteLine("Paired copy OK. Explicit {0}, local refusals {1}, ordinary {2}, alias checks 2.",
                accepted,refused,ordinary);
        }
    }
}
