using System;
using System.Linq;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        internal sealed class ListItem
        {
            internal Shot Scene;
            internal string Name, Key, ParentKey, ParentName;
            internal double Position;
            internal AutomationElement Element, Parent;
            internal Node Visible;

            internal bool SameList(ListItem other)
            {
                return other!=null && Key==other.Key && ParentKey==other.ParentKey && ParentName==other.ParentName;
            }
        }

        // A direct scrollable ancestor is required. Never send wheel events
        // to an estimated coordinate, or invoke an invisible button.
        internal static ListItem LocateButton(Shot origin,string name,CancellationToken stop)
        {
            using(new PhysicalPixels()) {
                Shot scene=ReadTree(origin.Target,stop,name);
                Frame frame;
                if(!SameSurface(origin,scene) || !Frames.TryGetValue(scene,out frame) ||
                    frame.Incomplete || frame.Matches.Count!=1) return null;
                Guard(origin,stop);
                var button=frame.Matches[0];
                if(!SafeElement(button,scene.Target) || !button.Current.IsEnabled ||
                    Rules.Restricted(new Step{Op="click"},new Node{Name=name}))return null;
                var parent=TreeWalker.ControlViewWalker.GetParent(button);
                if(parent==null || !SafeElement(parent,scene.Target) || parent.Current.IsOffscreen ||
                    !parent.Current.IsEnabled || parent.Current.ControlType==ControlType.Document)return null;
                var scroll=Pattern<ScrollPattern>(parent,ScrollPattern.Pattern);
                if(scroll==null || !scroll.Current.VerticallyScrollable)return null;
                string key=string.Join(",",button.GetRuntimeId());
                var node=scene.Nodes.SingleOrDefault(n=>n.RuntimeKey==key && n.Role=="button" &&
                    n.Enabled && n.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
                if(node!=null) {
                    var viewport=parent.Current.BoundingRectangle;
                    if(button.Current.IsOffscreen ||
                        !viewport.Contains(scene.Left+node.X+node.W/2.0,scene.Top+node.Y+node.H/2.0)) return null;
                } else if(!button.Current.IsOffscreen || Pattern<ScrollItemPattern>(button,ScrollItemPattern.Pattern)==null)
                    return null;
                string parentName=(parent.Current.Name??"").Trim();
                if(parentName.Length>100 || SecretLabel.IsMatch(parentName))return null;
                Guard(scene,stop);
                return new ListItem { Scene=scene, Name=name, Key=key, Element=button,
                    ParentKey=string.Join(",",parent.GetRuntimeId()), Parent=parent,
                    ParentName=parentName,
                    Position=scroll.Current.VerticalScrollPercent, Visible=node };
            }
        }

        internal static ListItem RevealButton(ListItem approved,CancellationToken stop)
        {
            using(new PhysicalPixels()) {
                var current=LocateButton(approved.Scene,approved.Name,stop);
                if(!approved.SameList(current) || approved.Visible!=null || current.Visible!=null ||
                    !Rules.StillBound(approved.Scene,current.Scene,new Step()) ||
                    approved.Position!=current.Position)return null;
                var item=Pattern<ScrollItemPattern>(current.Element,ScrollItemPattern.Pattern);
                if(item==null || !SafeElement(current.Element,current.Scene.Target) ||
                    !current.Element.Current.IsOffscreen)return null;
                GuardElement(current.Scene,current.Parent,stop);
                item.ScrollIntoView();
                for(int attempt=0;attempt<5;attempt++) {
                    Pause(100,stop);
                    var shown=LocateButton(approved.Scene,approved.Name,stop);
                    if(!approved.SameList(shown))return null;
                    if(shown.Visible!=null && shown.Position!=approved.Position)return shown;
                }
                return null;
            }
        }
    }
}
