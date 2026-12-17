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
        // UIA can spend two seconds trying to foreground the renderer on a
        // non-input desktop. Bind Edge's own provider for one approved step.
        // Keep all UIA checks before dispatch and independent read-back after.
        static class EdgeProvider
        {
            const uint ObjectClient=0xfffffffc;
            const int AppendRuntimeId=3, Parent=0, NextSibling=1, PreviousSibling=2, FirstChild=3, LastChild=4;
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

            [ComImport,Guid("c7935180-6fb3-4201-b174-7df73adbf64a"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface TextValue
            {
                void SetValue([MarshalAs(UnmanagedType.LPWStr)] string value);
                [return:MarshalAs(UnmanagedType.BStr)] string Value();
                int IsReadOnly();
            }

            [ComImport,Guid("56d00bd0-c4f4-433c-a836-1a52a57e0892"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            interface CheckBox
            {
                void Toggle();
                ToggleState State();
            }

            static InvalidOperationException Changed()
            {
                return new InvalidOperationException("Edge accessibility provider changed.");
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
                    !object.Equals(provider.GetPropertyValue(AutomationElement.IsOffscreenProperty.Id),false))throw Changed();
            }

            // The control-view cache can predict which end is closer, never
            // the identity of a raw fragment. Positive counts start at the
            // front, negative at the back. Keep the old scan for wide rows.
            internal static int ProbeOrder(int index,int count,int budget)
            {
                if(count>budget)return budget;
                if(index<0 || index>=count)return 0;
                return index+1<=count-index ? index+1 : index-count;
            }

            static int ScrollOrder(Shot scene,AutomationElement element,int budget)
            {
                Frame frame;
                if(!Frames.TryGetValue(scene,out frame) || frame.Scroll==null)return 0;
                var area=frame.Scroll.Areas.FirstOrDefault(a=>object.ReferenceEquals(a.Element,element));
                if(area==null || area.Parent==null)return 0;
                // Walk already traversed this collection for this very step.
                // No provider calls, sibling names, values or persistent cache.
                var children=area.Parent.Element.CachedChildren;
                if(children==null)return 0;
                int count=children.Count;
                if(count>budget)return budget;
                for(int i=0;i<count;i++)
                    if(object.ReferenceEquals(children[i],element))return ProbeOrder(i,count,budget);
                return 0;
            }

            // Only the last edge of a nested scroll binding uses this search.
            // Control and raw views can differ. Alternate ends after the hint
            // runs out, sharing one remaining budget. A crossed or cyclic walk
            // is an identity failure, not permission to fall back to UIA.
            internal static T ScrollChild<T>(T parent,int hwnd,int[] host,int[] id,int budget,int order,
                CancellationToken stop,Func<T,int,T> navigate,Func<T,int[]> runtime) where T:class
            {
                T front=null,back=null;
                bool reverse=order<0;
                var visited=new HashSet<Tuple<int,int,int>>();
                for(int i=0;i<budget;i++) {
                    stop.ThrowIfCancellationRequested();
                    var item=reverse ?
                        (back==null?navigate(parent,LastChild):navigate(back,PreviousSibling)) :
                        (front==null?navigate(parent,FirstChild):navigate(front,NextSibling));
                    if(item==null)throw Changed();
                    stop.ThrowIfCancellationRequested();
                    var relative=runtime(item);
                    stop.ThrowIfCancellationRequested();
                    if(Matches(hwnd,host,id,relative))return item;
                    if(relative==null || relative.Length!=4 || relative[0]!=AppendRuntimeId ||
                        !visited.Add(Tuple.Create(relative[1],relative[2],relative[3])))throw Changed();
                    if(reverse)back=item;else front=item;
                    if(i+1>=Math.Abs(order))reverse=!reverse;
                }
                return null;
            }

            // Null means the optional binding is unavailable. No action has
            // been sent. Any identity or state disagreement stops the step.
            static Fragment Resolve(Shot scene,AutomationElement element,CancellationToken stop,bool scroll=false)
            {
                if(scene.Target.Name!="msedge")return null;
                var branch=new Stack<AutomationElement>();
                var current=element;
                while(current!=null && current.Current.NativeWindowHandle==0) {
                    stop.ThrowIfCancellationRequested();
                    if(branch.Count>=60)return null;
                    if(current.Current.ProcessId!=scene.Target.Pid)throw Changed();
                    branch.Push(current);
                    current=TreeWalker.RawViewWalker.GetParent(current);
                }
                if(current==null || branch.Count==0 || branch.Peek().Current.ControlType!=ControlType.Document)return null;
                if(string.Join(",",branch.Peek().GetRuntimeId())!=scene.Nodes.Single(n=>n.Role=="document").RuntimeKey)
                    throw Changed();
                int hwnd=current.Current.NativeWindowHandle;
                var renderer=new IntPtr(hwnd);
                if(!Owned(renderer,scene.Target))throw Changed();
                if(WindowClass(renderer)!=Renderer)return null;
                var host=current.GetRuntimeId();
                if(host==null || host.Length!=6)return null;
                if(host[1]!=hwnd)throw Changed();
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
                    if(scroll && branch.Count==0 && parent!=host) {
                        item=ScrollChild(item,hwnd,host,id,budget,ScrollOrder(scene,element,budget),stop,
                            (node,direction)=>node.Navigate(direction),node=>node.GetRuntimeId());
                        if(item==null)return null;
                    } else if(parent!=host) {
                        item=item.Navigate(FirstChild);
                        while(item!=null && !Matches(hwnd,host,id,item.GetRuntimeId())) {
                            stop.ThrowIfCancellationRequested();
                            if(--budget==0)return null;
                            item=item.Navigate(NextSibling);
                        }
                        if(item==null)throw Changed();
                    }
                    Check(original,item,renderer,host,parent);
                    parent=id;
                }

                var box=item.Rectangle();
                var rect=element.Current.BoundingRectangle;
                var source=(Provider)item;
                if(box.Left!=rect.Left || box.Top!=rect.Top || box.Width!=rect.Width || box.Height!=rect.Height ||
                    !object.Equals(source.GetPropertyValue(AutomationElement.NameProperty.Id),element.Current.Name) ||
                    !Owned(renderer,scene.Target))throw Changed();
                return item;
            }

            internal static Action<string> BindDictation(Shot scene,int id,AutomationElement element,
                string expected,CancellationToken stop)
            {
                // Require the same direct route from initial consent through
                // every write on a verified Edge compositor. Never fall back
                // to a client call that may wait for focus after revocation.
                if(scene.Target.Name!="msedge" || !scene.Sensitive)return null;
                if(!DriveScope(scene,id) || expected==null || element.Current.ControlType!=ControlType.Edit ||
                    element.Current.IsPassword || !element.Current.IsEnabled || element.Current.IsOffscreen)throw Changed();
                var item=Resolve(scene,element,stop);
                if(item==null)throw Changed();
                var source=(Provider)item;
                var pattern=source.GetPatternProvider(ValuePattern.Pattern.Id) as TextValue;
                if(pattern==null)throw Changed();
                stop.ThrowIfCancellationRequested();
                if(!object.ReferenceEquals(item,pattern) || pattern.IsReadOnly()!=0 || element.Current.IsPassword ||
                    !object.Equals(source.GetPropertyValue(AutomationElement.IsPasswordProperty.Id),false) ||
                    pattern.Value()!=expected)throw Changed();
                return pattern.SetValue;
            }

            // Only LiveToggle may use this route. Keep the final state read
            // separate so no blocking COM call comes between claim and Toggle.
            internal static Action BindToggle(Shot scene,AutomationElement element,ToggleState expected,
                CancellationToken stop,out Func<bool> ready)
            {
                stop.ThrowIfCancellationRequested();
                if(scene.Target.Name!="msedge" || element.Current.ControlType!=ControlType.CheckBox ||
                    element.Current.IsPassword || !element.Current.IsEnabled || element.Current.IsOffscreen ||
                    (expected!=ToggleState.On && expected!=ToggleState.Off))throw Changed();
                var item=Resolve(scene,element,stop);
                if(item==null)throw Changed();
                var source=(Provider)item;
                var pattern=source.GetPatternProvider(TogglePattern.Pattern.Id) as CheckBox;
                if(pattern==null || !object.ReferenceEquals(item,pattern) || pattern.State()!=expected)throw Changed();
                var id=element.GetRuntimeId();
                if(id==null || id.Length!=6 || element.Current.IsPassword)throw Changed();
                var name=element.Current.Name;
                var rect=element.Current.BoundingRectangle;
                // This provider can outlive a speech hypothesis. Match it
                // back to the original renderer and fragment after the fresh
                // UIA tree has independently confirmed the whole page.
                ready=delegate {
                    IntPtr owner;
                    if(WindowFromAccessibleObject((Accessible)item,out owner)!=0 || owner!=new IntPtr(id[1]) ||
                        !Owned(owner,scene.Target) || !Matches(id[1],id,id,item.GetRuntimeId()) ||
                        !object.Equals(source.GetPropertyValue(AutomationElement.IsPasswordProperty.Id),false) ||
                        !object.Equals(source.GetPropertyValue(AutomationElement.IsEnabledProperty.Id),true) ||
                        !object.Equals(source.GetPropertyValue(AutomationElement.IsOffscreenProperty.Id),false) ||
                        !object.Equals(source.GetPropertyValue(AutomationElement.NameProperty.Id),name))return false;
                    var box=item.Rectangle();
                    return box.Left==rect.Left && box.Top==rect.Top && box.Width==rect.Width && box.Height==rect.Height &&
                        pattern.State()==expected;
                };
                return pattern.Toggle;
            }

            internal static Action<double> BindScroll(Shot scene,AutomationElement element,double position,
                double horizontal,double view,CancellationToken stop)
            {
                var item=Resolve(scene,element,stop,true);
                if(item==null)return null;
                var pattern=((Provider)item).GetPatternProvider(ScrollPattern.Pattern.Id) as Scroll;
                if(pattern==null)return null;
                // Chromium returns a pattern on this very node. A distinct
                // COM object with matching percentages is not proof of identity.
                if(!object.ReferenceEquals(item,pattern) || pattern.VerticallyScrollable()==0 || pattern.VerticalPercent()!=position ||
                    pattern.VerticalViewSize()!=view || pattern.HorizontalPercent()!=horizontal)throw Changed();
                // Chromium converts both percentages to pixel positions.
                // Preserve an existing horizontal offset on wide documents.
                return goal=>pattern.SetScrollPercent(horizontal,goal);
            }
        }
    }
}
