using System.Collections.Generic;

namespace AirPilot
{
    public enum PointerSpeed { Fast, Normal, Slow }

    public sealed class Target
    {
        public long Handle, Born;
        public int Pid;
        public string Name = "", Title = "";
        public override string ToString() { return Title + "  ·  " + Name; }
    }

    public sealed class Node
    {
        internal string RuntimeKey { get; set; }
        internal string ValueHash { get; set; }
        internal bool ValueClipped { get; set; }
        public int Id, X, Y, W, H;
        public string Role = "", Name = "", Value = "";
        public bool Editable, Enabled;
    }

    // Node and pointer coordinates are physical pixels relative to the window.
    public sealed class Shot
    {
        internal string SheetName { get; set; }
        // Local UI Automation identities are never included in planner requests.
        internal string Surface { get; set; }
        public Target Target;
        public int Left, Top, Width, Height;
        public List<Node> Nodes = new List<Node>();
        public byte[] Jpeg;
        public bool Sensitive;
    }

    public sealed class Step
    {
        internal string ListStamp { get; set; }
        internal string Surface { get; set; }
        internal string RuntimeKey { get; set; }
        public string Op = "", Text = "", Why = "";
        public int Id, X = -1, Y = -1, X2 = -1, Y2 = -1, Amount;
    }
    public sealed class Receipt
    {
        public bool Verified;
        public string Detail = "";
    }
    public sealed class ModelConfig
    {
        public string Provider = "", Endpoint = "", Model = "", Key = "";
        public string CustomInstructions = "";
        public bool SendImage;
    }
}
