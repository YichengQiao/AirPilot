using System.Linq;

namespace AirPilot
{
    public static partial class Desktop
    {
        // Before every write, including the final button, verify the entire
        // reviewed form. Do not save an earlier field someone has since changed.
        internal static bool SequenceMatches(Shot start,Shot now,Step[] plan,int index)
        {
            if (!SameSurface(start,now)) return false;
            for (int j=0;j<plan.Length;j++)
            {
                var step=plan[j];
                var old=Rules.Bound(start,step);
                var current=Rules.Bound(now,step);
                if (old==null || current==null) return false;
                var before=Reference(start,step.Id);
                var after=Reference(now,step.Id);
                if (j>=index || !Rules.Writes(step))
                {
                    if (!Rules.StillBound(start,now,step) || !SameReference(before,after)) return false;
                    continue;
                }
                if (before.RuntimeId==null || after.RuntimeId==null ||
                    !before.RuntimeId.SequenceEqual(after.RuntimeId) || old.Name!=current.Name ||
                    old.Role!=current.Role || !current.Enabled || current.Editable!=old.Editable ||
                    old.X!=current.X || old.Y!=current.Y || old.W!=current.W || old.H!=current.H) return false;
                if (step.Op=="toggle")
                {
                    if (current.Value!=(old.Value=="On"?"Off":"On")) return false;
                }
                else if (step.Op=="set" || step.Op=="append")
                {
                    string expected=(step.Op=="append"?old.Value:"")+step.Text;
                    if (after.ValueDigest==null || !Digest(expected).SequenceEqual(after.ValueDigest)) return false;
                }
                else return false;
            }
            return true;
        }
    }
}
