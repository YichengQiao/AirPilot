using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace AirPilot
{
    // All public entry points use physical monitor coordinates, including on
    // mixed-DPI desktops. A target is one top-level window of one process run.
    public static partial class Desktop
    {
        [StructLayout(LayoutKind.Sequential)]
        struct NativeRect { public int Left, Top, Right, Bottom; }

        delegate bool WindowVisitor(IntPtr hwnd, IntPtr state);
        [DllImport("user32.dll")] static extern bool EnumWindows(WindowVisitor fn, IntPtr state);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetShellWindow();
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, int kind);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
        [DllImport("dwmapi.dll")]
        static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

        static readonly int Self = Process.GetCurrentProcess().Id;
        static readonly HashSet<string> Excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CredentialUIBroker", "Consent", "LogonUI", "LockApp", "SecurityHealthUI",
            "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost",
            "cmd", "conhost", "pwsh", "powershell", "powershell_ise", "WindowsTerminal",
            "regedit", "mmc", "KeePass", "KeePassXC", "1Password", "Bitwarden"
        };

        sealed class PhysicalPixels : IDisposable
        {
            readonly IntPtr old = SetThreadDpiAwarenessContext(new IntPtr(-4)); // PMv2
            public void Dispose() { if (old != IntPtr.Zero) SetThreadDpiAwarenessContext(old); }
        }

        static bool Visible(IntPtr hwnd)
        {
            int cloaked;
            return hwnd != IntPtr.Zero && IsWindowVisible(hwnd) && !IsIconic(hwnd) &&
                GetAncestor(hwnd, 2) == hwnd && hwnd != GetShellWindow() &&
                DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int)) == 0 && cloaked == 0;
        }

        static string WindowClass(IntPtr hwnd)
        {
            StringBuilder name = new StringBuilder(256);
            GetClassName(hwnd, name, name.Capacity);
            return name.ToString();
        }

        static int Owner(IntPtr hwnd)
        {
            int pid;
            return GetWindowThreadProcessId(hwnd, out pid) != 0 ? pid : 0;
        }

        static long Birth(Process p) { return p.StartTime.ToUniversalTime().Ticks; }

        // Query just the selected process. On .NET Framework, asking a new
        // Process for its name can build a system-wide process snapshot.
        // Keep one handle only for this check, including the final exit test.
        [DllImport("kernel32.dll")]
        static extern SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(SafeProcessHandle process,out long created,out long exited,
            out long kernel,out long user);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder path,ref int size);
        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);

        static bool Owned(IntPtr hwnd, Target target)
        {
            return hwnd != IntPtr.Zero && Owner(hwnd) == target.Pid &&
                GetAncestor(hwnd, 2).ToInt64() == target.Handle;
        }

        public static List<Target> Windows()
        {
            List<Target> targets = new List<Target>();
            EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
            {
                try
                {
                    int pid = Owner(hwnd);
                    if (pid <= 0 || pid == Self || !Visible(hwnd)) return true;
                    string cls = WindowClass(hwnd);
                    if (cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" ||
                        cls == "Progman" || cls == "WorkerW" || cls == "#32768") return true;
                    StringBuilder title = new StringBuilder(512);
                    if (GetWindowText(hwnd, title, title.Capacity) == 0) return true;
                    using (Process process = Process.GetProcessById(pid))
                    {
                        string name = process.ProcessName;
                        if (!Excluded.Contains(name) && !process.HasExited && Owner(hwnd) == pid)
                            targets.Add(new Target { Handle = hwnd.ToInt64(), Born = Birth(process),
                                Pid = pid, Name = name, Title = title.ToString() });
                    }
                }
                catch (ArgumentException) { } // target closed during enumeration
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { } // inaccessible process
                return true;
            }, IntPtr.Zero);
            return targets;
        }

        public static bool Current(Target target)
        {
            if (target == null || target.Pid <= 0 || target.Pid == Self || target.Handle == 0 ||
                target.Born<=0 || string.IsNullOrWhiteSpace(target.Name) || Excluded.Contains(target.Name)) return false;
            IntPtr hwnd = new IntPtr(target.Handle);
            if (!Visible(hwnd) || Owner(hwnd) != target.Pid) return false;
            try
            {
                const uint QueryLimited=0x1000, Synchronize=0x100000, WaitTimeout=258;
                using (var process=OpenProcess(QueryLimited|Synchronize,false,target.Pid)) {
                    long created,exited,kernel,user;
                    if(process.IsInvalid || !GetProcessTimes(process,out created,out exited,out kernel,out user) ||
                        DateTime.FromFileTimeUtc(created).Ticks!=target.Born)return false;
                    var path=new StringBuilder(1024);
                    int length=path.Capacity;
                    if(!QueryFullProcessImageName(process,0,path,ref length) || length<=0 || length!=path.Length)
                        return false;
                    string name=Path.GetFileName(path.ToString());
                    if(name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))name=name.Substring(0,name.Length-4);
                    return string.Equals(name,target.Name,StringComparison.OrdinalIgnoreCase) &&
                        Owner(hwnd)==target.Pid && WaitForSingleObject(process,0)==WaitTimeout;
                }
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return false; }
        }

        public static bool Bounds(Target target, out int left, out int top, out int width, out int height)
        {
            left = top = width = height = 0;
            using (new PhysicalPixels())
            {
                NativeRect rect;
                if (!Current(target) || !GetWindowRect(new IntPtr(target.Handle), out rect)) return false;
                left = rect.Left;
                top = rect.Top;
                width = rect.Right - left;
                height = rect.Bottom - top;
                return width > 0 && height > 0;
            }
        }

        static void Guard(Shot shot, CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            int x, y, w, h;
            if (!Bounds(shot.Target, out x, out y, out w, out h))
                throw new InvalidOperationException("Window unavailable. Restore it or choose a new target.");
            if (x != shot.Left || y != shot.Top || w != shot.Width || h != shot.Height)
                throw new InvalidOperationException("The window moved or resized. Preview again.");
            IntPtr hwnd = new IntPtr(shot.Target.Handle);
            if (!IsWindowEnabled(hwnd) || IsHungAppWindow(hwnd))
                throw new InvalidOperationException("The selected window is busy or waiting for a dialog.");
            stop.ThrowIfCancellationRequested();
        }
    }
}
