using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Windows exposes multiline Win32 edit controls as UIA documents, often
        // with TextPattern but without a writable ValuePattern. Limit this path
        // to known edit HWND classes in the bound window, never arbitrary views.
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
        static extern IntPtr QueryEdit(IntPtr hwnd, uint msg, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr ReadEdit(IntPtr hwnd, uint msg, IntPtr w, [Out] StringBuilder l, uint flags, uint ms, out IntPtr result);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true, CharSet = CharSet.Unicode)]
        static extern IntPtr WriteEdit(IntPtr hwnd, uint msg, IntPtr w, string l, uint flags, uint ms, out IntPtr result);

        static bool RichEditClass(string cls)
        {
            return cls=="RICHEDIT50W" || cls=="RICHEDIT20W" || cls=="RICHEDITD2DPT";
        }

        static IntPtr EditHandle(AutomationElement e, Target target)
        {
            var hwnd = new IntPtr(e.Current.NativeWindowHandle);
            if (!Owned(hwnd, target)) return IntPtr.Zero;
            string cls = WindowClass(hwnd).ToUpperInvariant();
            if (cls == "EDIT" || cls.StartsWith("WINDOWSFORMS10.EDIT.", StringComparison.Ordinal) ||
                RichEditClass(cls)) return hwnd;
            return IntPtr.Zero;
        }

        static bool ProtectedEdit(IntPtr hwnd)
        {
            IntPtr mask;
            return (GetWindowLong(hwnd, -16) & 0x20) != 0 ||
                QueryEdit(hwnd, 0x00D2, IntPtr.Zero, IntPtr.Zero, 3, 400, out mask) == IntPtr.Zero ||
                mask != IntPtr.Zero; // ES_PASSWORD or EM_GETPASSWORDCHAR
        }

        static string ClassicValue(AutomationElement e, Target target)
        {
            IntPtr hwnd = EditHandle(e, target);
            IntPtr len, copied;
            if (hwnd == IntPtr.Zero || e.Current.IsPassword || ProtectedEdit(hwnd) ||
                (GetWindowLong(hwnd, -16) & 0x800) != 0 || // ES_READONLY
                QueryEdit(hwnd, 0x000E, IntPtr.Zero, IntPtr.Zero, 3, 400, out len) == IntPtr.Zero ||
                len.ToInt64() < 0 || len.ToInt64() > 65536) return null;
            var text = new StringBuilder(len.ToInt32() + 1);
            if (!Owned(hwnd, target) || ReadEdit(hwnd, 0x000D, new IntPtr(text.Capacity), text,
                3, 500, out copied) == IntPtr.Zero || copied != len || text.Length != len.ToInt32())
                return null;
            return text.ToString();
        }

        // RichEdit's UIA provider includes a final paragraph marker even in
        // an empty document. Use the exact window text only when both views
        // agree, allowing for the provider's CR representation of CRLF.
        // Trimming the provider string would lose real trailing line breaks.
        static string EditableValue(AutomationElement e,Target target,ValuePattern pattern,IntPtr edit)
        {
            if(pattern==null)return ClassicValue(e,target);
            if(edit==IntPtr.Zero || !RichEditClass(WindowClass(edit).ToUpperInvariant()))
                return pattern.Current.Value ?? "";
            string native=ClassicValue(e,target);
            if(native==null || EditHandle(e,target)!=edit || e.Current.IsPassword)return null;
            string provided=pattern.Current.Value ?? "";
            string paragraphs=native.Replace("\r\n","\r");
            return provided==native || provided==native+"\r" ||
                provided==paragraphs || provided==paragraphs+"\r" ? native : null;
        }

        static void SetClassicValue(AutomationElement e, Shot shot, string before, Step step, CancellationToken stop,
            Action sending,Func<bool> editAllowed)
        {
            Target target = shot.Target;
            IntPtr hwnd = EditHandle(e, target);
            IntPtr start = step.Op == "append" ? new IntPtr(before.Length) : IntPtr.Zero;
            if (hwnd == IntPtr.Zero || e.Current.IsPassword || ProtectedEdit(hwnd) ||
                (GetWindowLong(hwnd, -16) & 0x800) != 0 || !Owned(hwnd, target))
                throw new InvalidOperationException("Cannot select this text.");
            Guard(shot,stop);
            ApplyEdit(stop,sending,editAllowed,delegate {
                IntPtr ignored;
                if (QueryEdit(hwnd, 0x00B1, start, new IntPtr(-1), 3, 400, out ignored) == IntPtr.Zero)
                    throw new InvalidOperationException("Cannot select this text.");
                if (ClassicValue(e, target) != before || EditHandle(e, target) != hwnd)
                    throw new InvalidOperationException("Field changed before editing.");
                Guard(shot,stop);
            },delegate {
                // Recheck authorization after the blocking selection and read.
                // EM_REPLACESEL retains undo and raises EN_CHANGE on multiline edits.
                IntPtr ignored;
                if (WriteEdit(hwnd, 0x00C2, new IntPtr(1), step.Text, 3, 1000, out ignored) == IntPtr.Zero)
                    throw new InvalidOperationException("Could not confirm the edit. Check the field before retrying.");
            });
        }
    }
}
