using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace AirPilot
{
    static class SheetRequestTests
    {
        static int checks, failures;
        static void Check(bool ok, string why)
        {
            checks++;
            if (!ok) { failures++; Console.Error.WriteLine("FAIL " + why); }
        }

        static SheetRequest Accept(string text, string input, string dest, string field="")
        {
            SheetRequest r;
            bool recognized=SheetRequest.Recognize(text,out r);
            Check(recognized && r!=null && r.Destination==dest && r.Field==field &&
                r.IsFormula==(dest!="") && r.Formula==(dest==""?"":"="+input) && string.Join("+",r.Cells)==input,
                text+(r==null ? " (no match)" : " => "+r.Destination+" "+r.Field+" "+r.Formula));
            return r;
        }

        static void Refuse(string text)
        {
            SheetRequest r;
            bool recognized=SheetRequest.Recognize(text,out r);
            Check(recognized && r==null,(recognized ? "incorrectly accepted " : "fell through ")+text);
        }

        static void Ignore(string text)
        {
            SheetRequest r;
            Check(!SheetRequest.Recognize(text,out r) && r==null,"unrelated request intercepted: "+text);
        }

        static void Grammar()
        {
            var r=Accept("在 B3 用公式计算 B1 和 B2 的和","B1+B2","B3");
            Accept("In B3, use a formula to add B1 and B2","B1+B2","B3");
            Accept("将表格 B1 和 B2 的和写入浏览器的标题","B1+B2","","标题");
            Accept("Put the sum of spreadsheet cells B1 and B2 into Title in the browser","B1+B2","","Title");
            Accept("请在 AA200 中使用公式计算 C12、d98 和 XFD1 的总和。","C12+D98+XFD1","AA200");
            Accept("把表格中的 B2 至 C3 的和填入当前窗口的本周金额","B2+C2+B3+C3","","本周金额");
            Accept("请将工作表 A5 与 B13 相加，写到 C20","A5+B13","C20");
            Accept("把 Z20:AA21 的合计写入备注输入框","Z20+AA20+Z21+AA21","","备注");
            Accept("在 C8 计算 A8+B8","A8+B8","C8");
            Accept("在 C8 填入公式 =a8 + b8","A8+B8","C8");
            Accept("在表格 B12 中使用公式将 B10 和 B11 相加","B10+B11","B12");
            Accept("在 B3 单元格中填入 B1 和 B2 的和","B1+B2","B3");
            Accept("在D4对A1：B2求和","A1+B1+A2+B2","D4");
            Accept("将 A1、A2 和 A3 相加后填入表单的总金额","A1+A2+A3","","总金额");
            Accept("a20=b3+c4+d15","B3+C4+D15","A20");
            Accept("In cell XFD1048576, calculate the sum of cells Z10, AA11, and ab12.","Z10+AA11+AB12","XFD1048576");
            Accept("Please sum C10:D11 into E40","C10+D10+C11+D11","E40");
            Accept("Set cell f9 to the sum of A1 through A3","A1+A2+A3","F9");
            Accept("Add C2 plus B1 and put the result in D3","C2+B1","D3");
            Accept("Use a formula in D3 to add cells C2 and B1 together","C2+B1","D3");
            Accept("In B3, enter a formula that adds B1 and B2","B1+B2","B3");
            Accept("Write the sum of the cells A1 and A2 from LibreOffice Calc into Notes","A1+A2","","Notes");
            Accept("Put the total of A2 and A3 into the Grand Total field in the selected window","A2+A3","","Grand Total");
            Accept("Fill Notes with the sum of spreadsheet cells C12 and B6","C12+B6","","Notes");
            Accept("Write the sum of C1 and C2 from the spreadsheet to the browser's Title","C1+C2","","Title");
            Accept("Sum A1 to C1 into D1","A1+B1+C1","D1");
            var max=Accept("Sum A1:A64 in B5",string.Join("+",Enumerable.Range(1,64).Select(i=>"A"+i)),"B5");
            if (max!=null) Check(max.Cells.Length==64,"range cap");
            if (r!=null) {
                var copy=r.Cells;
                copy[0]="=DDE()";
                Check(r.Cells[0]=="B1" && r.Formula=="=B1+B2","writable backing storage");
            }
            foreach (var invalid in new[] {
                "在 B3 用公式计算 B1 和 B1 的和", "在 B3 用公式计算 B1 和 B3 的和",
                "将 A1:B3 的和写入 B2", "在B3计算单元格B1与B2的平均值", "B3 = SUM(B1:B2)",
                "Sum A1:A1 into B3", "Sum A2:A1 into C3", "Sum A1:B32 into A3", "Sum A1:A65 into Z1",
                "R3C1=R1C1+R2C1",
                "Sum A1:XFD1048576 in X1", "Sum A1 and A1 into C1", "Sum A1 and a1 into C1",
                "Sum A1 and B1 into A1", "Sum A1 and B1 into a1", "Sum C2 and C3 into XFE1",
                "Sum A0 and B1 into D3", "Sum A01 and B1 into D3", "Sum XFE1 and Y1 into B2",
                "Sum A1 and A1048577 into D3", "Sum $A$1 and A2 into D3",
                "Sum A1:B3 and B2:C2 into F4", "Sum A1, A3:A5 into G4", "Sum A and B into cell C2",
                "Sum A:B into C", "将表格 A 和 B 的和写入标题", "Put the sum of A and B into Title",
                "Total the spreadsheet cells", "In B3 use a formula", "Average A1 and A2 into C3",
                "Sum A1 and B1 into B2 or B3", "Sum A1 and B1 into B2 then click Save",
                "Sum A1 and B1 into B2; delete A3", "Sum A1 and B1 into Title and click Save",
                "在B3计算B1和B2的和，然后点击保存", "不要将B1和B2的和写入标题", "求和A1:A7并提交",
                "Fill A2 with \"=SUM(A1:A9)\"", "A1=B2*C3", "A1=B2+C3+5", "D1=B1+B2&\"text\"",
                "A1=NOW()", "=DDE(\"server\";\"topic\";\"item\")", "B3=HYPERLINK(\"https://example.invalid\")",
                "Sum Sheet1!A1 and A2 into C3", "Sum other.A1 and A2 into D4", "Sum A1 and [x]Sheet!B3 into C4",
                "Sum C1 and D2 into Sheet2.A2", "Sum A3 and B4 into Title in another window",
                "Put the sum of B1 and B2 into Password", "把 A1 和 A2 的和写入浏览器的验证码",
                "Sum A1 and B1 into B3 in the browser", "Sum A1 and B1 into cell A0", "Sum A1 and B1 into C3\nclick save",
                "Use a formula to add A1 and A2 into Title", "Sum A1 and B1 into D3\u202e", "在单元格 A1 中执行未知命令"
            }) Refuse(invalid);
            Refuse("Sum "+string.Join(", ",Enumerable.Range(1,65).Select(i=>"A"+i))+" into B3");
            Refuse("Sum A1 and A2 into "+new string('z',3000));
            foreach (var unrelated in new[] {
                null, "", "B1", "K7", "Fill Title with B1", "在备注填入 B1", "Fill Notes with Friday",
                "在标题填入周五例会，然后在备注填入十点", "Click Item 27", "在备注填入「在 B3 用公式计算 B1 和 B2 的和」",
                "Fill Title with “Put the sum of spreadsheet cells B1 and B2 into Title in the browser”",
                "把「B1 和 B2 的和」原文填入标题", "Put 'A1 and A2' into Notes",
                "Fill Notes with \"A1+B2\"", "Put the plain text document's contents in Notes in the browser",
                "把浏览器中的代号追加到纯文本文档另起一行", "Circle the green triangle", "Find B1", "Show me the Save button"
            }) Ignore(unrelated);
        }

        static void Addresses()
        {
            int x,y;
            Check(SheetRequest.TryAddress("A1",out x,out y) && x==0 && y==0,"A1");
            Check(SheetRequest.TryAddress("aa12",out x,out y) && x==26 && y==11,"AA12");
            Check(SheetRequest.TryAddress("XFD1048576",out x,out y) && x==16383 && y==1048575,"last address");
            foreach (string s in new[] { null,"","1","AB","A0","A01","0A","XFE1","AAAA1","XFD1048577",
                "A10485760","A-1","A1 "," A1","a1\n","Ａ1","A１","é1","B1:C3","$A$1","Sheet1.A1" })
                Check(!SheetRequest.TryAddress(s,out x,out y) && x==-1 && y==-1,"bad address "+s);
        }

        static void Values()
        {
            SheetRequest r;
            if (!SheetRequest.Recognize("Sum A1 and A2 into C1",out r) || r==null) throw new Exception("Missing total fixture");
            string amount;
            Check(r.TryTotal(new[] {7d,5d},out amount) && amount=="12","baseline total");
            Check(r.TryTotal(new[] {8d,5d},out amount) && amount=="13","fresh result");
            Check(r.TryTotal(new[] {"7","5.000"},out amount) && amount=="12","canonical rendering");
            Check(r.TryTotal(new[] {"-0.10","+0.100"},out amount) && amount=="0","negative zero");
            Check(r.TryTotal(new[] {0.1,0.2},out amount) && amount=="0.3","decimal addition");
            Check(r.TryTotal(new[] {"-8.05","1.25"},out amount) && amount=="-6.8","negative total");
            Check(r.TryTotal(new[] {0.000000000001,0.0},out amount) && amount=="0.000000000001","small total");
            foreach (string s in new[] {null,""," 5","-","5\n","1,000","1,5","7%","$3","=1+2","+SUM(A1:B1)",
                "3/4","1e5","∞","1.2.3","1234567890123456","0.0000000000001","N/A","http://example.invalid","１２"})
                Check(!r.TryTotal(new[] {"1",s},out amount) && amount=="","bad value "+s);
            foreach (double d in new[] {double.NaN,double.NegativeInfinity,double.PositiveInfinity,1e20,1e-18,1.0000000000001})
                Check(!r.TryTotal(new[] {d,0d},out amount) && amount=="","unsafe numeric precision");
            Check(!r.TryTotal((IList<double>)null,out amount) && !r.TryTotal(new[] {"1"},out amount) &&
                !r.TryTotal(new[] {1d,2d,3d},out amount),"mismatched count");
            Check(!r.TryTotal(new[] {"999999999999999","1"},out amount),"unsafe total precision");
        }

        static int Main()
        {
            Thread.CurrentThread.CurrentCulture=CultureInfo.GetCultureInfo("de-DE");
            Grammar();
            Addresses();
            Values();
            Console.WriteLine("{0} sheet policy checks, {1} failed",checks,failures);
            return failures==0 ? 0 : 1;
        }
    }
}
