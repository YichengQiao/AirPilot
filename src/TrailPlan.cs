using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AirPilot
{
    // The guide keeps identity and value digests, never the original desktop
    // tree. A mark cannot grant input permission or infer a button click.
    internal sealed class TrailPlan
    {
        internal const int Limit=6;
        readonly GuideAnchor[] anchors;
        readonly string[] expected;
        readonly bool[] matched;
        readonly bool followsFocus;
        int lastFocus=-1;
        bool armed,seenOnce,manualPending;
        internal int Index { get; private set; }
        internal int Revision { get; private set; }
        internal int Count { get { return anchors.Length; } }
        internal GuideAnchor Current { get { return anchors[Index]; } }
        internal bool ChecksValue { get { return expected[Index]!=null; } }
        internal bool Matched { get { return matched[Index]; } }
        internal bool HasGoals { get { return !followsFocus; } }

        static string Hash(string text)
        {
            using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(Encoding.Unicode.GetBytes(text)));
        }

        static bool WellFormed(string value)
        {
            if(value==null)return true;
            for(int i=0;i<value.Length;i++) {
                if(!char.IsSurrogate(value[i]))continue;
                if(!char.IsSurrogatePair(value,i))return false;
                i++;
            }
            return true;
        }
        static bool Usable(Node n)
        {
            return n!=null && WellFormed(n.Name) && WellFormed(n.Value) &&
                GuideReply.Bind(new Step { Op="highlight" },n)!=null;
        }
        static string Label(string value)
        {
            return Regex.Replace(value??"",@"[\s_&：:…\.]","");
        }
        // Preserve the UIA traversal order for a form. An automatic tour never
        // chooses a button or guesses which action should finish a form.
        internal static Node[] Select(Shot scene,string[] names,Func<Node,bool> candidate)
        {
            if(scene==null || scene.Nodes==null || names==null || names.Length>Limit)return null;
            if(names.Length==0) {
                var fields=scene.Nodes.Where(n=>n!=null && ((n.Role=="field" && n.Editable) || n.Role=="checkbox")
                    && Usable(n) && candidate(n) && GuideAnchor.Create(scene,n.Id)!=null).Take(Limit).ToArray();
                return fields.Length>=2?fields:null;
            }
            if(names.Length<2)return null;
            var result=new List<Node>();
            foreach(string name in names) {
                string key=Label(name);
                if(key.Length==0)return null;
                var matches=scene.Nodes.Where(n=>n!=null && n.Enabled &&
                    string.Equals(key,Label(n.Name),StringComparison.OrdinalIgnoreCase) && Usable(n) && candidate(n)).Take(2).ToArray();
                if(matches.Length!=1 || result.Contains(matches[0]))return null;
                result.Add(matches[0]);
            }
            return result.ToArray();
        }

        TrailPlan(GuideAnchor[] members,string[] goals,bool focus)
        {
            anchors=members;expected=goals;followsFocus=focus;matched=new bool[members.Length];
        }
        internal static TrailPlan Create(Shot scene,Node[] nodes,Step[] steps)
        {
            if(nodes==null || nodes.Length<2 || nodes.Length>Limit || (steps!=null && steps.Length!=nodes.Length))return null;
            var members=new GuideAnchor[nodes.Length];
            var goals=new string[nodes.Length];
            var used=new HashSet<int>();
            for(int i=0;i<nodes.Length;i++) {
                var n=nodes[i];
                if(!Usable(n) || !used.Add(n.Id))return null;
                var anchor=GuideAnchor.Create(scene,n.Id);
                if(anchor==null || anchor.Resolve(scene)!=n)return null;
                members[i]=anchor;
                if(steps==null)continue;
                var step=steps[i];
                if(step==null || step.Id!=n.Id || !WellFormed(step.Text) ||
                    GuideReply.Bind(step,n)==null || Rules.Restricted(step,n))return null;
                switch(step.Op) {
                    case "set": goals[i]=Hash(step.Text);break;
                    case "append": goals[i]=Hash(n.Value+step.Text);break;
                    case "toggle": goals[i]=Hash(n.Value=="Off"?"On":"Off");break;
                    case "click": if(i!=nodes.Length-1)return null;break;
                    default: return null;
                }
            }
            var plan=new TrailPlan(members,goals,steps==null);
            plan.ReadValues(nodes);
            plan.armed=!plan.Matched;
            return plan;
        }
        internal Node[] Resolve(Shot scene)
        {
            var fields=new Node[Count];
            for(int i=0;i<Count;i++) {
                var n=anchors[i].Resolve(scene);
                if(!Usable(n))return null;
                fields[i]=n;
            }
            return fields;
        }
        internal bool Place(Shot scene,Node[] nodes)
        {
            bool moved=false;
            for(int i=0;i<Count;i++)if(!anchors[i].SamePlacement(scene,nodes[i])) {
                moved=true;
                anchors[i].Placed(scene,nodes[i]);
            }
            return moved;
        }
        void ReadValues(Node[] nodes)
        {
            for(int i=0;i<Count;i++)matched[i]=expected[i]!=null && expected[i]==Hash(nodes[i].Value);
        }
        internal void Seek(int index) { SelectIndex(index,true); }
        internal void Recheck()
        {
            // Never finish an utterance or count a matching edit across a gap
            // in visibility. Keep the selected step and the original anchors.
            Revision++;
            seenOnce=false;
        }
        void SelectIndex(int index,bool manual)
        {
            if(index<0 || index>=Count)return;
            Index=index;Revision++;seenOnce=false;manualPending=manual;
            // A deliberate Back must stay on the chosen item, even if its
            // expected value is already present. A new edit can arm it again.
            armed=!Matched;
        }
        internal void Observe(Node[] nodes,int focusedId,bool allowAdvance)
        {
            ReadValues(nodes);
            int focus=Array.FindIndex(nodes,n=>n.Id==focusedId);
            if(manualPending) {
                manualPending=false;
                armed=!Matched;
                lastFocus=focus;
                return;
            }
            if(followsFocus) {
                if(allowAdvance && focus>=0 && lastFocus!=focus && Index!=focus)SelectIndex(focus,false);
                lastFocus=focus;
                return;
            }
            if(!Matched)armed=true;
            if(!allowAdvance || !Matched || !armed || Index+1==Count) { seenOnce=false;return; }
            // A partially typed prefix can briefly equal the desired text.
            // Confirm on a second fresh sample. No action is ever dispatched.
            if(seenOnce)SelectIndex(Index+1,false);
            else seenOnce=true;
        }
    }
}
