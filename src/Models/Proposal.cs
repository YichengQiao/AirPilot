using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    public static partial class Planner
    {
        // The wire grammar is flat. Reject duplicate keys, type coercion and trailing data
        // before parsing the value, rather than guessing a command from arbitrary prose.
        static readonly Regex Field = new Regex(
            @"\G[ \t\r\n]*""(?<name>op|why|id|text|x|y|x2|y2|amount)""[ \t\r\n]*:[ \t\r\n]*" +
            @"(?:(?<str>""(?>[^""\\\x00-\x1f]+|\\(?:[""\\/bfnrt]|u[0-9A-Fa-f]{4}))*"")|(?<num>-?(?:0|[1-9]\d{0,8})))" +
            @"[ \t\r\n]*(?<end>[,}])",
            RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(250));

        static Failure InvalidProposal()
        {
            return new Failure("Expected one valid step. No action was taken.");
        }

        static int WindowPixel(int coordinate, int size)
        {
            if (coordinate < 0 || coordinate > 1000 || size < 1) throw InvalidProposal();
            return (int)((coordinate * (size - 1L) + 500L) / 1000L);
        }

        internal static Step ParseProposal(string response, Shot shot, string mode, bool image, bool grid = false)
        {
            var s = (response ?? "").Trim();
            const string fence = "\u0060\u0060\u0060";
            if (s.StartsWith(fence, StringComparison.Ordinal) && s.EndsWith(fence, StringComparison.Ordinal))
            {
                int nl = s.IndexOf('\n');
                if (nl < 0 || nl > s.Length - 4) throw InvalidProposal();
                string language = s.Substring(fence.Length, nl - fence.Length).Trim();
                if (language.Length > 0 && !language.Equals("json", StringComparison.OrdinalIgnoreCase))
                    throw InvalidProposal();
                s = s.Substring(nl + 1, s.Length - 4 - nl).Trim();
            }
            if (s.Length < 2 || s.Length > 24000 || s[0] != '{') throw InvalidProposal();
            var names = new HashSet<string>();
            var step = new Step();
            int offset = 1;
            while (true)
            {
                Match m = Field.Match(s, offset);
                if (!m.Success) throw InvalidProposal();
                string key = m.Groups["name"].Value.ToLowerInvariant();
                if (!names.Add(key)) throw InvalidProposal();
                if (key == "op" || key == "why" || key == "text")
                {
                    if (!m.Groups["str"].Success) throw InvalidProposal();
                    string value;
                    try
                    {
                        value = Json().Deserialize<string>(m.Groups["str"].Value);
                        new UTF8Encoding(false, true).GetByteCount(value);
                    }
                    catch (Exception) { throw InvalidProposal(); }
                    if (value.Length > (key == "why" ? 500 : 4000)
                        || value.Any(ch => Char.IsControl(ch) && ch != '\t' && ch != '\r' && ch != '\n'))
                        throw InvalidProposal();
                    if (key == "op") step.Op = value.ToLowerInvariant();
                    else if (key == "text") step.Text = value;
                    else step.Why = value;
                }
                else
                {
                    int n;
                    if (!Int32.TryParse(m.Groups["num"].Value, NumberStyles.AllowLeadingSign,
                                        CultureInfo.InvariantCulture, out n)) throw InvalidProposal();
                    switch (key)
                    {
                        case "id": step.Id = n; break;
                        case "x": step.X = n; break;
                        case "y": step.Y = n; break;
                        case "x2": step.X2 = n; break;
                        case "y2": step.Y2 = n; break;
                        case "amount": step.Amount = n; break;
                    }
                }
                offset += m.Length;
                if (m.Groups["end"].Value == "}") break;
            }
            if (offset != s.Length) throw InvalidProposal();

            bool readOnly = new [] { "point", "highlight", "arrow", "say", "done", "wait" }.Contains(step.Op);
            if (mode == "guide" && !readOnly) throw new Failure("Guide only accepts explanations and annotations.");
            if (mode == "background" && new [] { "keys", "type", "drag" }.Contains(step.Op))
                throw new Failure("This action needs Drive mode and explicit approval.");
            var node = shot.Nodes.Take(150).FirstOrDefault(n => step.Id > 0 && n.Id == step.Id);
            if (step.Id != 0 && (node == null || (!readOnly && !node.Enabled)))
                throw new Failure("Model selected an unavailable control.");
            bool xy = names.Contains("x") || names.Contains("y");
            bool xy2 = names.Contains("x2") || names.Contains("y2");
            if (names.Contains("id") && step.Id <= 0) throw InvalidProposal();
            if (grid && xy)
            {
                step.X = WindowPixel(step.X, shot.Width);
                step.Y = WindowPixel(step.Y, shot.Height);
                if (xy2)
                {
                    step.X2 = WindowPixel(step.X2, shot.Width);
                    step.Y2 = WindowPixel(step.Y2, shot.Height);
                }
            }
            if ((xy || xy2) && (!image || node != null || !xy
                || step.X < 0 || step.Y < 0 || step.X >= shot.Width || step.Y >= shot.Height
                || (xy2 && (step.X2 < 0 || step.Y2 < 0 || step.X2 >= shot.Width || step.Y2 >= shot.Height))))
                throw new Failure("Model selected an invalid or unobserved point.");
            if (step.Amount != 0 && step.Op != "scroll" && step.Op != "wait") throw InvalidProposal();
            if (step.Text.Length != 0 && !new [] { "set", "append", "type", "keys", "say", "done" }.Contains(step.Op))
                throw InvalidProposal();
            switch (step.Op)
            {
                case "set": case "append":
                    if (node == null || !node.Editable || !names.Contains("text")) throw InvalidProposal();
                    break;
                case "click": case "double": case "point":
                    if ((node == null && !xy) || xy2) throw InvalidProposal();
                    break;
                case "focus": case "toggle":
                    if (node == null) throw InvalidProposal();
                    break;
                case "scroll":
                    if (xy || step.Amount == 0 || Math.Abs(step.Amount) > 30) throw InvalidProposal();
                    break;
                case "wait":
                    if (node != null || xy || step.Amount < 100 || step.Amount > 2000) throw InvalidProposal();
                    break;
                case "highlight":
                    if (node == null && (!xy2 || step.X2 <= step.X || step.Y2 <= step.Y)) throw InvalidProposal();
                    break;
                case "arrow": case "drag":
                    if (!xy2 || (step.X == step.X2 && step.Y == step.Y2)) throw InvalidProposal();
                    break;
                case "keys":
                    if (!Regex.IsMatch(step.Text, @"\A[a-zA-Z0-9=+\-]{1,40}\z") || node != null || xy)
                        throw InvalidProposal();
                    step.Text = step.Text.ToLowerInvariant();
                    break;
                case "type": case "say": case "done":
                    if (String.IsNullOrWhiteSpace(step.Text) || node != null || xy) throw InvalidProposal();
                    break;
                default: throw InvalidProposal();
            }
            return step;
        }
    }
}
