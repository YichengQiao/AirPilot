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
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(PointPx point, uint flags);
        [DllImport("user32.dll")] static extern bool GetCursorPos(out PointPx point);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window,out NativeRect rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window,ref PointPx point);
        [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
        [DllImport("user32.dll")] static extern int GetSystemMetrics(int n);
#if !AIRPILOT_DRIVE_LAB
        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint number, Input[] inputs, int size);
#endif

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

        static void Send(CancellationToken token, params Input[] records)
        {
#if AIRPILOT_DRIVE_LAB
            LabSend(token,records);
#else
            int size = Marshal.SizeOf(typeof(Input));
            token.ThrowIfCancellationRequested();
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
#endif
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

        static void Keyboard(Shot shot, Step step, CancellationToken token,Action authorize)
        {
            var current=ReadTree(shot.Target,token);
            if(!DriveBinding(shot,current,step))
                throw new InvalidOperationException("The window or keyboard target changed. Preview again.");
            var bound=WindowShortcut(step)?null:DriveFocus(shot,step);
            if (step.Op == "keys")
            {
                var chord = Chord(step.Text);
                CheckKeyboardTarget(shot,step,bound,true,token);
                authorize();
                Send(token, chord);
                return;
            }
            SendText(step.Text,full=>{ CheckKeyboardTarget(shot,step,bound,full,token);authorize(); },token);
        }

        static void CheckPoint(Shot shot, PointPx point, CancellationToken token)
        {
            EnsureForeground(shot, token);
            // The virtual desktop rectangle includes gaps between monitors.
            // Windows would clip an absolute move into a gap to another pixel.
            if (MonitorFromPoint(point, 0) == IntPtr.Zero)
                throw new InvalidOperationException("Point outside the connected displays.");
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
            long relative = (long)pixel - offset;
            if (extent <= 0 || extent > 65536 || relative < 0 || relative >= extent)
                throw new InvalidOperationException("Point outside the virtual screen.");
            return (int)((relative * 65536 + 32768) / extent);
        }

        static void Move(Shot shot, PointPx previous, PointPx point,bool held,CancellationToken token,Action authorize)
        {
            Guard(shot,token);
            CheckPoint(shot, point, token);
            int x = Absolute(point.X, GetSystemMetrics(76), GetSystemMetrics(78));
            int y = Absolute(point.Y, GetSystemMetrics(77), GetSystemMetrics(79));
            RequireCursor(previous);
            CheckButtons(held);
            authorize();
            Send(token, Mouse(0xC001, x, y)); // absolute, virtual desktop, move
        }

        static void RequireCursor(PointPx expected)
        {
            PointPx cursor;
            if (!GetCursorPos(out cursor) || cursor.X != expected.X || cursor.Y != expected.Y)
                throw new InvalidOperationException("Pointer moved. Stopped.");
        }

        static void CheckButtons(bool held)
        {
            if((GetAsyncKeyState(1)<0)!=held || GetAsyncKeyState(2)<0 || GetAsyncKeyState(4)<0 ||
                GetAsyncKeyState(5)<0 || GetAsyncKeyState(6)<0)
                throw new InvalidOperationException("Mouse button state changed. Stopped.");
        }

        static NativeRect PointerClient(Shot shot)
        {
            NativeRect client;
            var handle=new IntPtr(shot.Target.Handle);
            if(!GetClientRect(handle,out client))return new NativeRect();
            var a=new PointPx(client.Left,client.Top);
            var b=new PointPx(client.Right,client.Bottom);
            if(!ClientToScreen(handle,ref a) || !ClientToScreen(handle,ref b))return new NativeRect();
            return new NativeRect { Left=Math.Min(a.X,b.X),Top=Math.Min(a.Y,b.Y),
                Right=Math.Max(a.X,b.X),Bottom=Math.Max(a.Y,b.Y) };
        }

        static void Pointer(Shot shot, Step step, Node node, CancellationToken token,PointerSpeed speed,Action authorize)
        {
            PointPx start = node == null ? At(shot, step.X, step.Y) :
                At(shot, node.X + node.W / 2, node.Y + node.H / 2);
            bool drag = step.Op == "drag";
            PointPx end = drag ? At(shot, step.X2, step.Y2) : start;
            CheckButtons(false);
            PointPx origin;
            if(!GetCursorPos(out origin))throw new InvalidOperationException("Pointer unavailable. Stopped.");
            if (node == null) {
                if(!DriveBinding(shot,ReadTree(shot.Target,token),step))
                    throw new InvalidOperationException("The window changed. Preview again.");
                CheckPixels(shot, step, token);
            }
            var client=speed==PointerSpeed.Fast?new NativeRect():PointerClient(shot);
            RunPointer(step,origin,start,end,client,speed,
                p=>CheckPoint(shot,p,token),
                (previous,p,held)=>Move(shot,previous,p,held,token,authorize),
                ()=>BeforeButtonDown(shot,step,start,token,speed),
                p=>{ Guard(shot,token);CheckPoint(shot,p,token);RequireCursor(p);CheckButtons(true); },
                speed==PointerSpeed.Fast?new Action<int>(ms=>Pause(ms,token)):PointerWait(token),
                authorize,token,step.Op=="double"?GetDoubleClickTime():0);
        }

        static Receipt Drive(Shot shot, Step step, Node node, CancellationToken token,PointerSpeed speed,Action authorize)
        {
            if((step.Op=="type" || step.Op=="keys") && !WindowShortcut(step) && DriveFocus(shot,step)==null)
                throw new InvalidOperationException("No verified keyboard target. Choose a named control.");
            if(authorize==null)authorize=token.ThrowIfCancellationRequested;
            authorize();
#if AIRPILOT_POINTER_LAB
            return LabPointer(shot,step,node,token,speed,authorize);
#else
            Activate(shot, token);
            if (step.Op == "keys" || step.Op == "type") Keyboard(shot, step, token,authorize);
            else if (step.Op == "click" || step.Op == "double" || step.Op == "drag")
                Pointer(shot, step, node, token,speed,authorize);
            else throw new InvalidOperationException("Unsupported foreground action.");
            return Result(false, "Input dispatched. Verify the result in the selected window.");
#endif
        }
    }
}
