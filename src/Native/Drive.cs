using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        // The app's takeover listener can distinguish events sent by this process.
        public const int InputTag = 0x4150494C;
        [StructLayout(LayoutKind.Sequential)]
        struct KeyInput { public ushort Key, Scan; public uint Flags, Time; public IntPtr Tag; }
        [StructLayout(LayoutKind.Sequential)]
        struct MouseInput { public int X, Y; public uint Data, Flags, Time; public IntPtr Tag; }
        [StructLayout(LayoutKind.Explicit)]
        struct InputUnion
        {
            [FieldOffset(0)] public KeyInput Keyboard;
            [FieldOffset(0)] public MouseInput Mouse;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct Input { public uint Type; public InputUnion Payload; }
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(PointPx point);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out PointPx point);
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int n);
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint number, Input[] inputs, int size);

        static void Activate(Shot shot, CancellationToken token)
        {
            Guard(shot, token);
            var hwnd = new IntPtr(shot.Target.Handle);
            if (GetForegroundWindow() != hwnd)
            {
                SetForegroundWindow(hwnd);
                for (int i = 0; i < 8 && GetForegroundWindow() != hwnd; i++) Pause(30, token);
            }
            EnsureForeground(shot, token);
        }

        static readonly int[] Modifiers = { 0x10, 0x11, 0x12, 0x5B, 0x5C };
        static void EnsureForeground(Shot shot, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (GetForegroundWindow().ToInt64() != shot.Target.Handle ||
                Owner(new IntPtr(shot.Target.Handle)) != shot.Target.Pid)
                throw new InvalidOperationException("Another window is in focus. Stopped.");
            foreach (int vk in Modifiers)
                if (GetAsyncKeyState(vk) < 0)
                    throw new InvalidOperationException("Release modifier keys and try again.");
        }

        static Input Key(ushort code, bool up, bool unicode)
        {
            var k = new KeyInput { Flags = up ? 2u : 0u, Tag = new IntPtr(InputTag) };
            if (unicode) { k.Scan = code; k.Flags |= 4; }
            else
            {
                k.Key = code;
                if (code >= 0x21 && code <= 0x28) k.Flags |= 1; // extended navigation
            }
            return new Input { Type = 1, Payload = new InputUnion { Keyboard = k } };
        }

        static Input Mouse(uint flags, int x = 0, int y = 0)
        {
            return new Input { Payload = new InputUnion { Mouse = new MouseInput {
                X = x, Y = y, Flags = flags, Tag = new IntPtr(InputTag) } } };
        }

        static void Send(params Input[] records)
        {
            int size = Marshal.SizeOf(typeof(Input));
            int count = (int)SendInput((uint)records.Length, records, size);
            if (count == records.Length) return;
            // Only release keys that this partial batch actually pressed.
            var held = new Stack<KeyInput>();
            for (int i = 0; i < count; i++)
            {
                if (records[i].Type != 1) continue;
                var k = records[i].Payload.Keyboard;
                if ((k.Flags & 2) == 0) held.Push(k);
                else if (held.Count != 0) held.Pop();
            }
            foreach (var k in held)
            {
                bool uni = (k.Flags & 4) != 0;
                SendInput(1, new[] { Key(uni ? k.Scan : k.Key, true, uni) }, size);
            }
            throw new InvalidOperationException("Windows interrupted input. Check the target before retrying.");
        }

        static readonly Dictionary<string, ushort> KeyCodes = new Dictionary<string, ushort>
        {
            {"tab", 9}, {"enter", 13}, {"return", 13}, {"space", 32}, {"escape", 27}, {"esc", 27},
            {"left", 37}, {"up", 38}, {"right", 39}, {"down", 40}, {"home", 36}, {"end", 35},
            {"pageup", 33}, {"pagedown", 34}, {"backspace", 8}, {"-", 189}, {"=", 187},
            {"f3", 114}, {"f5", 116}, {"f6", 117}, {"f11", 122}
        };

        static Input[] Chord(string text)
        {
            var parts = (text ?? "").ToLowerInvariant().Replace(" ", "").Replace("control+", "ctrl+").Split('+');
            string last = parts[parts.Length - 1];
            ushort code;
            if (last.Length == 1 && ((last[0] >= 'a' && last[0] <= 'z') || (last[0] >= '0' && last[0] <= '9')))
                code = char.ToUpperInvariant(last[0]);
            else if (!KeyCodes.TryGetValue(last, out code))
                throw new InvalidOperationException("That key is unavailable.");
            List<ushort> keys = new List<ushort>();
            for (int i = 0; i < parts.Length - 1; i++)
            {
                ushort modifier;
                if (parts[i] == "ctrl") modifier = 17;
                else if (parts[i] == "shift") modifier = 16;
                else if (parts[i] == "alt" && parts.Length == 2 && (last == "left" || last == "right")) modifier = 18;
                else throw new InvalidOperationException("That shortcut is unavailable.");
                if (keys.Contains(modifier)) throw new InvalidOperationException("Duplicate modifier.");
                keys.Add(modifier);
            }
            if ((keys.Contains(17) && (code == 13 || code == 27 || code == 87 || code == 86)) ||
                (keys.Contains(16) && code == 27))
                throw new InvalidOperationException("Use this shortcut manually.");
            keys.Add(code);
            return keys.Select(k => Key(k, false, false))
                .Concat(keys.AsEnumerable().Reverse().Select(k => Key(k, true, false))).ToArray();
        }

        static void Keyboard(Shot shot, Step step, CancellationToken token)
        {
            var focus = AutomationElement.FocusedElement;
            if (focus == null || !SafeElement(focus, shot.Target))
                throw new InvalidOperationException("Cannot verify the focused control.");
            string name = focus.Current.Name ?? "";
            if (SecretLabel.IsMatch(name) || Rules.Restricted(step, new Node { Name = name }))
                throw new InvalidOperationException("Complete this sensitive step yourself.");
            if (step.Op == "keys")
            {
                var chord = Chord(step.Text);
                GuardElement(shot, focus, token);
                if (!focus.Current.HasKeyboardFocus) throw new InvalidOperationException("Keyboard focus changed.");
                EnsureForeground(shot, token);
                Send(chord);
                return;
            }
            var role = focus.Current.ControlType;
            if (role != ControlType.Edit && role != ControlType.Document && role != ControlType.ComboBox)
                throw new InvalidOperationException("Focus an editable control first.");
            string text = step.Text ?? "";
            if (text.Length == 0 || text.Any(char.IsControl))
                throw new InvalidOperationException("Use a named field to enter multi-line text.");
            new System.Text.UnicodeEncoding(false, false, true).GetByteCount(text);
            // One Unicode scalar per batch. Re-check focus, modifiers, and
            // cancellation before dispatch so user takeover stops mid-string.
            for (int i = 0; i < text.Length; i++)
            {
                if (i != 0) Pause(Math.Max(3, Math.Min(15, 12000 / text.Length)), token);
                if ((i % 16) == 0) GuardElement(shot, focus, token);
                if (!focus.Current.HasKeyboardFocus || focus.Current.IsPassword)
                    throw new InvalidOperationException("Keyboard focus changed. Stopped.");
                EnsureForeground(shot, token);
                char ch = text[i];
                if (char.IsSurrogatePair(text, i))
                {
                    char low = text[++i];
                    Send(Key(ch, false, true), Key(ch, true, true), Key(low, false, true), Key(low, true, true));
                }
                else if (char.IsSurrogate(ch)) throw new InvalidOperationException("Invalid Unicode character.");
                else Send(Key(ch, false, true), Key(ch, true, true));
            }
        }

        static void CheckPoint(Shot shot, PointPx point, CancellationToken token)
        {
            EnsureForeground(shot, token);
            if (!Owned(WindowFromPoint(point), shot.Target))
                throw new InvalidOperationException("Another window covers that point.");
            foreach (Node n in shot.Nodes)
            {
                int x = point.X - shot.Left, y = point.Y - shot.Top;
                if (x >= n.X && y >= n.Y && x < n.X + n.W && y < n.Y + n.H &&
                    Rules.Restricted(new Step { Op = "click" }, n))
                    throw new InvalidOperationException("Complete this sensitive step yourself.");
            }
        }

        static int Absolute(int pixel, int offset, int extent)
        {
            if (extent <= 0 || pixel < offset || pixel >= offset + extent)
                throw new InvalidOperationException("Point outside the virtual screen.");
            return (int)Math.Min(65535, ((long)(pixel - offset) * 65536 + 32768) / extent);
        }

        static void Move(Shot shot, PointPx point, CancellationToken token)
        {
            CheckPoint(shot, point, token);
            int x = Absolute(point.X, GetSystemMetrics(76), GetSystemMetrics(78));
            int y = Absolute(point.Y, GetSystemMetrics(77), GetSystemMetrics(79));
            Send(Mouse(0xC001, x, y)); // absolute, virtual desktop, move
        }

        static void Pointer(Shot shot, Step step, Node node, CancellationToken token)
        {
            PointPx start = node == null ? At(shot, step.X, step.Y) :
                At(shot, node.X + node.W / 2, node.Y + node.H / 2);
            bool drag = step.Op == "drag";
            PointPx end = drag ? At(shot, step.X2, step.Y2) : start;
            if (GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0)
                throw new InvalidOperationException("Release mouse buttons first.");
            if (node == null) CheckPixels(shot, step, token);
            CheckPoint(shot, end, token);
            Move(shot, start, token);
            Pause(35, token);
            for (int click = 0; click < (step.Op == "double" ? 2 : 1); click++)
            {
                if (click != 0) Pause(45, token);
                Guard(shot, token);
                CheckPoint(shot, start, token);
                PointPx cursor;
                if (!GetCursorPos(out cursor) || cursor.X != start.X || cursor.Y != start.Y)
                    throw new InvalidOperationException("Pointer moved. Stopped.");
                Send(Mouse(2)); // button down
                try
                {
                    if (drag)
                    {
                        for (int i = 1; i <= 20; i++)
                        {
                            Pause(12, token);
                            Guard(shot, token);
                            Move(shot, new PointPx(start.X + (end.X - start.X) * i / 20,
                                start.Y + (end.Y - start.Y) * i / 20), token);
                        }
                    }
                }
                finally { Send(Mouse(4)); } // release even on cancellation or loss of target
            }
        }

        static Receipt Drive(Shot shot, Step step, Node node, CancellationToken token)
        {
            Activate(shot, token);
            if (step.Op == "keys" || step.Op == "type") Keyboard(shot, step, token);
            else if (step.Op == "click" || step.Op == "double" || step.Op == "drag")
                Pointer(shot, step, node, token);
            else throw new InvalidOperationException("Unsupported foreground action.");
            return Result(false, "Input dispatched. Verify the result in the selected window.");
        }
    }
}
