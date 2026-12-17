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
        // UIA can try to foreground the renderer before SetScrollPercent.
        // On a non-input desktop that alone can take two seconds. Edge exposes
        // the same scroll provider on its accessible document. Bind it afresh
        // for one step, then verify the original UIA element again as usual.
        static class EdgeScrollProvider
        {
            const uint ObjectClient=0xfffffffc;
            const int AppendRuntimeId=3, Parent=0, NextSibling=1, FirstChild=3;
            const string Renderer="Chrome_RenderWidgetHostHWND";

            // Only the COM methods used here. The gaps retain the order in
            // UIAutomationCore.h. No focus, mouse or keyboard entry point.
            [ComImport,Guid("618736e0-3c3d-11cf-810c-00aa00389b71"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface Accessible {}
            [DllImport("oleacc.dll")]
            static extern int AccessibleObjectFromWindow(IntPtr window,uint id,ref Guid iid,out Accessible value);
            [DllImport("oleacc.dll")]
            static extern int WindowFromAccessibleObject(Accessible value,out IntPtr window);

            [ComImport,Guid("6d5140c1-7436-11ce-8034-00aa006009fa"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface Services
            {
                [PreserveSig] int QueryService(ref Guid service,ref Guid iid,out Fragment value);
            }

            [StructLayout(LayoutKind.Sequential)]
            struct Bounds { internal double Left,Top,Width,Height; }

            [ComImport,Guid("f7063da8-8359-439c-9297-bbc5299a7d87"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface Fragment
            {
                Fragment Navigate(int direction);
                [return:MarshalAs(UnmanagedType.SafeArray,SafeArraySubType=VarEnum.VT_I4)]
                int[] GetRuntimeId();
                Bounds Rectangle();
                void _VtblGap1_2();
                [return:MarshalAs(UnmanagedType.IUnknown)] object Root();
            }

            [ComImport,Guid("d6dd68d1-86fd-4332-8666-9abedea2d24c"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface Provider
            {
                void _VtblGap1_1();
                [return:MarshalAs(UnmanagedType.IUnknown)] object GetPatternProvider(int kind);
                [return:MarshalAs(UnmanagedType.Struct)] object GetPropertyValue(int kind);
            }

            [ComImport,Guid("b38b8077-1fc3-42a5-8cae-d40c2215055a"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface Scroll
            {
                void _VtblGap1_1();
                void SetScrollPercent(double horizontal,double vertical);
                double HorizontalPercent();
                double VerticalPercent();
                void _VtblGap2_1();
                double VerticalViewSize();
                void _VtblGap3_1();
                int VerticallyScrollable();
            }

            // Only recognize the current Chromium layout. The prefix comes
            // from the verified renderer, the relative ID from the fragment.
            // Neither the trailing node number nor the frame ID is sufficient.
            internal static bool Matches(int hwnd,int[] host,int[] id,int[] relative)
            {
                return hwnd!=0 && host!=null && host.Length==6 && host[1]==hwnd &&
                    id!=null && id.Length==6 && relative!=null && relative.Length==4 &&
                    relative[0]==AppendRuntimeId && id[0]==host[0] && id[1]==host[1] &&
                    id[2]==host[2] && id[3]==relative[1] && id[4]==relative[2] && id[5]==relative[3];
            }

            static void Check(AutomationElement original,Fragment item,IntPtr renderer,int[] host,int[] parent)
            {
                var provider=item as Provider;
                var root=item.Root() as Fragment;
                var ancestor=item.Navigate(Parent);
                var accessible=item as Accessible;
                int h=renderer.ToInt32();
                IntPtr owner;
                if(provider==null || root==null || ancestor==null || accessible==null ||
                    !Matches(h,host,host,root.GetRuntimeId()) || !Matches(h,host,parent,ancestor.GetRuntimeId()) ||
                    !Matches(h,host,original.GetRuntimeId(),item.GetRuntimeId()) ||
                    WindowFromAccessibleObject(accessible,out owner)!=0 || owner!=renderer ||
                    !object.Equals(provider.GetPropertyValue(AutomationElement.ControlTypeProperty.Id),original.Current.ControlType.Id) ||
                    !object.Equals(provider.GetPropertyValue(AutomationElement.IsPasswordProperty.Id),false) ||
                    !object.Equals(provider.GetPropertyValue(AutomationElement.IsEnabledProperty.Id),true) ||
                    !object.Equals(provider.GetPropertyValue(AutomationElement.IsOffscreenProperty.Id),false))throw ScrollChanged();
            }

            // Null means the optional binding is unavailable. No action has
            // been sent. Any identity or state disagreement stops the step.
            internal static Action<double> Bind(Shot scene,AutomationElement element,double position,
                double horizontal,double view,CancellationToken stop)
            {
                if(scene.Target.Name!="msedge")return null;
                var branch=new Stack<AutomationElement>();
                var current=element;
                while(current!=null && current.Current.NativeWindowHandle==0) {
                    stop.ThrowIfCancellationRequested();
                    if(branch.Count>=60)return null;
                    if(current.Current.ProcessId!=scene.Target.Pid)throw ScrollChanged();
                    branch.Push(current);
                    current=TreeWalker.RawViewWalker.GetParent(current);
                }
                if(current==null || branch.Count==0 || branch.Peek().Current.ControlType!=ControlType.Document)return null;
                if(string.Join(",",branch.Peek().GetRuntimeId())!=scene.Nodes.Single(n=>n.Role=="document").RuntimeKey)
                    throw ScrollChanged();
                int hwnd=current.Current.NativeWindowHandle;
                var renderer=new IntPtr(hwnd);
                if(!Owned(renderer,scene.Target))throw ScrollChanged();
                if(WindowClass(renderer)!=Renderer)return null;
                var host=current.GetRuntimeId();
                if(host==null || host.Length!=6)return null;
                if(host[1]!=hwnd)throw ScrollChanged();
                stop.ThrowIfCancellationRequested();
                Guid service=typeof(Accessible).GUID,fragment=typeof(Fragment).GUID;
                Accessible client;
                if(AccessibleObjectFromWindow(renderer,ObjectClient,ref service,out client)!=0)return null;
                var services=client as Services;
                Fragment item;
                if(services==null || services.QueryService(ref service,ref fragment,out item)!=0 || item==null)return null;

                // Follow just the known ancestry. Never scan names or text
                // of unrelated nodes. Limit work on deep or very wide trees.
                int budget=96;
                int[] parent=host;
                while(branch.Count!=0) {
                    stop.ThrowIfCancellationRequested();
                    var original=branch.Pop();
                    var id=original.GetRuntimeId();
                    if(parent!=host) {
                        item=item.Navigate(FirstChild);
                        while(item!=null && !Matches(hwnd,host,id,item.GetRuntimeId())) {
                            stop.ThrowIfCancellationRequested();
                            if(--budget==0)return null;
                            item=item.Navigate(NextSibling);
                        }
                        if(item==null)throw ScrollChanged();
                    }
                    Check(original,item,renderer,host,parent);
                    parent=id;
                }

                var box=item.Rectangle();
                var rect=element.Current.BoundingRectangle;
                var source=(Provider)item;
                if(box.Left!=rect.Left || box.Top!=rect.Top || box.Width!=rect.Width || box.Height!=rect.Height ||
                    !object.Equals(source.GetPropertyValue(AutomationElement.NameProperty.Id),element.Current.Name) ||
                    !Owned(renderer,scene.Target))throw ScrollChanged();
                var pattern=source.GetPatternProvider(ScrollPattern.Pattern.Id) as Scroll;
                if(pattern==null)return null;
                // Chromium returns a pattern on this very node. A distinct
                // COM object with matching percentages is not proof of identity.
                if(!object.ReferenceEquals(item,pattern) || pattern.VerticallyScrollable()==0 || pattern.VerticalPercent()!=position ||
                    pattern.VerticalViewSize()!=view || pattern.HorizontalPercent()!=horizontal)throw ScrollChanged();
                // Chromium converts both percentages to pixel positions.
                // Preserve an existing horizontal offset on wide documents.
                return goal=>pattern.SetScrollPercent(horizontal,goal);
            }
        }
    }
}
