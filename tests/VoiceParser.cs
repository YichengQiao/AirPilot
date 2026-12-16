// Score transcripts using the actual local parser. No clicks or UI operations.
using System;
using System.IO;
using System.Text;
using AirPilot;

static class VoiceParser
{
    static Step Parse(string text, bool zh)
    {
        if (Local.StopWord(text)) return new Step { Op = "stop" };
        var form = new Shot {
            Nodes = {
                new Node { Id=1, Enabled=true, Name=zh ? "标题" : "Title", Editable=true, Role="edit" },
                new Node { Id=2, Enabled=true, Name=zh ? "备注" : "Notes", Editable=true, Role="edit" },
                new Node { Id=3, Enabled=true, Name=zh ? "保存" : "Save", Role="button" }
            }
        };
        return Local.Parse(form, text, new Step { Op="scroll", Amount=3 });
    }
    static int Main(string[] args)
    {
        string[] rows = File.ReadAllLines(args[0]);
        int accepted = 0, matched = 0;
        rows[0] += "\tparserAccepted\tsameAction";
        for (int i = 1; i < rows.Length; i++)
        {
            string[] cols = rows[i].Split('\t');
            bool zh = cols[2] == "zh-CN";
            Step expected = Parse(cols[3], zh), got = Parse(cols[4], zh);
            if (expected == null) { Console.Error.WriteLine("Unparseable test prompt " + i); return 1; }
            bool same = got != null && got.Op == expected.Op && got.Id == expected.Id &&
                got.Amount == expected.Amount && got.Text == expected.Text;
            if (got != null) accepted++;
            if (same) matched++;
            rows[i] += "\t" + (got != null ? "YES" : "NO") + "\t" + (same ? "YES" : "NO");
        }
        File.WriteAllLines(args[1], rows, new UTF8Encoding(true));
        Console.WriteLine("Parser accepted {0}/{2}, identical action and value {1}/{2}.", accepted, matched, rows.Length - 1);
        return 0;
    }
}
