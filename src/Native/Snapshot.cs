using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

        // UIA identities never leave this process. Model-facing IDs are local
        // to a single frame, not reusable references to controls on later pages.
        sealed class Anchor
        {
            public AutomationElement Element;
            public int[] RuntimeId;
            public byte[] ValueDigest;
        }
        sealed class Frame
        {
            public Dictionary<int, Anchor> Anchors = new Dictionary<int, Anchor>();
            // A foreign child may already have suppressed the image before a
            // password field appears. Keep its identity, never its name/value.
            public readonly List<string> ProtectedIds = new List<string>();
            public int Visited;
            public string Caption, Class;
            public int[] Root;
        }
        static readonly ConditionalWeakTable<Shot, Frame> Frames = new ConditionalWeakTable<Shot, Frame>();
        static readonly Regex SecretLabel = new Regex(
            @"(密码|验证码|密钥|口令|安全码|助记词|(?:^|\b)(?:password|passcode|passphrase|secret|recovery phrase|security code|one[ -]?time code|api[ _-]?key|(?:access|auth|refresh) token|cvv|otp)\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        static bool SameSurface(Shot before, Shot after)
        {
            Frame a, b;
            return Frames.TryGetValue(before, out a) && Frames.TryGetValue(after, out b) &&
                a.Caption == b.Caption && a.Class == b.Class && a.Root != null &&
                b.Root != null && a.Root.SequenceEqual(b.Root) &&
                a.ProtectedIds.SequenceEqual(b.ProtectedIds);
        }

        static byte[] Digest(string value)
        {
            using (var hash = SHA256.Create())
                return hash.ComputeHash(Encoding.Unicode.GetBytes(value ?? ""));
        }

        static string Clip(string text, int count)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= count) return text;
            return text.Substring(0, char.IsHighSurrogate(text[count - 1]) ? count - 1 : count) + "…";
        }

        static T Pattern<T>(AutomationElement e, AutomationPattern pattern) where T : class
        {
            object obj;
            return e.TryGetCurrentPattern(pattern, out obj) ? obj as T : null;
        }

        static string Role(ControlType type)
        {
            if (type == ControlType.Edit) return "field";
            if (type == ControlType.Hyperlink) return "link";
            if (type == ControlType.SplitButton) return "button";
            if (type == ControlType.RadioButton) return "radio";
            if (type == ControlType.Group || type == ControlType.Pane || type == ControlType.TitleBar ||
                type == ControlType.Window || type == ControlType.Separator || type == ControlType.ToolBar ||
                type == ControlType.MenuBar || type == ControlType.ScrollBar || type == ControlType.Thumb)
                return "";
            string name = type.ProgrammaticName;
            return name.Substring(name.LastIndexOf('.') + 1).ToLowerInvariant();
        }

        static bool Place(Node node, System.Windows.Rect r, Shot shot)
        {
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return false;
            node.X = Math.Max(0, (int)Math.Floor(r.Left) - shot.Left);
            node.Y = Math.Max(0, (int)Math.Floor(r.Top) - shot.Top);
            node.W = Math.Min(shot.Width, (int)Math.Ceiling(r.Right) - shot.Left) - node.X;
            node.H = Math.Min(shot.Height, (int)Math.Ceiling(r.Bottom) - shot.Top) - node.Y;
            return node.W > 0 && node.H > 0;
        }

        static void Walk(AutomationElement e, Shot shot, Frame frame, int depth, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (++frame.Visited > 3500 || depth > 60)
            {
                shot.Sensitive = true;
                return;
            }
            var c = e.Cached;
            if (c.IsPassword || c.ProcessId != shot.Target.Pid)
            {
                // Never read the name, value, or descendants of a protected field.
                // An embedded foreign process must not be included in an image.
                shot.Sensitive = true;
                if (c.IsPassword && c.ProcessId == shot.Target.Pid)
                    frame.ProtectedIds.Add(string.Join(".", e.GetRuntimeId()));
                return;
            }
            string role = Role(c.ControlType);
            Node node = new Node { Role = role, Enabled = c.IsEnabled };
            if (depth != 0 && role != "" && !c.IsOffscreen && Place(node, c.BoundingRectangle, shot))
            {
                // A truncated table cannot vouch for the privacy of the entire
                // image. Suppress it before skipping any field-level checks.
                if (shot.Nodes.Count >= 450)
                {
                    shot.Sensitive = true;
                    return;
                }
                var a = new Anchor { Element = e, RuntimeId = e.GetRuntimeId() };
                // Do not cache ValueProperty or NameProperty on an entire subtree.
                // Query each name only after checking IsPassword on all ancestors.
                if (e.Current.IsPassword)
                {
                    shot.Sensitive = true;
                    frame.ProtectedIds.Add(string.Join(".", a.RuntimeId));
                    return;
                }
                node.Name = Clip((e.Current.Name ?? "").Trim(), 180);
                if (role == "field" || role == "combobox" || role == "document")
                {
                    IntPtr edit = EditHandle(e, shot.Target);
                    if (SecretLabel.IsMatch(node.Name) || (edit != IntPtr.Zero && ProtectedEdit(edit)))
                    {
                        shot.Sensitive = true;
                        frame.ProtectedIds.Add(string.Join(".", a.RuntimeId));
                        return;
                    }
                    ValuePattern p = Pattern<ValuePattern>(e, ValuePattern.Pattern);
                    if (p != null && !e.Current.IsPassword)
                    {
                        string value = p.Current.Value ?? "";
                        node.Editable = !p.Current.IsReadOnly;
                        node.Value = Clip(value, 512);
                        a.ValueDigest = Digest(value);
                    }
                    else if (p == null && edit != IntPtr.Zero)
                    {
                        string value = ClassicValue(e, shot.Target);
                        if (value != null)
                        {
                            node.Editable = true;
                            node.Value = Clip(value, 512);
                            a.ValueDigest = Digest(value);
                        }
                    }
                }
                if (role == "checkbox")
                {
                    TogglePattern p = Pattern<TogglePattern>(e, TogglePattern.Pattern);
                    if (p != null) node.Value = p.Current.ToggleState.ToString();
                }
                if (node.Name.Length != 0 || (role != "text" && role != "image" && role != "custom"))
                {
                    node.Id = shot.Nodes.Count + 1;
                    shot.Nodes.Add(node);
                    frame.Anchors.Add(node.Id, a);
                }
            }
            var children = e.CachedChildren;
            if (children == null) return;
            foreach (AutomationElement child in children)
            {
                if (frame.Visited > 3500) break;
                try { Walk(child, shot, frame, depth + 1, token); }
                catch (ElementNotAvailableException) { shot.Sensitive = true; }
                catch (COMException) { shot.Sensitive = true; }
                catch (InvalidOperationException) { shot.Sensitive = true; }
            }
        }

        static Shot ReadTree(Target target, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (target == null) throw new InvalidOperationException("Select an application first.");
            var shot = new Shot { Target = new Target {
                Handle = target.Handle, Born = target.Born, Pid = target.Pid,
                Title = target.Title, Name = target.Name } };
            target = shot.Target;
            if (!Bounds(target, out shot.Left, out shot.Top, out shot.Width, out shot.Height))
                throw new InvalidOperationException("Select a visible application window.");
            Guard(shot, token);
            var request = new CacheRequest { TreeScope = TreeScope.Subtree, TreeFilter = Automation.ControlViewCondition };
            request.Add(AutomationElement.ProcessIdProperty);
            request.Add(AutomationElement.IsPasswordProperty);
            request.Add(AutomationElement.IsEnabledProperty);
            request.Add(AutomationElement.IsOffscreenProperty);
            request.Add(AutomationElement.ControlTypeProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            IntPtr hwnd = new IntPtr(target.Handle);
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root == null || root.Current.ProcessId != target.Pid)
                throw new InvalidOperationException("Cannot identify the application window.");
            Frame frame = Frames.GetOrCreateValue(shot);
            frame.Root = root.GetRuntimeId();
            frame.Class = WindowClass(hwnd);
            var caption = new StringBuilder(512);
            GetWindowText(hwnd, caption, caption.Capacity);
            shot.Target.Title = frame.Caption = caption.ToString();
            Walk(root.GetUpdatedCache(request), shot, frame, 0, token);
            Guard(shot, token);
            return shot;
        }

        static byte[] ImageOf(Shot shot, CancellationToken token)
        {
            if ((long)shot.Width * shot.Height > 24000000)
                throw new InvalidOperationException("Window too large for capture. Resize the window first.");
            using (var bitmap = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Black);
                    IntPtr hdc = g.GetHdc();
                    // PW_RENDERFULLCONTENT. Deliberately no screen-copy fallback.
                    try
                    {
                        if (!PrintWindow(new IntPtr(shot.Target.Handle), hdc, 2))
                            throw new InvalidOperationException("This application did not allow a window capture.");
                    }
                    finally { g.ReleaseHdc(hdc); }
                }
                Guard(shot, token);
                bool blank = true;
                for (int y = 0; blank && y < shot.Height; y += Math.Max(1, shot.Height / 24))
                    for (int x = 0; blank && x < shot.Width; x += Math.Max(1, shot.Width / 24))
                        blank = (bitmap.GetPixel(x, y).ToArgb() & 0xffffff) == 0;
                if (blank) return null;
                using (var output = new MemoryStream())
                {
                    bitmap.Save(output, ImageFormat.Jpeg);
                    return output.ToArray();
                }
            }
        }

        public static Shot Capture(Target target, bool includeImage, CancellationToken token)
        {
            using (new PhysicalPixels())
            {
                Shot first = ReadTree(target, token);
                if (!includeImage || first.Sensitive) return first;
                byte[] jpeg = ImageOf(first, token);
                Shot last = ReadTree(target, token);
                Guard(first, token);
                if (jpeg != null && !last.Sensitive && SameSurface(first, last)) last.Jpeg = jpeg;
                return last;
            }
        }

        static Anchor Reference(Shot shot, int id)
        {
            Frame frame;
            Anchor anchor;
            if (!Frames.TryGetValue(shot, out frame) || !frame.Anchors.TryGetValue(id, out anchor))
                throw new InvalidOperationException("Unknown control. Preview the window again.");
            return anchor;
        }

        static bool SameReference(Anchor before, Anchor after)
        {
            return before.RuntimeId != null && after.RuntimeId != null &&
                before.RuntimeId.SequenceEqual(after.RuntimeId) &&
                (before.ValueDigest == null ? after.ValueDigest == null :
                    after.ValueDigest != null && before.ValueDigest.SequenceEqual(after.ValueDigest));
        }

        // Direct coordinates have no UIA identity. Check the approved pixels
        // again immediately before using them, including the destination of a
        // drag. Compare patches instead of the whole image to tolerate clocks.
        static void CheckPixels(Shot shot, Step step, CancellationToken token)
        {
            byte[] next = ImageOf(shot, token);
            if (shot.Jpeg == null || next == null)
                throw new InvalidOperationException("Direct pointer input needs a fresh, visible window image.");
            using (var oldStream = new MemoryStream(shot.Jpeg))
            using (var newStream = new MemoryStream(next))
            using (var before = new Bitmap(oldStream))
            using (var after = new Bitmap(newStream))
            {
                CheckPatch(before, after, step.X, step.Y);
                if (step.Op == "drag") CheckPatch(before, after, step.X2, step.Y2);
            }
            Guard(shot, token);
        }

        static void CheckPatch(Bitmap before, Bitmap after, int x, int y)
        {
            if (before.Size != after.Size || x < 0 || y < 0 || x >= before.Width || y >= before.Height)
                throw new InvalidOperationException("Invalid pointer location.");
            int changed = 0;
            for (int yy = Math.Max(0, y - 16); yy < Math.Min(before.Height, y + 17); yy++)
                for (int xx = Math.Max(0, x - 16); xx < Math.Min(before.Width, x + 17); xx++)
                {
                    Color a = before.GetPixel(xx, yy), b = after.GetPixel(xx, yy);
                    if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 75 && ++changed > 20)
                        throw new InvalidOperationException("The image at the pointer changed. Preview again.");
                }
        }
    }
}
