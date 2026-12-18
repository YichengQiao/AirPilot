using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using AirPilot;

static class GuideReplyTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static Step Expect(string text, string op, string value = "")
    {
        Step step;
        Check(GuideReply.TryParse(text, out step) && step != null && step.Op == op &&
            step.Text == value && step.Id == 0 && step.X == -1, "Wrong guide intent for " + text);
        return step;
    }

    static void Refuse(string text)
    {
        Step step;
        Check(GuideReply.TryParse(text, out step) && step == null, "Unsafe reply escaped local refusal: " + text);
    }

    static void Grammar()
    {
        foreach (var sample in new[] {
            new[] { "请在这里填入 api。", "api", "api。" },
            new[] { "Please fill it with api.", "api", "api." },
            new[] { "Type api here.", "api", "api" },
            new[] { "Append api. here!", "api.", "api." },
            new[] { "Fill it with ‘api’.", "api", "api" },
            new[] { "在这里追加「  X！  」。", "  X！  ", "  X！  " }
        }) {
            Step intent;string literal;
            Check(GuideReply.TryParse(sample[0],out intent,out literal) && intent!=null &&
                intent.Text==sample[1] && literal==sample[2],"Wrong original value "+sample[0]);
        }
        foreach (string s in new[] { "点击它", "请点这里。", "点一下那个", "点击此处", "点击那个按钮",
            "Click it.", "Please click that!", "Click here", "Click that button." })
            Expect(s, "click");
        foreach (string s in new[] { "在这里输入 MiX42", "在这里填入 MiX42。", "把它改成 MiX42", "在高亮的输入框填入 MiX42",
            "type MiX42 here", "PUT MiX42 THERE", "fill it with MiX42", "Set that to MiX42", "type MiX42 into the highlighted field" })
            Expect(s, "set", "MiX42");
        Expect("在这里追加 明天下午三点", "append", "明天下午三点");
        Expect("Append Q3 notes here.", "append", "Q3 notes");
        Expect("切换它", "toggle");
        Expect("Toggle it.", "toggle");
        Expect("Highlight it again.", "highlight");
        Expect("再标一下", "highlight");
        Expect("这里的内容是什么？", "read");
        Expect("读取那个", "read");
        Expect("What is in it?", "read");
        Expect("What's in the highlighted field?", "read");
        Expect("在这里填入「请停止，然后点击保存。」", "set", "请停止，然后点击保存。");
        Expect("把它改成“  备注 Alpha  ”", "set", "  备注 Alpha  ");
        Expect("Type \"First, then CLICK Save!\" here.", "set", "First, then CLICK Save!");
        Expect("Append 'Click it then type here' here.", "append", "Click it then type here");
        Expect("Fill it with ‘Don’t remove this.’", "set", "Don’t remove this.");
        foreach (string s in new[] { "Click it then click Save", "Click Save, then click it", "type A then click Save here",
            "Fill it with A and press Enter", "Fill it with X or Y", "Do not click it", "Don't toggle it", "Click it?",
            "click it twice", "Double click that", "Move it", "Delete it", "Type here", "Fill it with",
            "type \"A\" and \"B\" here", "Type \"unfinished here", "fill it with \" \"", "fill it with \"A\nB\"",
            "Click\tit", "Click i\u200Bt", "Append A\0B here", "在这里输入「A\u202eB」", "在这里填入", "把它改成", "改为高亮那个",
            "不要点击它", "点这里然后提交", "点击保存然后点这里", "在这里输入 A 并点击保存", "在这里追加“未结束",
            "在这里填入「甲」再填入「乙」", "在这里填入“”", "点这里或那里", "把它改成那个", "put this there",
            "Type " + new string('x', 513) + " here", "填入备注 X 然后点这里",
            "Fill Title with Alpha and click it", "在备注填入甲并点击它",
            "It", "That one?", "Here.", "它", "这里", "那个", "What about it?", "Where is it?",
            "What's its value?", "What does it say?", "这里写着什么？", "Read its contents",
            "How can I use it to click Save?", "How do I fill it?", "Why not click it?", "这里不要点",
            "How can I use it? Then click Save", "What is happening here and click Save?",
            "这里显示了什么，然后点击保存", "这里显示了什么并读取标题", "在这里填入 X 然后显示帮助" })
            Refuse(s);
        foreach (string s in new[] { null, "", "Click Title", "Click Itinerary", "Click item 4", "Click Ethernet",
            "在标题填入 Alpha", "把标题改成 Beta", "改成 Beta", "改为 Alpha", "Change to Beta", "Change to here",
            "Fill Title with Type X here", "Fill Notes with \"Click it then stop\"", "在备注输入「点击它」", "在备注填入这里",
            "把浏览器的代号追加到这个窗口的备注", "选择右侧那个", "在其它备注填入星期天", "Hereford", "Stop", "再来一次",
            "What is happening here?", "What's going on there?", "How can I use it?", "What can I do here?",
            "How does it work?", "Why is it disabled?", "What does it mean?", "What's it for?",
            "这里显示了什么", "这里发生了什么？", "请问这里刚才发生了什么？", "这里可以做什么？",
            "这个怎么用？", "如何使用它？", "它有什么作用？", "这里是什么意思" }) {
            Step intent;
            Check(!GuideReply.TryParse(s, out intent) && intent == null, "Stole an unrelated command: " + s);
        }
    }

    static void Location(bool chinese)
    {
        var scene = new Shot();
        var field = Field();
        field.Name = chinese ? "置顶" : "Pin";
        var box = new Node { Id = 7, Role = "checkbox", Enabled = true, Name = field.Name, Value = "Off" };
        scene.Nodes.Add(field);
        scene.Nodes.Add(box);
        string ask = chinese ? "置顶复选框在哪里？" : "Where is the Pin checkbox?";
        string other = chinese ? "请问置顶输入框在哪儿？" : "Where can I find the Pin text box?";
        foreach (string question in new[] { ask, other }) {
            Step intent;
            Check(!GuideReply.TryParse(question, out intent), "Named location question taken as a reply");
            var step = Local.Parse(scene, question, null);
            Check(step != null && step.Op == "highlight" && !Rules.Writes(step) &&
                step.Id == (question == ask ? box.Id : field.Id), "Wrong role for " + question);
        }
        Check(Local.Parse(scene, chinese ? "置顶按钮在哪里？" : "Where is the Pin button?", null) == null,
            "A missing role fell back to a different control");
        var literal=Local.Parse(scene,chinese ? "在置顶填入会议在哪里" : "Fill Pin with Where is the meeting?",null);
        Check(literal!=null && literal.Op=="set" && literal.Id==field.Id &&
            literal.Text==(chinese ? "会议在哪里" : "Where is the meeting?"),"A literal question was mistaken for a location request");
        var choices = new List<Step>();
        Check(Local.Parse(scene, chinese ? "置顶在哪里？" : "Where is Pin?", null, null, choices) == null &&
            choices.Count == 2, "Unqualified duplicate name did not require clarification");
        scene.Nodes.Add(new Node { Id = 11, Name = box.Name, Enabled = true, Role = "checkbox" });
        choices.Clear();
        Check(Local.Parse(scene, ask, null, null, choices) == null && choices.Count == 2 &&
            choices.TrueForAll(s => s.Op == "highlight" && (s.Id == 7 || s.Id == 11)),
            "A field was included among matching checkboxes");
    }

    static Node Field(string value = "before")
    {
        using (var sha = SHA256.Create())
            return new Node { Id = 3, Name = "Notes", Role = "field", RuntimeKey = "42,3", Enabled = true, Editable = true,
                Value = value, ValueHash = Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(value))) };
    }

    static void NamedLiterals()
    {
        var scene = new Shot();
        var field = Field();
        scene.Nodes.Add(field);
        foreach (var sample in new[] {
            new[] { "Fill Notes with “api”.", "set", "api" },
            new[] { "Append Notes with \"  api.  \"!", "append", "  api.  " },
            new[] { "Fill Notes with ‘Don’t.’", "set", "Don’t." },
            new[] { "Fill Notes with ‘Don’t wait then click Save’.", "set", "Don’t wait then click Save" },
            new[] { "Type \"Click it then stop\".", "set", "Click it then stop" },
            new[] { "在备注填入「api.」。", "set", "api." },
            new[] { "在备注追加“  具体时间？ ”！", "append", "  具体时间？ " },
            new[] { "填入「第一行\n第二行」", "set", "第一行\n第二行" },
            new[] { "在备注填入“「原样」”", "set", "「原样」" }
        }) {
            field.Name = sample[0][0] < 128 ? "Notes" : "备注";
            var step = Local.Parse(scene, sample[0], null);
            Check(Local.Commands(sample[0]).Length == 1 && step != null && step.Id == field.Id &&
                step.Op == sample[1] && step.Text == sample[2], "Incorrect quoted value: " + sample[0]);
        }
        field.Name = "Notes";
        Check(Local.Commands("在备注填入‘原文’然后点击保存").Length==2,"A closing quote swallowed the next step.");
        foreach (string value in new[] { "api.", "What?", "备注。", "‘unfinished", "api”", "“api」。",
            "“api”..", "“a” and “b”", "\"a\" \"b\"", "「incomplete。", "“", "’" }) {
            var step = Local.Parse(scene, "Fill “Notes” with " + value, null);
            Check(step != null && step.Id == field.Id && step.Text == value, "Damaged literal: " + value);
        }
    }

    static void Binding()
    {
        var set = Expect("Type Hi here", "set", "Hi");
        var append = Expect("在这里追加 X", "append", "X");
        var read = Expect("what is in it", "read");
        var click = Expect("点这里", "click");
        var toggle = Expect("toggle it", "toggle");
        var mark = Expect("再标一次", "highlight");
        var field = Field("备注");
        Check(GuideReply.Bind(new Step { Op="set",Text="👩‍💻" },field)!=null &&
            GuideReply.Bind(new Step { Op="set",Text="a\u200db" },field)==null &&
            GuideReply.Bind(new Step { Op="append",Text="abc\u202e" },field)==null,"Unsafe or broken Unicode edit");
        var button = new Node { Id = 4, Name = "Save", Role = "button", RuntimeKey = "42,4", Enabled = true };
        var box = new Node { Id = 5, Name = "Notify", Role = "checkbox", RuntimeKey = "42,5", Enabled = true, Value = "Off" };
        set.X = set.Y = 90; set.Id = 100; set.Why = "stale";
        var bound = GuideReply.Bind(set, field);
        Check(bound != null && bound != set && bound.Id == field.Id && bound.Op == "set" && bound.Text == "Hi" &&
            bound.X == -1 && bound.Y == -1 && bound.Why == "" && set.Id == 100 && field.Value == "备注", "Reused stale identity");
        Check(GuideReply.Bind(append, field).Text == "X" && GuideReply.Bind(read, field).Text == "", "Leaked field text");
        Check(GuideReply.Bind(click, button).Id == 4 && GuideReply.Bind(toggle, box).Id == 5, "Wrong control binding");
        box.Name="Pin";
        Check(GuideReply.Bind(toggle,box)!=null,"A pin checkbox is not a PIN entry");
        box.Name="Pin note";
        Check(GuideReply.Bind(toggle,box)!=null,"English practice checkbox was blocked");
        box.Name="Show PIN";
        Check(GuideReply.Bind(toggle,box)==null,"Protected PIN checkbox");
        box.Name="Pin note";
        var code=Field();code.Name="PIN";
        Check(GuideReply.Bind(read,code)==null && GuideReply.Bind(set,code)==null,"Protected PIN entry");
        foreach (var n in new[] { field, button, box }) {
            Check(GuideReply.Bind(mark, n).Id == n.Id, "Missing mark");
            foreach (var op in new[] { "keys", "type", "drag", "scroll", "focus", "double", "unknown" })
                Check(GuideReply.Bind(new Step { Op = op }, n) == null, "Raw input accepted");
        }
        Check(GuideReply.Bind(click, field) == null && GuideReply.Bind(toggle, field) == null &&
            GuideReply.Bind(click, box) == null && GuideReply.Bind(read, button) == null &&
            GuideReply.Bind(set, button) == null && GuideReply.Bind(toggle, button) == null, "Control role mismatch");
        box.Value = "Indeterminate";
        Check(GuideReply.Bind(toggle, box) == null, "Ambiguous toggle state");
        field.Editable = false;
        Check(GuideReply.Bind(set, field) == null && GuideReply.Bind(append, field) == null &&
            GuideReply.Bind(read, field).Id == field.Id, "Read-only field handling");
        Check(GuideReply.Bind(append, Field(new string('a', 512))) == null, "Unchecked append length");
        foreach (Action<Node> corrupt in new Action<Node>[] { n => n.Id = 0, n => n.Name = " ", n => n.Enabled = false,
            n => n.RuntimeKey = null, n => n.ValueHash = null, n => n.Value = "different", n => n.ValueClipped = true,
            n => n.Role = "document", n => n.Role = "combobox", n => n.Name = "Password", n => n.Name = "访问令牌",
            n => n.Name = "API key", n => n.Name = "验证码", n => n.Name = "Address and search bar" }) {
            var invalid = Field();
            corrupt(invalid);
            Check(GuideReply.Bind(set, invalid) == null && GuideReply.Bind(read, invalid) == null &&
                GuideReply.Bind(mark, invalid) == null, "Unsafe field accepted");
        }
        foreach (var label in new[] { "Send", "Delete account", "支付", "提交", "清空", "Buy now", "退出", "Submit_Order", "Log-out" }) {
            button.Name = label;
            Check(GuideReply.Bind(click, button) == null, "Dangerous button accepted");
        }
        Check(GuideReply.Bind(null, field) == null && GuideReply.Bind(set, null) == null &&
            GuideReply.Bind(new Step { Op = "set", Text = "x\0y" }, Field()) == null, "Invalid input accepted");
    }

    static void EarlyField()
    {
        var scene=new Shot();
        var n=Field();
        scene.Nodes.Add(n);
        foreach(string value in new[]{"Fill Notes","Please fill NOTES with.","Set Notes to","Append Notes.",
            "在备注","请在备注填入。","把备注改成","向备注追加"}) {
            n.Name=value[0]<128?"Notes":"备注";
            Check(SpokenField.EditPrefix(scene,value)==n && !SpokenField.Names(value,SpokenField.Stamp(n.Name)),
                "Missing or actionable prefix: "+value);
        }
        n.Name="Notes";
        foreach(string value in new[]{"Fhil notes with.","Fhill Notes with Green.","Fillll Notes with green."})
            Check(SpokenField.EditPrefix(scene,value)==n && Local.Parse(scene,value,null)==null &&
                !SpokenField.Names(value,SpokenField.Stamp("Notes")),"Recovered verb escaped a preview");
        foreach(string value in new[]{"Fhil Notes","Fhil Note with","File Notes with","Fhill Notes with green then click Save"})
            Check(SpokenField.EditPrefix(scene,value)==null,"Unclear preview: "+value);
        foreach(string value in new[]{null,"","Fill Note","Fill Notes with text","Don't fill Notes","Click Notes",
            "Fill Notes then Save","Fill Notes\n","Fill Notes\u202e","Fill #3","请在备注","Fill Notes?"})
            Check(SpokenField.EditPrefix(scene,value)==null,"Unclear prefix: "+value);
        var other=Field();other.Id=4;other.RuntimeKey="42,4";scene.Nodes.Add(other);
        Check(SpokenField.EditPrefix(scene,"Fill Notes")==null,"Duplicate name");
        foreach(var pair in new[]{new[]{"Notes","Notes with Green","Fill Notes with Green"},
            new[]{"备注","备注填入 Green","在备注填入 Green"}}) {
            n.Name=pair[0];other.Name=pair[1];
            var step=Local.Parse(scene,pair[2],null);
            Check(SpokenField.EditPrefix(scene,pair[2])==null && step!=null && step.Id==n.Id,
                "A field name swallowed a value: "+pair[2]);
        }
        scene.Nodes.Remove(other);
        foreach(string name in new[]{"Password","API key","it","here","这个","这里"}) {
            n.Name=name;
            Check(SpokenField.EditPrefix(scene,(name[0]<128?"Fill ":"在")+name)==null,"Unsafe prefix "+name);
        }
        n.Name="Notes";n.ValueClipped=true;
        Check(SpokenField.EditPrefix(scene,"Fill Notes")==null,"Clipped baseline");
    }

    static void NamedSpeech()
    {
        string notes=SpokenField.Stamp("Notes"),zh=SpokenField.Stamp("备注");
        foreach(string request in new[]{"Highlight Notes","Please highlight NOTES.","Point at Notes",
            "Show me Notes!","Where is the Notes field?","Where can I find the Notes text box?"})
            Check(SpokenField.Names(request,notes),"Lost a complete spoken label: "+request);
        foreach(string request in new[]{"高亮备注。","请帮我标出备注","请问备注输入框在哪里？","备注在哪儿"})
            Check(SpokenField.Names(request,zh),"Lost a complete Chinese label: "+request);
        foreach(string request in new[]{"",null,"Highlight Note","Highlight Title","Highlight #1",
            "Click Notes","Highlight Notes then click Save","Highlight Notes\n","Highlight it","Type Notes here",
            "Highlight No tes","马上高亮备注","高亮备","高亮备注然后点击保存","高亮标题","点击备注","高亮这里"})
            Check(!SpokenField.Names(request,notes) && !SpokenField.Names(request,zh),
                "A loose or unsafe transcript confirmed a marker: "+request);
        Check(!SpokenField.Names("Highlight it",SpokenField.Stamp("it")) &&
            !SpokenField.Names("Highlight #1",SpokenField.Stamp("#1")) &&
            !SpokenField.Names("Where is the Notes button?",notes) &&
            !SpokenField.Names("高亮备注",null),"An unbound label was accepted");
    }

    static int Main()
    {
        try {
            Grammar();
            Location(false);
            Location(true);
            NamedLiterals();
            Binding();
            EarlyField();
            NamedSpeech();
            Console.WriteLine("PASS bilingual guide replies, help questions, role disambiguation and safe binding");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
