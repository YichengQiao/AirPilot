using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AirPilot
{
    // Hotkeys live on the UI thread. No typed text or pointer history is kept.
    internal sealed class Shortcuts : IDisposable
    {
        delegate IntPtr Hook(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint flags, uint key);
        [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int kind, Hook callback, IntPtr module, int thread);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h,int code,IntPtr msg,IntPtr data);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);

        readonly HwndSource source;
        readonly IntPtr hwnd;
        readonly Hook keys, mouse;
        readonly Stopwatch time = Stopwatch.StartNew();
        readonly DispatcherTimer release = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };
        readonly Action toggle, talk, stop;
        long last = -2000;
        bool escapeDown;
        public readonly bool ToggleReady, TalkReady;
        public bool TakingControl;
        IntPtr k, m;
        public Shortcuts(Window host, Action show, Action start, Action finish, Action cancel)
        {
            toggle = show; talk = start; stop = cancel;
            hwnd = new WindowInteropHelper(host).Handle;
            source = HwndSource.FromHwnd(hwnd); source.AddHook(OnMessage);
            ToggleReady = RegisterHotKey(hwnd,101,0x4003,0x20);
            TalkReady = RegisterHotKey(hwnd,102,0x4003,0x56);
            release.Tick += delegate { if (GetAsyncKeyState(0x56) >= 0) { release.Stop(); finish(); } };
            keys = Keyboard; mouse = Mouse;
        }
        public bool Watch(bool on)
        {
            if (!on) {
                if (k!=IntPtr.Zero) UnhookWindowsHookEx(k);
                if (m!=IntPtr.Zero) UnhookWindowsHookEx(m);
                k=m=IntPtr.Zero; last=-2000; escapeDown=false; return true;
            }
            var instance = GetModuleHandle(null);
            if (k==IntPtr.Zero) k=SetWindowsHookEx(13,keys,instance,0);
            if (m==IntPtr.Zero) m=SetWindowsHookEx(14,mouse,instance,0);
            return k!=IntPtr.Zero && m!=IntPtr.Zero;
        }
        IntPtr OnMessage(IntPtr w,int msg,IntPtr wp,IntPtr lp,ref bool handled)
        {
            if (msg==0x312 && wp.ToInt32()==101) { handled=true; toggle(); }
            if (msg==0x312 && wp.ToInt32()==102) { handled=true; if(!release.IsEnabled){ release.Start(); talk(); } }
            return IntPtr.Zero;
        }
        void Interrupt() { source.Dispatcher.BeginInvoke(DispatcherPriority.Send, stop); }
        IntPtr Keyboard(int code,IntPtr message,IntPtr data)
        {
            if (code>=0 && Marshal.ReadIntPtr(data,16).ToInt64()!=Desktop.InputTag) {
                int msg=message.ToInt32();
                bool down=msg==256 || msg==260;
                if (Marshal.ReadInt32(data)==27) {
                    if (down && !escapeDown) {
                        if (time.ElapsedMilliseconds-last<=900) Interrupt();
                        last=time.ElapsedMilliseconds;
                    }
                    escapeDown=down;
                }
                if (down && TakingControl) Interrupt();
            }
            return CallNextHookEx(k,code,message,data);
        }
        IntPtr Mouse(int code,IntPtr message,IntPtr data)
        {
            if (code>=0 && TakingControl && Marshal.ReadIntPtr(data,24).ToInt64()!=Desktop.InputTag) {
                int msg=message.ToInt32();
                if (msg==512 || msg==513 || msg==516 || msg==519 || msg==522 || msg==526) Interrupt();
            }
            return CallNextHookEx(m,code,message,data);
        }
        public void Dispose()
        {
            release.Stop(); Watch(false);
            UnregisterHotKey(hwnd,101); UnregisterHotKey(hwnd,102); source.RemoveHook(OnMessage);
        }
    }
}
