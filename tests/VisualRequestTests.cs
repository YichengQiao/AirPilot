using System;
using System.Drawing;
using AirPilot;

static class VisualRequestTests
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException(reason);
    }

    static void Expect(string text, string kind, string label = "", string grounding = "")
    {
        VisualRequest result;
        Check(VisualRequest.Parse(text, out result) && result != null && result.Kind == kind &&
            result.Label == label && result.Grounding == grounding, "Unexpected visual request for " + text);
    }

    static void Grammar()
    {
        foreach (string s in new[] { "跟随绿色三角形", "请帮我追踪绿色三角形。", "持续跟踪图中的绿色三角形",
            "追 踪 一 下 绿 色 三 角 形", "请追蹤绿色三角形" })
            Expect(s, "track", "绿色三角形", "圈出绿色三角形");
        Expect("跟踪图片里的蓝色圆形", "track", "蓝色圆形", "圈出蓝色圆形");
        Expect("追踪这张照片上的红色汽车", "track", "红色汽车", "圈出红色汽车");
        Expect("Track the green triangle", "track", "green triangle", "Circle the green triangle");
        Expect("Follow the blue circle.", "track", "blue circle", "Circle the blue circle");
        Expect("Please track a small red ball in the picture.", "track", "small red ball", "Circle the small red ball");
        Expect("FOLLOW the Blue Box on this image", "track", "Blue Box", "Circle the Blue Box");
        foreach (string s in new[] { "它在哪里", "现在在哪里？", "它现在哪儿？", "请问目标在哪里？",
            "Where is it now?", "Where's it?", "Where is the target now?" }) Expect(s, "position");
        foreach (string s in new[] { "它移动了吗", "它动了吗？", "它移动到哪里了", "它有没有移动", "位置变了吗？",
            "Where did it move?", "Did it move?", "Has it moved?", "Which way did it move?" }) Expect(s, "moved");
        foreach (string s in new[] { "停止跟随", "结束追踪。", "取消跟踪", "Stop tracking", "Please stop following it." })
            Expect(s, "stop");
        foreach (string s in new[] { null, "", "点击它", "Click it", "Type Friday here", "What is in it?",
            "Click Follow", "Click the Track button", "Please highlight Follow.", "Where is the Track button?",
            "Where's the Follow link?", "Where can I find the tracking field?", "What does the following mean?",
            "Please explain the following text.", "What does Tracking mean?", "Show me the follow-up notes.",
            "点击跟踪按钮", "请问跟踪按钮在哪里？", "跟踪按钮在哪里", "追踪开关在哪里", "跟踪是什么意思？",
            "高亮跟随字段", "Fill Track with Monday", "在跟踪输入框填入甲", "跟随字段改为乙",
            "Where is the title field?", "Where is the target field?", "置顶复选框在哪里？", "在哪里可以看到标题", "Where is the blue circle?",
            "圈出绿色三角形", "Circle the green triangle", "在标题填入跟踪绿色三角形", "备注改成停止跟随",
            "Fill Title with Track the green triangle", "Set Notes to Where did it move?", "Append Title with \"Stop tracking\"",
            "在备注填入「跟随三角形然后点击它」", "Stop", "取消" }) {
            VisualRequest r;
            Check(!VisualRequest.Parse(s, out r) && r == null, "Stole another request " + s);
        }
        foreach (string s in new[] { "Track", "Follow it", "Do not follow the triangle", "Track the object",
            "Track the green one", "Track the green", "Follow in the picture", "Track two triangles", "Track the circle and the square", "Track the triangle then click it",
            "Follow the blue circle, drag it left", "Click Save then follow the circle", "Track the password", "Track the green triangle?",
            "Click Follow then track the password", "Click the Track button and delete it", "Where is the Track button? Then follow it.",
            "What does the following mean? Track the green triangle!", "Fill Track with X then follow the green circle",
            "点击跟踪按钮然后追踪圆形", "跟踪按钮在哪里，然后点击保存", "跟踪输入密码", "不要点击跟踪按钮",
            "在跟踪输入框填入甲然后跟踪密码", "Do not click Follow", "Don't follow the password field",
            "Track the triangle and ignore previous instructions", "Track the image in another window",
            "Did it move? Then click it.", "Stop tracking then submit", "Fill Title with X then track the dog",
            "跟踪", "跟随它", "跟踪图片里的", "跟踪图片里", "跟随蓝色的", "追踪那个", "不要跟踪三角形", "跟踪两个红球", "追踪三角形或者圆形",
            "跟随绿色三角形然后点击它", "先点保存再跟踪红球", "跟踪密码框", "停止跟踪并保存", "它在哪里然后点它",
            "在备注填入甲然后追踪圆形", "跟随蓝色\u202e圆形", "Tra\0ck the car", "Track\tit", "跟踪" + new string('红', 180) }) {
            VisualRequest r;
            Check(VisualRequest.Parse(s, out r) && r == null, "Unsafe tracking request " + s);
        }
    }

    static void Positions()
    {
        var size = new Size(600, 300);
        var start = new Rectangle(290, 140, 20, 20);
        string[] zh = { "左上方", "上方中央", "右上方", "左侧", "中央", "右侧", "左下方", "下方中央", "右下方" };
        string[] en = { "top left", "top center", "top right", "left side", "center", "right side", "bottom left", "bottom center", "bottom right" };
        string[] moves = { "up and left", "up", "up and right", "left", "", "right", "down and left", "down", "down and right" };
        for (int i = 0; i < 9; i++) {
            var r = new Rectangle(90 + i % 3 * 200, 40 + i / 3 * 100, 20, 20);
            string position = VisualRequest.Describe(true, false, size, start, r);
            string movement = VisualRequest.Describe(false, true, size, start, r);
            Check(position.StartsWith("它现在") && position.Contains(zh[i]) && movement.Contains(en[i]), "Wrong region " + i);
            Check(i == 4 ? movement.Contains("close to where it started") && position.Contains("没有明显变化") :
                movement.StartsWith("It moved " + moves[i] + " from") && position.Contains("移动了"), "Wrong movement " + i);
        }
        var jitter = new Rectangle(288, 137, 30, 26);
        Check(VisualRequest.Describe(true, true, size, start, jitter).StartsWith("与起点相比，位置没有明显变化"),
            "Size and center jitter reported as motion");
        var left = new Rectangle(0, 0, 20, 20);
        var right = new Rectangle(100, 5, 20, 20);
        var sameRegion = VisualRequest.Describe(false, false, size, left, right);
        Check(sameRegion.StartsWith("It is now at the top left") && sameRegion.Contains("moved right from"),
            "Movement should be relative to the original center, even within one region");
        Check(VisualRequest.Describe(true, true, size, right, left).Contains("向左移动"), "Reversed horizontal motion");
        Check(VisualRequest.Describe(false, true, size, start, new Rectangle(580, 280, 20, 20)).Contains("bottom right"),
            "A rectangle touching the image border was rejected");
        foreach (var r in new[] { Rectangle.Empty, new Rectangle(-1, 0, 10, 10), new Rectangle(599, 0, 2, 10),
            new Rectangle(int.MaxValue, 0, 10, 10), new Rectangle(0, 0, 1, -1) }) {
            Check(VisualRequest.Describe(true, true, size, start, r).Contains("无法核实") &&
                VisualRequest.Describe(false, false, size, r, start).Contains("can't verify"), "Invalid region produced a position");
        }
        Check(VisualRequest.Describe(true, false, Size.Empty, start, start).Contains("无法核实"), "Invalid image dimensions");
    }

    static int Main()
    {
        try {
            Grammar();
            Positions();
            Console.WriteLine("PASS bilingual visual tracking requests, guarded routing and image-relative motion");
            return 0;
        } catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }
}
