using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // One operation on one already selected sheet. No user-supplied formula
    // fragments or field values are ever pasted into a generated expression.
    internal sealed class SheetRequest
    {
        const int Limit = 64;
        static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        readonly string[] cells;
        internal string[] Cells { get { return (string[])cells.Clone(); } }
        internal readonly string Destination, Field, Formula;
        internal bool IsFormula { get { return Destination.Length != 0; } }

        SheetRequest(string[] addresses, string destination, string field)
        {
            cells = addresses;
            Destination = destination;
            Field = field;
            Formula = IsFormula ? "=" + string.Join("+", cells) : "";
        }

        // The integration uses zero-based column and row indices. Check ASCII
        // before folding case. No sheet qualifiers, anchors or implicit ranges.
        internal static bool TryAddress(string name, out int column, out int row)
        {
            column = row = -1;
            if (string.IsNullOrEmpty(name) || name.Length > 10) return false;
            int i=0, x=0, y=0;
            for (; i < name.Length; i++) {
                char c=name[i];
                if (c>='a' && c<='z') c=(char)(c-'a'+'A');
                if (c<'A' || c>'Z') break;
                if (i>=3) return false;
                x=x*26+(c-'A'+1);
            }
            if (x<1 || x>16384 || i>=name.Length || name[i]=='0' || name.Length-i>7) return false;
            for (; i < name.Length; i++) {
                if (name[i]<'0' || name[i]>'9') return false;
                y=y*10+name[i]-'0';
            }
            if (y<1 || y>1048576) return false;
            column=x-1;
            row=y-1;
            return true;
        }

        static string Address(int column, int row)
        {
            string result=(row+1).ToString(Invariant);
            for (int n=column+1; n>0; n=(n-1)/26)
                result=(char)('A'+(n-1)%26)+result;
            return result;
        }

        const string Cell = @"[a-zA-Z]{1,3}[1-9][0-9]{0,6}";
        const string Term = @"(?:cell +|单元格 *)?(?<cell>"+Cell+")";
        const string Plus = @"(?: *[+] *| *加(?:上)? *| +plus +)";
        const string Join = @"(?: *,(?: *and +)? *| *(?:和|与|及|以及) *| +and +|"+Plus+")";
        const string Span = @"(?<span> *[:至到] *| +(?:through|to) +)";
        const string Sources = Term+"(?:"+Span+Term+"|(?:"+Join+Term+")+)";
        const string Addition = Term+"(?:"+Plus+Term+")+";
        const string DestinationCell = @"(?<dest>"+Cell+")";
        const string Sheet = @"(?:spreadsheet|worksheet|sheet|(?:libreoffice +)?calc)";
        const string EnglishSource = @"(?:the +)?(?:"+Sheet+@" +)?(?:(?:cells?|range) +)?";
        const string EnglishSum = @"(?:(?:use|using|enter|write) +(?:a +)?formula +(?:to|that) +)?"+
            @"(?:(?:calculate|compute|find) +)?(?:(?:the +)?(?:sum|total) +(?:of +)?|adds? +(?:up +)?)"+
            EnglishSource+Sources+@"(?: +together)?(?: +from +(?:the +)?"+Sheet+@")?(?: +(?:using|with) +(?:a +)?formula)?";
        const string ChineseSource = @"(?:(?:电子表格|表格|工作表|当前表格|当前工作表|Calc)(?:中|里|内)?(?:的)? *)?";
        const string ChineseSum = @"(?:把|将)? *(?:(?:用|使用|通过) *公式 *(?:把|将)?)? *(?:计算|算出|求出|求)? *"+
            ChineseSource+@"(?:(?:对 *)?"+Sources+@" *(?:的?总?和|之和|的?合计|相加(?:的结果)?|加起来|(?:进行)?求和|加总)"+
            @"|(?:求和|合计|加总) *"+Sources+"|"+Addition+")";
        const string EnTarget = @"(?<dest>.{1,95})";
        const string ZhTarget = @"(?<dest>.{1,75})";
        const string EnWrite = @"(?:put|write|place|enter|copy|insert|transfer)";
        const string ZhWrite = @"(?:写入|写到|填入|填到|输入到|复制到|放到|放入|存入|记入)";
        static readonly string[] Forms = {
            @"(?:in|at) +(?:cell +)?"+DestinationCell+@" *,? *"+EnglishSum,
            @"(?:use|write|enter) +(?:a +)?formula +in +(?:cell +)?"+DestinationCell+@" +to +"+EnglishSum,
            @"(?:set|fill|populate) +"+EnTarget+@" +(?:with|to|as) +"+EnglishSum,
            @"(?:"+EnWrite+@" +)?"+EnglishSum+@"(?: *,? +and +"+EnWrite+@" +(?:the +)?(?:result|total|sum|it))? +(?:into|in|to) +"+EnTarget,
            @"(?:在|向|往) *"+ChineseSource+@"(?:单元格 *)?"+DestinationCell+@" *(?:单元格)?(?:中|里|内)? *,? *"+ChineseSum,
            @"(?:在|向|往|把|将)? *"+ZhTarget+@" *(?:输入|填入|填写|写入|设为|设置为) *"+ChineseSum,
            ChineseSum+@" *(?:后)? *,? *(?:并(?:把|将)?(?:结果)?|把结果|将结果)? *(?:(?:用|使用)公式 *)?"+ZhWrite+@" *"+ZhTarget,
            // A literal arithmetic expression is admitted only in this closed
            // grammar. Never interpret '=SUM(...)', a URL, or any function.
            @"(?:在 *|in +)?(?:cell +|单元格 *)?"+DestinationCell+@" *,? *(?:(?:输入|写入|填入) *(?:公式)? *|(?:enter|write) +)?= *"+Addition
        };

        static Match Match(string text, string pattern)
        {
            return Regex.Match(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
                TimeSpan.FromMilliseconds(80));
        }

        static bool Suspected(string text)
        {
            // Preserve quoted literal writes to ordinary fields, even if the
            // quoted text describes spreadsheet work. A cell is never exempt.
            const string quoted=@"(?:""[^""]*""|“[^”]*”|‘[^’]*’|「[^」]*」|'[^']*')";
            var literal=Match(text, @"\A(?:(?:fill|set|append) +(?<name>[^""“‘「\r\n]{1,48}?) +(?:with|to) +|"+
                @"(?:在|向|往)?(?<name>[^""“‘「\r\n]{1,48}?)(?:输入|填入|写入|追加) *|type +|输入 *)"+
                quoted+@"\z");
            if (!literal.Success)
                literal=Match(text,@"\A(?:(?:把|将) *"+quoted+@" *(?:的)?(?:原文)? *(?:输入|写入|填入)|"+
                    @"(?:put|write|type|enter|copy) +"+quoted+@" +(?:literally +)?(?:in|into|to) +)(?<name>[\p{L}\p{Nd} _-]{1,48})\z");
            if (literal.Success && !Match(literal.Groups["name"].Value,
                @"(?:[A-Z]+[0-9]+|表格|单元格|工作表|\b(?:cell|sheet|spreadsheet)\b)").Success) return false;
            if (Match(text, @"电子表格|单元格|工作表|求和|公式|表格.*(?:总和|的和|合计|相加|计算)|"+
                @"\bR[0-9]+C[0-9]+\b.*(?:[+=:]|\b(?:sum|add|total)\b)|"+
                @"\b(?:spreadsheet|worksheet|formula|calc|sum +of)\b|\b(?:sum|total) +[A-Z]{1,3} *:|"+
                @"\b(?:cells?|sheet) +[A-Z$0-9]|\A *=|=\s*[A-Z_][A-Z0-9_.]*\s*\(|\b(?:DDE|WEBSERVICE|HYPERLINK)\s*\(").Success) return true;
            var hint = Match(text, @"(?<![A-Za-z0-9])\$?[A-Z]{1,4}\$?[0-9]+(?![A-Za-z0-9])");
            if (!hint.Success) return false;
            if (hint.NextMatch().Success) return true;
            return Match(text, @"(?:表格|求和|总和|之和|的和|计算|合计|加总|相加|[+=:$!]|"+
                @"\b(?:sum|add|total|calculate|compute|range|formula|cells?)\b|"+
                @"\A(?:在|向|往|把|将|in +|fill +|set +|write +) *[A-Z]{1,4}[0-9]+ *(?:写入|填写|输入|填入|设为|with\b|to\b))").Success;
        }

        static string[] Expand(Match m)
        {
            var inputs=m.Groups["cell"].Captures;
            if (inputs.Count<2 || inputs.Count>Limit) return null;
            int x,y;
            var result=new List<string>();
            if (m.Groups["span"].Success) {
                int right,bottom;
                if (inputs.Count!=2 || !TryAddress(inputs[0].Value,out x,out y) ||
                    !TryAddress(inputs[1].Value,out right,out bottom) || right<x || bottom<y ||
                    (long)(right-x+1)*(bottom-y+1)>Limit) return null;
                for (int row=y;row<=bottom;row++)
                    for (int col=x;col<=right;col++) result.Add(Address(col,row));
            } else {
                foreach (Capture item in inputs) {
                    if (!TryAddress(item.Value,out x,out y)) return null;
                    result.Add(Address(x,y));
                }
            }
            if (result.Count<2 || result.Distinct(StringComparer.Ordinal).Count()!=result.Count) return null;
            return result.ToArray();
        }

        static bool DestinationOf(string text, out string address, out string field)
        {
            address=field="";
            var match=Match(text,@"\A(?:(?:the +)?cell +|"+ChineseSource+@"(?:单元格 *)?)?"+DestinationCell+@"(?: *单元格)?(?: *[中里内])?\z");
            int x,y;
            if (match.Success) {
                if (!TryAddress(match.Groups["dest"].Value,out x,out y)) return false;
                address=Address(x,y);
                return true;
            }
            // A name is a lookup key in the already selected window, never
            // permission to open or switch applications or choose a fallback.
            const string window=@"(?:browser|edge|selected window|current window|form)";
            match=Match(text,@"\A(?:(?:the +)?"+window+@"['’]s +|(?:浏览器|Edge|当前窗口|已选窗口|选中的窗口|表单)(?:中|里)?的? *)?"+
                @"(?:the +)?(?:field +)?(?<name>[\p{L}][\p{L}\p{Nd} _-]{0,47}?)(?: +field|输入框|文本框|字段)?"+
                @"(?: +in +(?:the +)?"+window+@")?\z");
            if (!match.Success) return false;
            string name=match.Groups["name"].Value.Trim();
            if (Match(name,@"[A-Z]+[0-9]+|[\p{Cc}\p{Cf}]|(?:工作表|单元格|表格|浏览器|窗口|然后|并且|并将|再|或|以及|和|取消|停止|不要|点击|提交|密码|密钥|验证码|口令|地址栏)|"+
                @"\b(?:and|or|then|after|before|from|to|with|in|into|on|via|not|instead|stop|cancel|click|press|send|submit|delete|append|"+
                @"browser|window|sheet|spreadsheet|worksheet|cell|cells|password|passcode|secret|token|otp|address bar)\b").Success) return false;
            field=name;
            return true;
        }

        // True with a null result is a local refusal. Do not route it to a
        // planner or reinterpret it as literal input into some other control.
        internal static bool Recognize(string text, out SheetRequest request)
        {
            request=null;
            if (string.IsNullOrWhiteSpace(text)) return false;
            try {
                string s=text.Trim().TrimEnd('。','.','!','！').Trim();
                s=s.Substring(Match(s,@"\A(?:请帮我|请|帮我|please +)? *").Length);
                if (!Suspected(s)) return false;
                if (s.Length>1200 || s.Any(char.IsControl) || Match(s,@"\p{Cf}|[!$;；|\\/<>\[\]{}()]|(?:取消|停止|不要|别把|别将|然后)|\b(?:not|never|cancel|stop|then)\b").Success)
                    return true;
                s=s.Replace('，',',').Replace('、',',').Replace('：',':').Replace('＋','+');
                foreach (string form in Forms) {
                    var match=Match(s,@"\A(?:"+form+@")\z");
                    if (!match.Success) continue;
                    string destination,field;
                    var addresses=Expand(match);
                    if (addresses==null || !DestinationOf(match.Groups["dest"].Value.Trim(),out destination,out field) ||
                        addresses.Contains(destination) || (field.Length>0 && Match(s,@"公式|\bformula\b").Success)) return true;
                    request=new SheetRequest(addresses,destination,field);
                    return true;
                }
                return true;
            }
            catch (RegexMatchTimeoutException) { return true; }
        }

        static bool ExactDecimal(string value, out decimal number)
        {
            number=0;
            if (string.IsNullOrEmpty(value) || value.Length>29 ||
                !Match(value,@"\A[+-]?[0-9]{1,15}(?:\.[0-9]{1,12})?\z").Success ||
                !decimal.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,Invariant,out number))
                return false;
            return SignificantDigits(number)<=15;
        }

        static int SignificantDigits(decimal value)
        {
            return Math.Abs(value).ToString("0.############",Invariant).Replace(".","").TrimStart('0').Length;
        }

        // Source cell type and number format must also be checked by the sheet
        // adapter. These methods do not evaluate numeric-looking formulas.
        internal bool TryTotal(IList<string> values, out string total)
        {
            total="";
            if (values==null || values.Count!=cells.Length) return false;
            decimal sum=0;
            for (int i=0; i<values.Count; i++) {
                decimal number;
                if (!ExactDecimal(values[i],out number)) return false;
                sum+=number;
            }
            if (SignificantDigits(sum)>15) return false;
            total=sum==0 ? "0" : sum.ToString("0.############",Invariant);
            return true;
        }

        internal bool TryTotal(IList<double> values, out string total)
        {
            total="";
            if (values==null || values.Count!=cells.Length) return false;
            var numbers=new string[values.Count];
            for (int i=0;i<values.Count;i++) {
                double d=values[i], roundTrip;
                if (double.IsNaN(d) || double.IsInfinity(d) || Math.Abs(d)>=1e15) return false;
                numbers[i]=d.ToString("0.############",Invariant);
                if (!double.TryParse(numbers[i],NumberStyles.Float,Invariant,out roundTrip) || roundTrip!=d) return false;
            }
            return TryTotal(numbers,out total);
        }
    }
}
