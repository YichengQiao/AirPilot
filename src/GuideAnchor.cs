using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // An annotation can follow a control across layout changes. This identity
    // must never substitute for a write's original snapshot and approval.
    internal sealed class GuideAnchor
    {
        readonly long handle,born;
        readonly int pid;
        readonly bool sensitive,editable;
        readonly string runtime,identity,originalValue;
        internal readonly string ListStamp;
        volatile bool valueChanged;
        int left,top,width,height,x,y,w,h;

        // Length-prefixed UTF-16 distinguishes null from empty, preserves
        // literal separators and never stores a control's text in the anchor.
        static string Digest(params string[] parts)
        {
            using(var data=new MemoryStream())
            using(var writer=new BinaryWriter(data))
            using(var hash=SHA256.Create()) {
                foreach(string part in parts) {
                    writer.Write(part==null?-1:part.Length);
                    if(part!=null)foreach(char ch in part)writer.Write((ushort)ch);
                }
                data.Position=0;
                return Convert.ToBase64String(hash.ComputeHash(data));
            }
        }

        static string Identity(Shot s,Node n)
        {
            return Digest(s.Target.Name,s.Target.Title,s.Surface,s.SheetName,n.Name,n.Role);
        }
        static string Value(Node n)
        {
            return Digest(n.ValueHash,n.Value,n.ValueClipped?"clipped":"full");
        }

        static bool Valid(Shot s)
        {
            return s!=null && s.Target!=null && s.Target.Handle!=0 && s.Target.Born>0 && s.Target.Pid>0 &&
                !string.IsNullOrWhiteSpace(s.Target.Name) && !string.IsNullOrWhiteSpace(s.Target.Title) &&
                !string.IsNullOrWhiteSpace(s.Surface) && s.Nodes!=null && s.Width>0 && s.Height>0 &&
                (long)s.Left+s.Width-1<=int.MaxValue && (long)s.Top+s.Height-1<=int.MaxValue;
        }
        static string Label(string name)
        {
            return Regex.Replace(name??"",@"[\s_&：:…\.]","");
        }

        // Ordinal IDs can change on each walk. Resolve by runtime identity
        // after creation and still require a unique ID in the current shot.
        static Node Unique(Shot scene,int id,string runtime)
        {
            Node found=null;
            foreach(var n in scene.Nodes) {
                if(n==null)return null;
                if(runtime==null?n.Id!=id:n.RuntimeKey!=runtime)continue;
                if(found!=null)return null;
                found=n;
            }
            if(found==null || found.Id<=0 || !found.Enabled || string.IsNullOrWhiteSpace(found.RuntimeKey) ||
                string.IsNullOrWhiteSpace(found.Role) || string.IsNullOrWhiteSpace(found.Name) ||
                found.Name.Length>180 || (found.Name.Length==180 && found.Name.EndsWith("…",StringComparison.Ordinal)) ||
                found.X<0 || found.Y<0 || found.W<=0 || found.H<=0 ||
                found.X>scene.Width-found.W || found.Y>scene.Height-found.H)return null;
            string name=Label(found.Name);
            if(name.Length==0)return null;
            foreach(var other in scene.Nodes) {
                if(other==found)continue;
                if(other.Id==found.Id || other.RuntimeKey==found.RuntimeKey)return null;
                // A static label often repeats its associated field's name.
                if(!other.Enabled || (found.Role!="text" && other.Role=="text" && !other.Editable))continue;
                if(string.Equals(name,Label(other.Name),StringComparison.OrdinalIgnoreCase))return null;
            }
            return found;
        }

        GuideAnchor(Shot scene,Node n,string expected=null,string listStamp=null)
        {
            ListStamp=listStamp;
            handle=scene.Target.Handle; born=scene.Target.Born; pid=scene.Target.Pid;
            sensitive=scene.Sensitive; editable=n.Editable; runtime=n.RuntimeKey;
            identity=Identity(scene,n); originalValue=expected??Value(n);
            Remember(scene,n);
        }
        internal static GuideAnchor Create(Shot scene,int id,string listStamp=null)
        {
            if(id<=0 || !Valid(scene))return null;
            var n=Unique(scene,id,null);
            return n==null?null:new GuideAnchor(scene,n,listStamp:listStamp);
        }

        // Build the expected post-write identity without modifying the approved
        // snapshot. It is usable only after a real dispatch and matching read-back.
        internal static GuideAnchor ExpectedEdit(Shot scene,Node field,string value,out string hash)
        {
            hash=null;
            if(!Valid(scene) || field==null || field.Role!="field" || !field.Editable ||
                field.ValueClipped || string.IsNullOrEmpty(field.ValueHash) || string.IsNullOrWhiteSpace(value) ||
                value.Length>512 || Unique(scene,field.Id,null)!=field)return null;
            using(var sha=SHA256.Create())
                hash=Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.Unicode.GetBytes(value)));
            return new GuideAnchor(scene,field,Digest(hash,value,"full"));
        }

        internal Node Resolve(Shot now)
        {
            if(!Valid(now) || now.Target.Handle!=handle || now.Target.Pid!=pid || now.Target.Born!=born ||
                now.Sensitive!=sensitive)return null;
            var n=Unique(now,0,runtime);
            if(n==null || n.Editable!=editable || Identity(now,n)!=identity)return null;
            if(!valueChanged && Value(n)!=originalValue)valueChanged=true;
            return n;
        }

        internal bool Unchanged(Shot now,Node n)
        {
            return n!=null && Resolve(now)==n && !valueChanged && (!n.ValueClipped || !string.IsNullOrEmpty(n.ValueHash));
        }
        internal void InvalidateReplies() { valueChanged=true; }

        internal bool Moved(Target window,int l,int t,int w,int h)
        {
            return window!=null && window.Handle==handle && window.Pid==pid && window.Born==born &&
                w>0 && h>0 && (left!=l || top!=t || width!=w || height!=h);
        }

        internal bool SamePlacement(Shot now,Node n)
        {
            return n!=null && Resolve(now)==n && left==now.Left && top==now.Top &&
                width==now.Width && height==now.Height && x==n.X && y==n.Y && w==n.W && h==n.H;
        }
        void Remember(Shot scene,Node n)
        {
            left=scene.Left; top=scene.Top; width=scene.Width; height=scene.Height;
            x=n.X; y=n.Y; w=n.W; h=n.H;
        }
        internal void Placed(Shot now,Node n)
        {
            if(n!=null && Resolve(now)==n)Remember(now,n);
        }
    }
}
