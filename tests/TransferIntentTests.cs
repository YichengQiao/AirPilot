using System;
using System.Globalization;
using System.Threading;

namespace AirPilot
{
    internal static class TransferIntentTests
    {
        static int parsed, refused, guided, unrelated, redirects;

        static void Direction(string text,string source,string destination,TransferKind kind=TransferKind.Replace,
            bool outbound=false)
        {
            TransferRequest request;
            if(!TransferRequest.Recognize(text,out request) || request==null || request.Source!=source ||
                request.Destination!=destination || request.Kind!=kind || request.Outbound!=outbound ||
                TransferRequest.CanClarifyCopy(text))
                throw new Exception("Wrong transfer direction: "+text);
            parsed++;
        }

        static void NoDirection(string text,bool local,bool picker)
        {
            TransferRequest request;
            if(TransferRequest.Recognize(text,out request)!=local || request!=null ||
                TransferRequest.CanClarifyCopy(text)!=picker)throw new Exception("Unexpected routing: "+text);
            if(picker)guided++;else if(local)refused++;else unrelated++;
        }

        static void RedirectCheck(string text,bool pending,bool intercepted,string expected=null)
        {
            string label;
            if(TransferRequest.Redirect(text,out label,pending)!=intercepted || label!=expected)
                throw new Exception("Wrong destination reply (pending="+pending+"): "+text+" => "+label);
            redirects++;
        }

        static void DestinationReply(string text,string label)
        {
            RedirectCheck(text,true,true,label);
            // After cancellation, the very same utterance cannot start a job.
            RedirectCheck(text,false,true);
        }

        static void CheckRedirects()
        {
            foreach(var text in new[]{"改到标题","改成写到标题","改填标题","写到标题里",
                "请改到标题。","请帮我改到标题字段！","改为写到标题输入框里","帮我改填到标题文本框"})
                DestinationReply(text,"标题");
            DestinationReply("改到项目编号","项目编号");
            DestinationReply("改到周报","周报");
            foreach(var text in new[]{"Use Title instead","Put it in Title instead","Copy to Title instead",
                "Please use the Title field instead.","PUT IT INTO THE Title FIELD INSTEAD!",
                "Copy it to the Title field instead.","Use the Title, instead."})
                DestinationReply(text,"Title");
            DestinationReply("use the Ticket ID field instead","Ticket ID");
            DestinationReply("Put it in Case Notes instead.","Case Notes");

            foreach(var text in new[] {
                "改到","请别改到标题","不要写到标题里","不要改成写到标题","改到标题或备注","改到标题和备注",
                "改到标题并提交","改到标题然后选择保存","点击保存然后改到标题","改到标题里再点一下保存",
                "改到密码","改到地址栏","改到另一个窗口的标题","改到浏览器的标题","写到这里","写到那个字段里",
                "改到标题？","改到字段","改到#2","写到里","改到 123","改到标\u200b题","改\u200b到标题",
                "Do not use Title instead","Please don't put it in Title instead","Never copy to Title instead",
                "Use Title or Notes instead","Use Title and save instead","Use Title instead then click Save",
                "Click Save then use Title instead","Use Title instead of Notes","Copy to Title in another window instead",
                "Use the browser instead","Put it in another window instead","Use this field instead","Use it instead",
                "Use the field instead","Use the Title field field instead","Use Title instead?",
                "Use Password instead","Use PIN instead","Use API key instead","Use #2 instead","Use 123 instead",
                "Use Title\n instead","U\u200bse Title instead","U\0se Title instead","改\0到标题",
                "Use T\u202eitle instead","Use "+new string('a',180)+" instead"
            }) {
                RedirectCheck(text,true,true);
                RedirectCheck(text,false,true);
            }
            foreach(var text in new[]{"Use","Use Title","Put it","Put it in Title","Copy it","Copy to Title",
                "改造标题。","改成写道标题。","改到十点","改到11点","请改到明天上午十点。","改到星期五"}) {
                RedirectCheck(text,true,true);
                RedirectCheck(text,false,false);
            }
            foreach(var text in new[] {
                null,"","改成 Blue","改为周五","Change to Friday","改成“改到标题”","重复","切换窗口","Stop",
                "标题输入框在哪里？","高亮标题","听写到标题","在这里填入周五","Type Blue here","Put Blue in this field",
                "在标题填入改到备注","在标题填入“改到备注”","在备注填入「写到标题里」",
                "Fill Notes with Use Title instead","Fill Notes with \"Use Title instead\"","Type Use Title instead",
                "Fill Notes with \"Copy to Title instead\" then click Save","Change to Use Title instead",
                "把代号复制到另一个窗口的备注","Copy Code to Notes in another window",
                "把另一个窗口的标题复制到备注","Copy Title from another window to Notes",
                "Put the plain text documents contents and notes in the browser.","From Body to Notes","从正文到备注"
            }) {
                RedirectCheck(text,false,false);
                RedirectCheck(text,true,false);
            }
            Console.WriteLine("OK {0} destination reply checks with and without a pending copy.",redirects);
        }

