using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Child windows may keep their old size after resizing the browser.
        // The OS clips the child to its parent. Only a local visual marker
        // entirely inside both visible bounds can use that intersection.
        static bool SurfaceBounds(NativeRect root,NativeRect pane,NativeRect? guide)
        {
            if(pane.Right<=pane.Left || pane.Bottom<=pane.Top || root.Right<=root.Left || root.Bottom<=root.Top)
                return false;
            if(!guide.HasValue)return pane.Left>=root.Left && pane.Top>=root.Top &&
                pane.Right<=root.Right && pane.Bottom<=root.Bottom;
            var box=guide.Value;
            return box.Left<box.Right && box.Top<box.Bottom &&
                box.Left>=Math.Max(root.Left,pane.Left) && box.Top>=Math.Max(root.Top,pane.Top) &&
                box.Right<=Math.Min(root.Right,pane.Right) && box.Bottom<=Math.Min(root.Bottom,pane.Bottom);
        }
        // This checks the ownership of drawing surfaces only. It never grants
        // permission to capture a window, trust page content or dispatch input.
        internal static bool BrowserCompositor(Target t, IList<Tuple<int,long>> panes)
        {
            return VerifiedSurface(t,panes,null);
        }

        // A read-only local pointer can coexist with an unrelated translation
        // bubble. A crop or foreground plan still requires a popup-free window.
        static bool VerifiedSurface(Target t,IList<Tuple<int,long>> panes,NativeRect? guide)
        {
            try
            {
                if (t == null || !string.Equals(t.Name, "msedge", StringComparison.OrdinalIgnoreCase) ||
                    panes == null || panes.Count != 1 || !Current(t)) return false;
                var root = new IntPtr(t.Handle);
                var pane = panes[0];
                if (pane == null || pane.Item1 <= 0 || pane.Item1 == t.Pid || pane.Item2 == 0) return false;
                var handle = new IntPtr(pane.Item2);
                if (Owner(handle) != pane.Item1 || GetAncestor(handle, 1) != root) return false;
                using (var browser = Process.GetProcessById(t.Pid))
                using (var gpu = Process.GetProcessById(pane.Item1))
                using (new PhysicalPixels())
                {
                    if (Birth(browser) != t.Born || Birth(gpu) <= t.Born ||
                        browser.SessionId != gpu.SessionId || !EdgeSurface.DirectChild(gpu, browser)) return false;
                    string image = EdgeSurface.Image(browser);
                    if (image == null || !string.Equals(image, EdgeSurface.Image(gpu), StringComparison.OrdinalIgnoreCase) ||
                        !EdgeSurface.Trusted(image) || !EdgeSurface.GpuThread(gpu)) return RejectGuide("Signature or GPU");
                    return EdgeSurface.SingleSurface(root,t.Pid,handle,gpu.Id,guide) &&
                        !gpu.HasExited && !browser.HasExited && Current(t);
                }
            }
            catch (Exception) { return false; } // missing APIs, inaccessible or changing process/window
        }

        internal static bool EdgeOwnedPopup(IntPtr target, IntPtr window, IntPtr owner, IntPtr rootOwner)
        {
            return target != IntPtr.Zero && window != IntPtr.Zero && window != target &&
                (owner == target || rootOwner == target);
        }

        static class EdgeSurface
        {
            [StructLayout(LayoutKind.Sequential)]
            struct ProcessInfo
            {
                public IntPtr ExitStatus, Peb, Affinity, Priority, Id, Parent;
            }
            [DllImport("ntdll.dll")]
            static extern int NtQueryInformationProcess(IntPtr process, int kind, out ProcessInfo info, int size, out int returned);
            [DllImport("kernel32.dll", CharSet=CharSet.Unicode)]
            static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder image, ref int size);
            [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, int tid);
            [DllImport("kernel32.dll")] static extern uint GetProcessIdOfThread(IntPtr thread);
            [DllImport("kernel32.dll")] static extern int GetThreadDescription(IntPtr thread, out IntPtr value);
            [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr value);
            [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
            [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int relation);
            [DllImport("user32.dll")] static extern bool IsChild(IntPtr parent, IntPtr child);
            [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr hwnd, WindowVisitor visitor, IntPtr state);

            internal static bool DirectChild(Process gpu, Process browser)
            {
                ProcessInfo info;
                int size = Marshal.SizeOf(typeof(ProcessInfo)), n;
                return NtQueryInformationProcess(gpu.Handle, 0, out info, size, out n) == 0 &&
                    n == size && info.Id.ToInt64() == gpu.Id && info.Parent.ToInt64() == browser.Id;
            }

            internal static string Image(Process process)
            {
                var path = new StringBuilder(1024);
                int size = path.Capacity;
                return QueryFullProcessImageName(process.Handle, 0, path, ref size) ? path.ToString() : null;
            }

            internal static bool GpuThread(Process gpu)
            {
                // An additional marker, never sufficient on its own. No command
                // lines, process memory or page data are inspected.
                foreach (ProcessThread thread in gpu.Threads)
                {
                    var h = OpenThread(0x0800, false, thread.Id); // QUERY_LIMITED_INFORMATION
                    if (h == IntPtr.Zero) continue;
                    IntPtr value = IntPtr.Zero;
                    try
                    {
                        // GetThreadDescription returns an HRESULT. Any SUCCEEDED
                        // value is valid, including positive success codes.
                        if (GetProcessIdOfThread(h) == gpu.Id && GetThreadDescription(h, out value) >= 0 &&
                            value != IntPtr.Zero && Marshal.PtrToStringUni(value) == "CrGpuMain") return true;
                    }
                    finally
                    {
                        if (value != IntPtr.Zero) LocalFree(value);
                        CloseHandle(h);
                    }
                }
                return false;
            }

            [StructLayout(LayoutKind.Sequential)]
            struct TrustFile { public uint Size; public IntPtr Path, Handle, Subject; }
            [StructLayout(LayoutKind.Sequential)]
            struct TrustData
            {
                public uint Size;
                public IntPtr Callbacks, Client;
                public uint Ui, Revocation, Choice;
                public IntPtr File;
                public uint Action;
                public IntPtr State, Url;
                public uint Flags, Context;
                public IntPtr SignatureSettings;
            }
            [StructLayout(LayoutKind.Sequential)]
            struct ProviderCert { public uint Size; public IntPtr Certificate; }
            [DllImport("wintrust.dll", ExactSpelling=true)]
            static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);
            [DllImport("wintrust.dll", ExactSpelling=true)]
            static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
            [DllImport("wintrust.dll", ExactSpelling=true)]
            static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, uint index, bool counter, uint counterIndex);
            [DllImport("wintrust.dll", ExactSpelling=true)]
            static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, uint index);

            // Accept only the installed stable Edge binary, with an offline
            // Authenticode verdict and the publisher from that verified chain.
            internal static bool Trusted(string image)
            {
                bool installed = false;
                foreach (var location in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
                {
                    string folder = Environment.GetFolderPath(location);
                    if (folder.Length != 0 && string.Equals(image, Path.Combine(folder, @"Microsoft\Edge\Application\msedge.exe"),
                        StringComparison.OrdinalIgnoreCase)) installed = true;
                }
                if (!installed) return false;
                for (string part = image; part != null; part = Path.GetDirectoryName(part))
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return false;
                var version = FileVersionInfo.GetVersionInfo(image);
                if (version.OriginalFilename != "msedge.exe" || version.CompanyName != "Microsoft Corporation") return false;
                var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // GENERIC_VERIFY_V2
                var file = new TrustFile { Size = (uint)Marshal.SizeOf(typeof(TrustFile)) };
                var trust = new TrustData { Size = (uint)Marshal.SizeOf(typeof(TrustData)),
                    Ui = 2, Choice = 1, Action = 1, Flags = 0x1000 }; // no UI, file, verify, cache only
                var silent = new IntPtr(-1);
                using (var stream = File.Open(image, FileMode.Open, FileAccess.Read, FileShare.Read))
                try
                {
                    file.Path = Marshal.StringToCoTaskMemUni(image);
                    file.Handle = stream.SafeFileHandle.DangerousGetHandle();
                    trust.File = Marshal.AllocHGlobal((int)file.Size);
                    Marshal.StructureToPtr(file, trust.File, false);
                    if (WinVerifyTrust(silent, ref action, ref trust) != 0 || trust.State == IntPtr.Zero) return false;
                    IntPtr provider = WTHelperProvDataFromStateData(trust.State);
                    if (provider == IntPtr.Zero) return false;
                    IntPtr signer = WTHelperGetProvSignerFromChain(provider, 0, false, 0);
                    if (signer == IntPtr.Zero) return false;
                    IntPtr leaf = WTHelperGetProvCertFromChain(signer, 0);
                    if (leaf == IntPtr.Zero) return false;
                    var cert = (ProviderCert)Marshal.PtrToStructure(leaf, typeof(ProviderCert));
                    if (cert.Size < Marshal.SizeOf(typeof(ProviderCert)) || cert.Certificate == IntPtr.Zero) return false;
                    using (var x509 = new X509Certificate2(cert.Certificate))
                        return x509.GetNameInfo(X509NameType.SimpleName, false) == "Microsoft Corporation";
                }
                finally
                {
                    if (trust.State != IntPtr.Zero) { trust.Action = 2; WinVerifyTrust(silent, ref action, ref trust); }
                    Marshal.FreeHGlobal(trust.File);
                    Marshal.FreeCoTaskMem(file.Path);
                }
            }

            static bool TopLevel(IntPtr root, int pid)
            {
                return Visible(root) && Owner(root) == pid && WindowClass(root) == "Chrome_WidgetWin_1" &&
                    GetAncestor(root, 3) == root && GetWindow(root, 4) == IntPtr.Zero; // GA_ROOTOWNER, GW_OWNER
            }

            internal static bool SingleSurface(IntPtr root, int browser, IntPtr pane, int gpu,NativeRect? guide)
            {
                if (!TopLevel(root, browser) || GetAncestor(pane, 1) != root || GetAncestor(pane, 2) != root ||
                    !IsChild(root, pane) || !IsWindowVisible(pane) || WindowClass(pane) != "Intermediate D3D Window" ||
                    GetWindow(pane, 5) != IntPtr.Zero || Owner(pane) != gpu) return RejectGuide("Primary pane identity");
                NativeRect a, b;
                if (!GetWindowRect(root,out a) || !GetWindowRect(pane,out b) || !SurfaceBounds(a,b,guide))
                    return RejectGuide("Primary pane bounds");
                bool valid = true, found = false;
                int count = 0;
                EnumChildWindows(root, delegate(IntPtr child, IntPtr state)
                {
                    int pid = Owner(child);
                    if (++count > 128 || GetAncestor(child, 2) != root) valid = false;
                    else if (child == pane && pid == gpu && !found) found = true;
                    else if (pid != browser || WindowClass(child) == "Intermediate D3D Window") valid = false;
                    return valid;
                }, IntPtr.Zero);
                if (!valid || !found) return RejectGuide("Unexpected children");
                // A popup can appear after UIA cached the tree. Enumerate only
                // native visibility and owner relationships. A failed or stopped
                // enumeration must never be treated as evidence of absence.
                if (!EnumWindows(delegate(IntPtr window, IntPtr state)
                {
                    if(!IsWindowVisible(window) ||
                        !EdgeOwnedPopup(root,window,GetWindow(window,4),GetAncestor(window,3)))return true;
                    NativeRect popup;
                    if(!guide.HasValue || Owner(window)!=browser || !GetWindowRect(window,out popup))return RejectGuide("Foreign popup");
                    var box=guide.Value;
                    return popup.Right<=box.Left || popup.Left>=box.Right ||
                        popup.Bottom<=box.Top || popup.Top>=box.Bottom;
                }, IntPtr.Zero)) return false;
                return Owner(pane) == gpu && IsWindowVisible(pane) && GetAncestor(pane, 1) == root;
            }
        }
    }
}
