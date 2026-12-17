using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AirPilot
{
    // Hooks and approvals are on the dispatcher. The audio worker can revoke
    // just the currently armed job before posting a speech event to the UI.
    internal sealed class Takeover
    {
        CancellationTokenSource active;
        public bool Armed { get { return Volatile.Read(ref active)!=null; } }
        internal bool Owns(CancellationTokenSource source) { return source!=null && Volatile.Read(ref active)==source; }
        public void Arm(CancellationTokenSource source) { Interlocked.Exchange(ref active,source); }
        public void Disarm() { Interlocked.Exchange(ref active,null); }
        internal Action Revoke()
        {
            CancellationTokenSource ignored;
            return Revoke(out ignored);
        }
        internal Action Revoke(out CancellationTokenSource owner)
        {
            var source=owner=Interlocked.Exchange(ref active,null);
            if(source==null)return null;
            return delegate {
                try { source.Cancel(); }
                catch(ObjectDisposedException) { /* The old job already finished. */ }
            };
        }
        public void Observe(bool keyboard, int message, long tag)
        {
            if (!Armed || tag==Desktop.InputTag) return;
            if (keyboard ? message==256 || message==260 :
                message==512 || message==513 || message==516 || message==519 ||
                message==522 || message==523 || message==526) Interrupt();
        }
        public void Interrupt()
        {
            var cancel=Revoke();
            if(cancel!=null)cancel();
        }
    }

    // Hotkeys live on the UI thread. No typed text or pointer history is kept.
    internal sealed partial class Shortcuts : IDisposable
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
        readonly Takeover takeover;
        IntPtr k, m;
        // Compiled out of the desktop application. The interactive test host
        // can count physical interruptions without receiving key codes or positions.
        partial void TestInput(bool keyboard,int message,bool injected,bool own);

        public Shortcuts(Window host, Action show, Action start, Action finish, Action cancel, Takeover control,
            bool registerHotkeys=true)
        {
            takeover=control;
            toggle = show; talk = start; stop = cancel;
            hwnd = new WindowInteropHelper(host).Handle;
            if(registerHotkeys) {
                source = HwndSource.FromHwnd(hwnd); source.AddHook(OnMessage);
                ToggleReady = RegisterHotKey(hwnd,101,0x4003,0x20);
                TalkReady = RegisterHotKey(hwnd,102,0x4003,0x56);
            }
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
        IntPtr Keyboard(int code,IntPtr message,IntPtr data)
        {
            if(code>=0) TestInput(true,message.ToInt32(),(Marshal.ReadInt32(data,8)&0x10)!=0,Marshal.ReadIntPtr(data,16).ToInt64()==Desktop.InputTag);
            if (code>=0 && Marshal.ReadIntPtr(data,16).ToInt64()!=Desktop.InputTag) {
                int msg=message.ToInt32();
                bool down=msg==256 || msg==260;
                if (Marshal.ReadInt32(data)==27) {
                    if (down && !escapeDown) {
                        if (time.ElapsedMilliseconds-last<=1000) stop();
                        last=time.ElapsedMilliseconds;
                    }
                    escapeDown=down;
                }
                takeover.Observe(true,msg,Marshal.ReadIntPtr(data,16).ToInt64());
            }
            return CallNextHookEx(k,code,message,data);
        }
        IntPtr Mouse(int code,IntPtr message,IntPtr data)
        {
            if(code>=0) TestInput(false,message.ToInt32(),(Marshal.ReadInt32(data,12)&1)!=0,Marshal.ReadIntPtr(data,24).ToInt64()==Desktop.InputTag);
            if (code>=0 && takeover.Armed)
                takeover.Observe(false,message.ToInt32(),Marshal.ReadIntPtr(data,24).ToInt64());
            return CallNextHookEx(m,code,message,data);
        }
        public void Dispose()
        {
            release.Stop(); Watch(false);
            if(ToggleReady)UnregisterHotKey(hwnd,101);
            if(TalkReady)UnregisterHotKey(hwnd,102);
            if(source!=null)source.RemoveHook(OnMessage);
        }
    }
}