        static int Main()
        {
            try { Verify();return 0; }
            catch(Exception error) { Console.Error.WriteLine(error.Message);return 1; }
        }

        static void Verify()
        {
            Thread.CurrentThread.CurrentCulture=new CultureInfo("tr-TR");
            Direction("把纯文本文档的正文填入浏览器的备注","正文","备注");
            Direction("Put the plain text document's contents in Notes in the browser","contents","Notes");
            Direction("把文本文档的正文复制到浏览器的备注","正文","备注");
            Direction("Copy Body from the text document to Notes in the browser","Body","Notes");
            Direction("把浏览器中的代号追加到纯文本文档另起一行","代号","纯文本文档",TransferKind.NewLine);
            Direction("Append the code from the browser on a new line in the text document","code","text document",TransferKind.NewLine);
            Direction("请把另一个窗口的标题换行追加到备注。","标题","备注",TransferKind.NewLine);
            Direction("将另一个窗口的标题追加到备注，另起一行","标题","备注",TransferKind.NewLine);
            Direction("把另一个窗口的标题追加到备注","标题","备注",TransferKind.Append);
            Direction("把别的窗口的状态填入说明","状态","说明");
            Direction("Please fill Notes with Title from another window.","Title","Notes");
            Direction("Append Title from another window to Notes","Title","Notes",TransferKind.Append);
            Direction("Copy Ticket ID from another window to Case Notes","Ticket ID","Case Notes");
            Direction("Put the browser’s Code in Title","Code","Title");
            Direction("Copy another window's Code to Notes","Code","Notes");
            Direction("Copy Title from the other window to Notes","Title","Notes");
            Direction("把另一个窗口的代号复制到当前窗口的备注","代号","备注");

            Direction("把代号复制到另一个窗口的备注","代号","备注",outbound:true);
            Direction("请将当前窗口的标题复制到另一个窗口的备注。","标题","备注",outbound:true);
            Direction("把这个窗口里的项目编号拷贝到另一窗口中的项目名称","项目编号","项目名称",outbound:true);
            Direction("将标题复制到其他窗口的标题","标题","标题",outbound:true);
            Direction("Copy Code to Notes in another window","Code","Notes",outbound:true);
            Direction("Please copy the Title from this window to the Notes in another window.","Title","Notes",outbound:true);
            Direction("COPY Ticket ID from the current window INTO Case Notes IN THE OTHER WINDOW.",
                "Ticket ID","Case Notes",outbound:true);
            Direction("Copy Title to Title in another window.","Title","Title",outbound:true);

            foreach(var text in new[] {
                "Put the plain text documents contents and notes in the browser.",
                "Put the plaintext documents contents and notes in the browser.",
                "Please copy the source window field to my form.", "把另一个窗口的正文复制过来。",
                "Put the text documents Body and Description in the browser"
            })NoDirection(text,true,true);

            foreach(var text in new[] {
                "不要把代号复制到另一个窗口的备注", "别把标题复制到另一个窗口的备注",
                "把代号和标题复制到另一个窗口的备注", "把代号复制到另一个窗口的备注或标题",
                "把浏览器的代号复制到另一个窗口的备注", "把另一个窗口的标题复制到另一个窗口的备注",
                "把标题复制到另一个窗口", "把标题复制到另一个窗口的", "把标题复制到另一个窗口备注",
                "把代号追加到另一个窗口的备注", "把密码复制到另一个窗口的备注", "把标题复制到另一个窗口的地址栏",
                "把代号复制到另一个窗口的备注并提交", "把代号复制到另一个窗口的备注，然后点击保存",
                "把代号复制然后到另一个窗口的备注", "把代号从其他窗口复制到另一个窗口的备注",
                "在标题填入蓝色然后把代号复制到另一个窗口的备注", "把它复制到另一个窗口的备注",
                "Do not copy Code to Notes in another window", "Please don't copy Code to Notes in another window",
                "Copy Code and Title to Notes in another window", "Copy Code to Notes or Title in another window",
                "Copy Code from another window to Notes in another window", "Copy Code from the browser to Notes in another window",
                "Copy Code from another window to Notes another window", "Copy Code then to Notes in another window",
                "Copy Code to Notes in another window then click Save", "Fill Title with Blue then Copy Code to Notes in another window",
                "Copy Code to Notes to Title in another window", "Copy Code if changed to Notes in another window",
                "Copy #1 to Notes in another window", "Copy it to Notes in another window",
                "Copy Code to Password in another window", "Copy API key to Notes in another window",
                "Copy Code to Notes in another window without replacing", "Copy Code to Notes in another window and submit",
                "Append Code to Notes in another window", "Copy Code in another window", "Copy to Notes in another window",
                "Copy Code to another window", "Copy Code to Notes another window", "Copy Code to Notes in another windows",
                "Copy Code to Notes in\tanother window", "Copy Code to Notes in another window\nthen save",
                "Copy "+new string('x',245)+" to Notes in another window",
                "Put the plain text documents, contents, and notes in the browser.",
                "Put the plain text document's contents and notes in the browser.",
                "Fill Notes with the plain text documents contents", "Fill Notes with the text document's contents",
                "Fill Notes with the text document’s contents", "Fill Notes with body from the text documents",
                "Fill Notes with the text documents' contents", "Fill Notes with Body from the plain  text  document",
                "Fill Notes with Body from the text document with \"OK\"",
                "在备注填入另一个窗口 的 正文", "在备注填入另一个窗口的正文填入“示例”",
                "Put the plane text documents contents and notes in the browser.",
                "Append Code from the browsers on a new line in Notes", "Append the text documents title to Notes",
                "在备注填入另一个窗口的正文", "往备注填入纯文本文档的正文", "在备注写入浏览器中的代号",
                "Do not put the plain text document's contents in Notes in the browser",
                "Never put the plain text documents contents and notes in the browser",
                "Please don't copy Body from the text document to Notes",
                "不要把纯文本文档的正文填入浏览器的备注", "请勿把纯文本文档的正文填入浏览器的备注",
                "把纯文本文档的正文别填入浏览器的备注", "把纯文本文档的正文填入浏览器的备注别覆盖",
                "把另一个窗口的标题填入备注或标题", "把另一个窗口的标题填入备注和标题",
                "把另一个窗口的内容填入备注并发送", "把另一个窗口的内容填入备注后撤销",
                "把纯文本文档的正文填入浏览器的备注并提交", "把纯文本文档的正文填入浏览器的备注然后点击保存",
                "在标题填入蓝色然后在备注填入另一个窗口的正文",
                "Fill Title with Blue then fill Notes with the plain text documents contents",
                "Fill Title with \"Hello\" then Copy Title from another window to Notes",
                "Copy Title from another window to Notes then click Save", "Copy Code from another window to Notes or Title",
                "Copy Body from the text document to Notes never", "Copy Body from the text document to Notes no",
                "Copy Body from the text document to Notes except Title", "Copy Body from the text document to Notes without replacing",
                "Copy Body from the text document to Notes preview only", "把另一窗口的正文填入备注只预览",
                "Copy Body from the text document to Notes and overwrite Title", "Copy Body from the text document to Notes plus Title",
                "Put the plain text documents contents and notes in the browser without replacing",
                "Put the plain text documents contents and notes in the browser and replace Title",
                "Put the plain text documents contents and notes in the browser and type hello",
                "Put the plain text documents contents and delete Notes in the browser",
                "Put the plain text documents contents and Notes and Title in the browser",
                "Copy Title from another window to "+new string('x',250)
            })NoDirection(text,true,false);

            foreach(var text in new[] {
                null, "", "Fill Title with Friday", "在标题填入周五例会", "浏览器中的标题是什么？",
                "Put the sum of spreadsheet cells B1 and B2 into Title in the browser",
                "Copy Code to Notes", "Switch windows", "切换窗口", "另一个窗口的代号是什么",
                "Fill Title with \"Copy Code to Notes in another window\"",
                "在备注填入“把代号复制到另一个窗口的备注”",
                "Fill Title with Blue then fill Notes with \"Copy Code to Notes in another window\"",
                "Fill Title with \"Copy Code to Notes in another window\" then click Save",
                "Fill Notes with ‘Copy title from another window’", "Fill Notes with \"Body from the text document\"",
                "Fill Notes with \"Put the plain text document's contents in Notes in the browser\"",
                "在备注填入「把另一个窗口的标题填入备注」", "在备注填入“另一个窗口的正文”",
                "Fill Title with Blue then fill Notes with \"Body from the text document\"",
                "Click Change code in 4s", "Watch Title to change", "Next tab"
            })NoDirection(text,false,false);

            var body=new Node{Name="Body"};
            if(TransferRequest.Unique(new[]{body},"正文")!=body ||
               TransferRequest.Unique(new[]{new Node{Name=""}},null)!=null ||
               TransferRequest.Unique(new[]{body,new Node{Name="Contents"}},"Body")!=null ||
               TransferRequest.Unique(new[]{body,new Node{Name="正文"}},"Contents")!=null ||
               TransferRequest.Unique(new[]{body,new Node{Name="Body:"}},"Body")!=null ||
               TransferRequest.Unique(new[]{body,new Node{Name="Body 2"}},"Body")!=body)
                throw new Exception("Ambiguous or incorrect field resolution.");
            Console.WriteLine("Transfer intent OK. Parsed {0}, refused {1}, manual {2}, unrelated {3}, field checks 6.",
                parsed,refused,guided,unrelated);
            TransferRequest pair;
            foreach(var s in new[]{"From Body to Notes","from the Body to the Notes.", "从正文到备注。","从 正文 到 备注"}) {
                if(!TransferRequest.DirectionReply(s,out pair) || pair==null || pair.Outbound || pair.Kind!=TransferKind.Replace ||
                    pair.Source!=(s.StartsWith("从")?"正文":"Body") || pair.Destination!=(s.StartsWith("从")?"备注":"Notes"))
                    throw new Exception("Wrong direction reply: "+s);
            }
            foreach(var s in new[]{"From title to Notes and save", "From Body to Notes to Title","From Body to Notes, then click Save",
                "From Body to Notes instead", "From Body to Notes or Title","From Body to Notes without replacing", "从正文到备注并提交",
                "从正文到备注然后点击保存","从标题到备注到正文","从正文到备注别覆盖","从正文到备注或标题"}) {
                if(!TransferRequest.DirectionReply(s,out pair) || pair!=null)throw new Exception("Unsafe direction reply: "+s);
            }
            Console.WriteLine("OK 15 direction replies with unsafe and multi-action controls.");
            if(!TransferRequest.DirectionReply("From Body",out pair,true) || pair!=null ||
                !TransferRequest.DirectionReply("从正文",out pair,true) || pair!=null ||
                TransferRequest.DirectionReply("从浏览器的代号复制到备注",out pair,true))
                throw new Exception("Incomplete pair or complete standalone request misrouted.");
            Console.WriteLine("OK incomplete answers and a new standalone command.");
            foreach(var text in new[]{"From Password to Notes","From Body to Password","从密码到备注","从正文到地址栏",
                "从代号到另一个窗口的备注","From Code to another window Notes"})
                if(!TransferRequest.DirectionReply(text,out pair) || pair!=null)throw new Exception("Unsafe direction: "+text);
            Console.WriteLine("OK six protected field or external window direction checks.");
            CheckRedirects();
        }
    }
}
