using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Only resolved local actions can share approval. Foreground input has a
    // narrower policy and must recheck its approved prefix while typing.
    internal sealed class LocalSequence
    {
        readonly Shot start;
        readonly Step[] steps;
        readonly Step[] supplied;
        readonly string[] expected;
        readonly Func<Shot,int,bool> scope;
        public bool Approved { get; set; }
        public bool Foreground { get; private set; }
        public int Count { get { return steps.Length; } }
        public bool EndsInButton { get { return steps[steps.Length-1].Op=="click"; } }

        LocalSequence(Shot shot, Step[] plan, bool foreground,Func<Shot,int,bool> scope)
        {
            Foreground=foreground;
            this.scope=scope;
            supplied=plan;
            steps=foreground ? plan.Select(CopyStep).ToArray() : plan;
            start=foreground ? CopyWindow(shot) : shot;
            expected=new string[steps.Length];
        }
        public static LocalSequence Create(Shot shot, Step[] plan, bool foreground=false,Func<Shot,int,bool> scope=null)
        {
            if (shot==null || plan==null || plan.Length<2 || plan.Length>12 || string.IsNullOrEmpty(shot.Surface) ||
                plan.Any(s=>s==null) || plan.Select(s=>s.Id).Distinct().Count()!=plan.Length) return null;
            if(foreground && !WindowEligible(shot,scope))return null;
            var group=new LocalSequence(shot,plan,foreground,scope);
            for (int i=0;i<plan.Length;i++) {
                var step=group.steps[i];
                var n=foreground ? Unique(shot,step.Id) : Rules.Bound(shot,step);
                if (n==null || !n.Enabled || string.IsNullOrWhiteSpace(n.Name) || string.IsNullOrEmpty(n.RuntimeKey) ||
                    Rules.Restricted(step,n) || Rules.RequiresDrive(step) || n.ValueClipped) return null;
                if(foreground) {
                    if(!Eligible(shot,n,step,i==plan.Length-1) || (scope!=null && !scope(shot,n.Id)))return null;
                    group.start.Nodes.Add(CopyNode(n));
                    group.expected[i]=step.Op=="set"?step.Text:null;
                    continue;
                }
                if (step.Op=="set" || step.Op=="append") {
                    if (!n.Editable || n.ValueHash==null) return null;
                    group.expected[i]=(step.Op=="append"?n.Value:"")+step.Text;
                    if(group.expected[i].Length>512)return null;
                } else if(step.Op=="toggle" && n.Role=="checkbox" && (n.Value=="On" || n.Value=="Off")) {
                    group.expected[i]=n.Value=="On"?"Off":"On";
                } else if(i!=plan.Length-1 || step.Op!="click" || n.Role!="button") return null;
            }
            return group;
        }

        // Keep only the approved bindings, never an image or unrelated values.
        static Shot CopyWindow(Shot s)
        {
            var t=s.Target;
            return new Shot { Sensitive=s.Sensitive,Surface=s.Surface,SheetName=s.SheetName,Left=s.Left,Top=s.Top,Width=s.Width,Height=s.Height,
                Target=new Target { Handle=t.Handle,Pid=t.Pid,Born=t.Born,Name=t.Name,Title=t.Title } };
        }

        static Node CopyNode(Node n)
        {
            return new Node { Id=n.Id,RuntimeKey=n.RuntimeKey,Name=n.Name,Role=n.Role,Enabled=n.Enabled,
                Editable=n.Editable,X=n.X,Y=n.Y,W=n.W,H=n.H,Value=n.Value,ValueHash=n.ValueHash };
        }

        static Step CopyStep(Step s)
        {
            return new Step { Op=s.Op,Id=s.Id,Text=s.Text,Why=s.Why,Amount=s.Amount,
                X=s.X,Y=s.Y,X2=s.X2,Y2=s.Y2,RuntimeKey=s.RuntimeKey,Surface=s.Surface };
        }

        static bool SameStep(Step a,Step b)
        {
            return a!=null && a.Op==b.Op && a.Id==b.Id && a.Text==b.Text && a.Why==b.Why &&
                a.Amount==b.Amount && a.X==b.X && a.Y==b.Y && a.X2==b.X2 && a.Y2==b.Y2 &&
                a.RuntimeKey==b.RuntimeKey && a.Surface==b.Surface;
        }

        public bool MatchesStep(Step actual,int index)
        {
            if(!Foreground || !Approved || index<0 || index>=Count || !SameStep(actual,steps[index]))return false;
            for(int i=0;i<Count;i++)if(!SameStep(supplied[i],steps[i]))return false;
            return true;
        }

        static bool WindowEligible(Shot s,Func<Shot,int,bool> scope)
        {
            return s!=null && (!s.Sensitive || (scope!=null && s.Target!=null && s.Target.Name=="msedge")) && s.Target!=null && s.Target.Handle!=0 && s.Target.Pid>0 &&
                s.Target.Born>0 && !string.IsNullOrWhiteSpace(s.Target.Name) && !string.IsNullOrWhiteSpace(s.Target.Title) &&
                !Regex.IsMatch(s.Target.Name,@"\A(?:cmd|powershell|pwsh|windowsterminal|terminal|conhost|regedit|mmc)(?:\.exe)?\z",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) &&
                !string.IsNullOrWhiteSpace(s.Surface) && s.Width>0 && s.Height>0 && s.Nodes!=null &&
                !s.Nodes.Any(n=>n==null);
        }

        // Static labels may repeat the associated edit's name. Other controls,
        // duplicate runtime identities or reused numeric IDs make it ambiguous.
        static string Label(string name)
        {
            return Regex.Replace(name??"", @"[\s_&：:…\.]", "");
        }

        static Node Unique(Shot s,int id)
        {
            if(id<=0)return null;
            var n=s.Nodes.FirstOrDefault(x=>x.Id==id);
            if(n==null || string.IsNullOrWhiteSpace(n.RuntimeKey))return null;
            string key=Label(n.Name);
            if(key.Length==0 || s.Nodes.Count(x=>x.Id==id)!=1 || s.Nodes.Count(x=>x.RuntimeKey==n.RuntimeKey)!=1 ||
                s.Nodes.Any(x=>x.Id!=id && (x.Role!="text" || x.Editable) &&
                    String.Equals(Label(x.Name),key,StringComparison.OrdinalIgnoreCase)))return null;
            return n;
        }

        static readonly Regex ProtectedLabel=new Regex(
            @"密码|验证码|密钥|口令|安全码|助记词|令牌|恢复短语|地址栏|地址和搜索栏|网址栏|支付|付款|转账|汇款|购买|下单|删除|提交|发送|清空|关闭|退出|发布|授权|登录|"+
            @"\b(?:password|passcode|passphrase|secret|recovery phrase|security code|one[ -]?time code|api[ -]?key|"+
            @"token|cvv|otp|pin|address(?: and search)? bar|location bar|pay|delete|purchase|checkout|send|transfer|"+
            @"erase|confirm order|place order|buy|publish|authorize|log in|sign in|close|quit|exit|submit)\b",
            RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));

        static bool VisibleText(string text,int max)
        {
            if(string.IsNullOrWhiteSpace(text) || text.Length>max)return false;
            for(int i=0;i<text.Length;i++) {
                if(char.IsSurrogate(text[i]) && !char.IsSurrogatePair(text,i))return false;
                int cp=char.ConvertToUtf32(text,i);
                var category=CharUnicodeInfo.GetUnicodeCategory(text,i);
                if(category==UnicodeCategory.Control || category==UnicodeCategory.Format ||
                    category==UnicodeCategory.LineSeparator || category==UnicodeCategory.ParagraphSeparator ||
                    category==UnicodeCategory.OtherNotAssigned || category==UnicodeCategory.PrivateUse ||
                    (category==UnicodeCategory.SpaceSeparator && cp!=32) ||
                    cp==0x034F || cp==0x115F || cp==0x1160 || cp==0x17B4 || cp==0x17B5 ||
                    cp==0x2800 || cp==0x3164 || cp==0xFFA0 ||
                    (cp>=0x180B && cp<=0x180F) || (cp>=0xFE00 && cp<=0xFE0F) ||
                    (cp>=0xE0100 && cp<=0xE01EF))return false;
                if(cp>0xffff)i++;
            }
            return true;
        }

        static bool ValueIs(Node n,string value)
        {
            if(n.ValueClipped || n.Value!=value || n.ValueHash==null)return false;
            using(var sha=SHA256.Create())
                return n.ValueHash==Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(value)));
        }

        static bool Eligible(Shot s,Node n,Step step,bool last)
        {
            if(step.Amount!=0 || step.X!=-1 || step.Y!=-1 || step.X2!=-1 || step.Y2!=-1 ||
                (step.Surface!=null && step.Surface!=s.Surface) || (step.RuntimeKey!=null && step.RuntimeKey!=n.RuntimeKey) ||
                !VisibleText(n.Name,180) || n.Name.EndsWith("…",StringComparison.Ordinal) ||
                ProtectedLabel.IsMatch(n.Name.Replace('_',' ')) || n.X<0 || n.Y<0 || n.W<=0 || n.H<=0 ||
                n.X>s.Width-n.W || n.Y>s.Height-n.H)return false;
            if(step.Op=="set")return n.Role=="field" && n.Editable && ValueIs(n,"") && VisibleText(step.Text,128);
            return last && step.Op=="click" && n.Role=="button" && !n.Editable && step.Text=="" &&
                n.Value=="" && (n.ValueHash==null || ValueIs(n,""));
        }

        bool Verify(Shot now,int index,string prefix)
        {
            if(index<0 || index>=Count || !MatchesStep(supplied[index],index) || !WindowEligible(now,scope) || now.Sensitive!=start.Sensitive ||
                now.Target.Handle!=start.Target.Handle || now.Target.Pid!=start.Target.Pid || now.Target.Born!=start.Target.Born ||
                now.Target.Title!=start.Target.Title || now.Target.Name!=start.Target.Name || now.Surface!=start.Surface ||
                now.SheetName!=start.SheetName ||
                now.Left!=start.Left || now.Top!=start.Top || now.Width!=start.Width || now.Height!=start.Height)return false;
            if(prefix!=null && (expected[index]==null || !expected[index].StartsWith(prefix,StringComparison.Ordinal) ||
                (prefix.Length>0 && char.IsHighSurrogate(prefix[prefix.Length-1]))))return false;
            for(int i=0;i<Count;i++) {
                var before=start.Nodes[i];
                var n=Unique(now,before.Id);
                if(!Rules.SameControl(before,n) || n.ValueClipped || (scope!=null && !scope(now,n.Id)))return false;
                if(expected[i]==null) {
                    if(i<index || n.Value!=before.Value || n.ValueHash!=before.ValueHash)return false;
                } else if(!ValueIs(n,i<index?expected[i]:i==index && prefix!=null?prefix:""))return false;
            }
            return true;
        }

        public bool MatchesPartial(Shot now,int index,string prefix)
        {
            return Foreground && prefix!=null && Verify(now,index,prefix);
        }

        public bool Matches(Shot now, int index)
        {
            if(Foreground)return Verify(now,index,null);
            if(!Approved || index<0 || index>=steps.Length)return false;
            for(int i=0;i<steps.Length;i++) {
                var step=steps[i];
                if(i>=index) {
                    if(!Rules.StillBound(start,now,step)) return false;
                } else {
                    var n=Rules.Bound(now,step);
                    if(!Rules.SameControl(Rules.Bound(start,step),n) || n.ValueClipped ||
                        expected[i]==null || expected[i]!=n.Value) return false;
                }
            }
            return true;
        }
    }
}
