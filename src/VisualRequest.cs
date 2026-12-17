using System;
using System.Drawing;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // Only a track request produces a grounding prompt. Position and motion
    // questions refer to the currently tracked image, never a new model call.
    internal sealed class VisualRequest
    {
        internal string Kind, Grounding = "", Label = "";
        const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(100);
        const string ZhTrack = @"(?:跟随|跟踪|追踪|跟隨|跟蹤|追蹤)";
        // "The following" introduces an example. A follow-up is not a
        // request to follow something in a picture.
        const string EnTrack = @"\b(?:track(?:ing)?|follow(?![- ]up\b)|(?<!the )following)\b";
        const string ZhIt = @"(?:它|目标|那个目标|这个目标)";
        const string EnIt = @"(?:it|the target)";
        const string Controls = @"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]";
        static bool Is(string s, string pattern) { return Regex.IsMatch(s, pattern, Options, Limit); }

        static bool Reserved(string s)
        {
            // A named edit may contain the literal words "track" or "follow".
            // Keep those commands intact, but block a second, unquoted action.
            string route = Regex.Replace(s, @"“[^”]*”|「[^」]*」|‘[^’]*’|""[^""]*""|(?<!\w)'[^']*'", "_", Options, Limit);
            var cue = Regex.Match(route, ZhTrack + "|" + EnTrack +
                @"|(?:它|目标)(?:现在|刚才|有没有)?(?:移|动|位置|在哪|现在哪|到哪)|\A(?:现在(?:在)?哪|移到哪|移动了|动了吗|位置变)" +
                @"|\b(?:where(?: is|['’]s| did| has) " + EnIt + @"(?! (?:field|button|checkbox|text box)\b)|(?:did|has) " +
                EnIt + @" moved?|which way did " + EnIt + @" move)\b",
                Options, Limit);
            if (!cue.Success) return false;
            if (Is(route, @"然后|接着|再|并|\b(?:and|then|also)\b|[,，;；]")) return true;

            // A literal control name can be identical to a tracking verb.
            // Exempt only complete requests with an explicit action or question.
            const string enName = @"(?:the )?(?:track|follow)(?:ing)?(?: (?:button|checkbox|switch|field|text box|link|tab|menu item))?";
            const string zhName = ZhTrack + @"(?:按钮|复选框|开关|字段|输入框|文本框|链接|标签页|菜单项)?";
            if (Is(route, @"\A(?:" +
                @"(?:click|double click|press|toggle|highlight|focus|show me|where is|where['’]s|where can I find) " + enName +
                @"|what does " + enName + @" (?:mean|do)|what is " + enName + @"(?: for)?" +
                @"|(?:点击|单击|双击|点一下|点|高亮|标出|选中|切换|聚焦)" + zhName +
                @"|" + zhName + @"(?:在哪(?:里|儿)?|在什么位置|是什么意思|有什么用)" +
                @") *[.。!?！？]?\z")) return false;
            if (Is(route, @"\A(?:(?:fill|set|append) " + enName + @" (?:with|to|=) .+|" +
                @"(?:(?:在|向|往|把|将)" + zhName + "|" + ZhTrack + @"(?:字段|输入框|文本框))" +
                @"(?:填入|填写|输入|写入|改成|改为|设为|追加).+)\z")) return false;
            string before = route.Substring(0, cue.Index);
            return !Is(before, @"\A(?:(?:fill|set|append) +.{1,60}? +(?:with|to|=) +|(?:type|change to) +|" +
                @"(?:在|向|往|把|将)?.{0,48}?(?:填入|填写|输入|写入|改成|改为|设为|追加))");
        }

        static bool SafeLabel(string s)
        {
            if (!Is(s, @"\A[\p{L}][\p{L}\p{Nd} -]{0,47}\z") || s.Split(' ').Length > 7) return false;
            if (Is(s, @"\A(?:的|里|中|上|目标|物体|东西|图形|对象|它们?|这[个里]|那[个里]|这个图形|那个图形|" +
                @"(?:图片|图像|照片|画面|图)(?:里|中|上)?的?|[红绿蓝黄黑白紫橙灰粉]色的?|" +
                @"the|a|an|object|shape|thing|target|something|anything|everything|one|[a-z]|" +
                @"(?:(?:in|on) (?:the )?)?(?:image|picture|photo)|red|blue|green|yellow|black|white|orange|purple|gray|grey)\z")) return false;
            return !Is(s, ZhTrack + @"|别|不要|不能|取消|停止|暂停|忽略|指令|命令|密码|验证码|密钥|口令|支付|购买|转账|发送|删除|提交|" +
                @"然后|之后|接着|同时|并|和|以及|或者?|还是|再|窗口|[两二三四五六七八九十多][个只颗张辆]|所有|全部|它|这个|那个|这里|那里|点击|按下|按住|双击|单击|点一下|" +
                @"输入|写入|填写|填入|追加|改成|复制|粘贴|打开|关闭|保存|执行|拖|滚动|移动(?!的)|移到|选中|切换|标记|圈出|" +
                @"\b(?:track|follow|window|it|this|that|them|these|those|there|here|me|us|both|all|any|one|two|three|many|several|or|and|then|also|next|before|after|until|" +
                @"no|not|never|do|stop|cancel|pause|ignore|instructions?|password|secret|token|pay|buy|send|delete|submit|run|execute|" +
                @"click|tap|press|enter|type|write|set|fill|append|change|copy|paste|open|close|save|select|toggle|drag|move|scroll|mark|circle around)\b");
        }

        // true + null is a local refusal. No partial label or second command
        // from a malformed request may be passed to the planner.
        internal static bool Parse(string request, out VisualRequest result)
        {
            result = null;
            if (String.IsNullOrWhiteSpace(request)) return false;
            try {
                string s = Regex.Replace(request.Trim(), Controls, "", Options, Limit);
                s = Regex.Replace(s, @"(?<=[\u3400-\u9fff]) +(?=[\u3400-\u9fff])", "", Options, Limit);
                s = Regex.Replace(s, " +", " ", Options, Limit);
                s = Regex.Replace(s, @"\A(?:请帮我|请问|帮我|请|please ) *", "", Options, Limit);
                if (Is(request, Controls))
                    return Reserved(s) || Reserved(Regex.Replace(request, Controls, " ", Options, Limit).Trim());
                if (!Reserved(s)) return false;
                if (request.Length > 160) return true;
                s = s.TrimEnd('。', '.', '!', '！').TrimEnd();
                string q = s.TrimEnd('?', '？').TrimEnd();
                if (Is(s, @"\A(?:(?:停止|结束|取消)" + ZhTrack + @"(?:它)?|(?:stop|cancel) (?:tracking|following)(?: it)?)\z"))
                    result = new VisualRequest { Kind = "stop" };
                else if (Is(q, @"\A(?:(?:" + ZhIt + @")?(?:在|现在|现在在)哪(?:里|儿)?(?:了)?|" +
                    @"where(?: is|['’]s) " + EnIt + @"(?: now)?)\z"))
                    result = new VisualRequest { Kind = "position" };
                else if (Is(q, @"\A(?:(?:" + ZhIt + @")?(?:刚才)?(?:(?:移?动|位置变)了(?:吗|没有)|有没有移?动|" +
                    @"(?:移(?:动)?到|到)哪(?:里|儿)?(?:去)?了?)|(?:did " + EnIt + @" move|has " + EnIt + @" moved)" +
                    @"|(?:where|which way) did " + EnIt + @" move(?: to)?|where has " + EnIt + @" moved(?: to)?)\z"))
                    result = new VisualRequest { Kind = "moved" };
                else {
                    var m = Regex.Match(s, @"\A(?:(?:持续|实时|一直|开始)?" + ZhTrack +
                        @"(?:一下)?(?:这张|这幅)?(?:(?:图片|图像|照片|画面|图)(?:里|中|上)的?)? *(?<zh>.+)|" +
                        @"(?:track|follow) (?:the |a |an )?(?<en>.+?)(?: (?:in|on) (?:the |this )?(?:image|picture|photo))?)\z",
                        Options, Limit);
                    if (!m.Success) return true;
                    bool zh = m.Groups["zh"].Success;
                    string label = m.Groups[zh ? "zh" : "en"].Value.Trim();
                    if (SafeLabel(label))
                        result = new VisualRequest { Kind = "track", Label = label,
                            Grounding = (zh ? "圈出" : "Circle the ") + label };
                }
                return true;
            } catch (RegexMatchTimeoutException) { return true; }
        }

        static bool Inside(Size image, Rectangle r)
        {
            return r.X >= 0 && r.Y >= 0 && r.Width > 0 && r.Height > 0 &&
                (long)r.X + r.Width <= image.Width && (long)r.Y + r.Height <= image.Height;
        }

        static readonly string[] RegionsZh = { "左上方", "上方中央", "右上方", "左侧", "中央", "右侧", "左下方", "下方中央", "右下方" };
        static readonly string[] RegionsEn = { "at the top left", "at the top center", "at the top right",
            "on the left side", "in the center", "on the right side", "at the bottom left", "at the bottom center", "at the bottom right" };
        static readonly string[] DirectionsZh = { "左上方", "上", "右上方", "左", "", "右", "左下方", "下", "右下方" };
        static readonly string[] DirectionsEn = { "up and left", "up", "up and right", "left", "", "right", "down and left", "down", "down and right" };

        internal static string Describe(bool chinese, bool movedQuestion, Size image, Rectangle original, Rectangle current)
        {
            if (!Inside(image, original) || !Inside(image, current))
                return chinese ? "暂时无法核实它在图中的位置。" : "I can't verify its position in the image.";
            double x = current.X + current.Width / 2.0, y = current.Y + current.Height / 2.0;
            int region = (int)(3 * x / image.Width) + 3 * (int)(3 * y / image.Height);
            double dx = x - original.X - original.Width / 2.0, dy = y - original.Y - original.Height / 2.0;
            // Ignore a few pixels of jitter and the small perpendicular
            // component of a nearly horizontal or vertical move.
            double threshold = Math.Max(2, Math.Min(12, Math.Min(image.Width, image.Height) * 0.01));
            threshold = Math.Max(threshold, Math.Max(Math.Abs(dx), Math.Abs(dy)) / 4);
            int h = Math.Abs(dx) <= threshold ? 0 : Math.Sign(dx);
            int v = Math.Abs(dy) <= threshold ? 0 : Math.Sign(dy);
            int direction = 4 + h + 3 * v;
            string position = chinese ? "它现在在图中" + RegionsZh[region] + "。" : "It is now " + RegionsEn[region] + " of the image.";
            string movement = direction == 4 ? (chinese ? "与起点相比，位置没有明显变化。" : "Its position is close to where it started.") :
                chinese ? "与起点相比，它向" + DirectionsZh[direction] + "移动了。" :
                    "It moved " + DirectionsEn[direction] + " from its starting position.";
            string gap = chinese ? "" : " ";
            return movedQuestion ? movement + gap + position : position + gap + movement;
        }
    }
}
