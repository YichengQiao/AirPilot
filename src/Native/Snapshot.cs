using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace AirPilot
{
    public static partial class Desktop
    {
        [DllImport("user32.dll")]
        static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);

        // UIA identities never leave this process. Model-facing IDs are local
        // to a single frame, not reusable references to controls on later pages.
        sealed class Anchor
        {
            public AutomationElement Element;
            public int[] RuntimeId;
            public byte[] ValueDigest;
        }
        sealed class Frame
        {
            public Dictionary<int, Anchor> Anchors = new Dictionary<int, Anchor>();
            public int FocusedId;
            public bool AmbiguousFocus;
            public int Visited;
            public string Caption, Class;
            public int[] Root;
            public readonly List<string> Pages = new List<string>();
            public string FindButton;
            public int SelectedBrowserTab;
            public bool Incomplete;
            public bool ArtworkOnly;
            public bool ToggleOnly;
            public bool NoArtwork;
            public readonly List<Tuple<int,long>> Panes=new List<Tuple<int,long>>();
            public bool? VerifiedCompositor;
            public readonly HashSet<int> DocumentControls=new HashSet<int>();
            public readonly HashSet<int> DocumentImages=new HashSet<int>();
            public readonly List<AutomationElement> Matches = new List<AutomationElement>();
            public ScrollIndex Scroll;
        }
        static readonly ConditionalWeakTable<Shot, Frame> Frames = new ConditionalWeakTable<Shot, Frame>();
        static readonly Regex SecretLabel = new Regex(
            @"(密码|验证码|密钥|口令|安全码|助记词|(?:^|\b)(?:password|passcode|passphrase|secret|recovery phrase|security code|one[ -]?time code|api[ _-]?key|(?:access|auth|refresh) token|cvv|otp)\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        // Edge adds transient status text to the selected tab while loading.
        // Only use the independently verified document title as its prefix.
        // The tab runtime identity, window caption and URL remain mandatory.
        static string StableTabName(string name,string title)
        {
            if(!string.IsNullOrEmpty(title) && name.Length>title.Length && name.StartsWith(title,StringComparison.Ordinal) &&
                !char.IsLetterOrDigit(name[title.Length]))return title;
            return name;
        }
        // Preserve the order and contents of the displayed alternatives without
        // keeping a window tree in a button closure or pending utterance.
        internal static string ChoiceStamp(Shot shot)
        {
            // Edge adds/removes a status suffix on its own selected tab after
            // loading. Keep the full document title, address, tab runtime ID,
            // window caption and all web content bound to the choice.
            Frame frame;
            int tab=Frames.TryGetValue(shot,out frame)?frame.SelectedBrowserTab:0;
            var documents=tab==0?null:shot.Nodes.Where(n=>n.Role=="document" && !n.Editable &&
                n.ValueHash!=null && !string.IsNullOrEmpty(n.Name)).Take(2).ToList();
            string title=documents!=null && documents.Count==1?documents[0].Name:null;
            using(var stream=new MemoryStream())
            using(var writer=new BinaryWriter(stream,System.Text.Encoding.Unicode))
            using(var hash=System.Security.Cryptography.SHA256.Create()) {
                writer.Write(shot.Surface??"");writer.Write(shot.Sensitive);
                writer.Write(shot.Left);writer.Write(shot.Top);writer.Write(shot.Width);writer.Write(shot.Height);
                writer.Write(frame!=null && !frame.Incomplete);
                foreach(var n in shot.Nodes) {
                    var name=n.Name??"";
                    if(n.Id==tab && n.Role=="tabitem")name=StableTabName(name,title);
                    writer.Write(n.Id);writer.Write(n.RuntimeKey??"");writer.Write(name);
                    writer.Write(n.Role??"");writer.Write(n.ValueHash??"");writer.Write(n.Value??"");
                    writer.Write(n.Enabled);writer.Write(n.Editable);writer.Write(n.ValueClipped);
                    writer.Write(n.X);writer.Write(n.Y);writer.Write(n.W);writer.Write(n.H);
                }
                writer.Flush();stream.Position=0;
                return Convert.ToBase64String(hash.ComputeHash(stream));
            }
        }

        static bool SameSurface(Shot before, Shot after)
        {
            Frame a, b;
            return Frames.TryGetValue(before, out a) && Frames.TryGetValue(after, out b) &&
                before.Surface == after.Surface && a.Caption == b.Caption && a.Class == b.Class && a.Root != null &&
                b.Root != null && a.Root.SequenceEqual(b.Root);
        }

        static byte[] Digest(string value)
        {
            using (var hash = SHA256.Create())
                return hash.ComputeHash(Encoding.Unicode.GetBytes(value ?? ""));
        }

        static string Clip(string text, int count)
        {
            if (string.IsNullOrEmpty(text)) return "";
            if (text.Length <= count) return text;
            return text.Substring(0, char.IsHighSurrogate(text[count - 1]) ? count - 1 : count) + "…";
        }

        static T Pattern<T>(AutomationElement e, AutomationPattern pattern) where T : class
        {
            object obj;
            return e.TryGetCurrentPattern(pattern, out obj) ? obj as T : null;
        }

        static string Role(ControlType type)
        {
            if (type == ControlType.Edit) return "field";
            if (type == ControlType.Hyperlink) return "link";
            if (type == ControlType.SplitButton) return "button";
            if (type == ControlType.RadioButton) return "radio";
            if (type == ControlType.Group || type == ControlType.Pane || type == ControlType.TitleBar ||
                type == ControlType.Window || type == ControlType.Separator || type == ControlType.ToolBar ||
                type == ControlType.MenuBar || type == ControlType.ScrollBar || type == ControlType.Thumb)
                return "";
            string name = type.ProgrammaticName;
            return name.Substring(name.LastIndexOf('.') + 1).ToLowerInvariant();
        }

        static bool Place(Node node, System.Windows.Rect r, Shot shot)
        {
            if (r.IsEmpty || r.Width <= 0 || r.Height <= 0) return false;
            node.X = Math.Max(0, (int)Math.Floor(r.Left) - shot.Left);
            node.Y = Math.Max(0, (int)Math.Floor(r.Top) - shot.Top);
            node.W = Math.Min(shot.Width, (int)Math.Ceiling(r.Right) - shot.Left) - node.X;
            node.H = Math.Min(shot.Height, (int)Math.Ceiling(r.Bottom) - shot.Top) - node.Y;
            return node.W > 0 && node.H > 0;
        }

        // A checkbox walk only needs HWND metadata for a possible foreign
        // compositor. Match the fresh guard properties and the exact pane
        // back to this capture before accepting its handle for verification.
        static int TogglePaneHandle(AutomationElement pane,int pid)
        {
            var request=AncestorRequest(false);
            request.Add(AutomationElement.ControlTypeProperty);
            var fresh=pane.GetUpdatedCache(request);
            var c=fresh.Cached;
            if(c.IsPassword || c.ProcessId!=pid || c.ControlType!=ControlType.Pane ||
                !fresh.GetRuntimeId().SequenceEqual(pane.GetRuntimeId()))return 0;
            return c.NativeWindowHandle;
        }

        static partial void OnTreeGap(string reason,int depth,bool inDocument);
        static void Walk(AutomationElement e, Shot shot, Frame frame, int depth, CancellationToken token,
            bool inDocument=false,FieldSearch fields=null)
        {
            token.ThrowIfCancellationRequested();
            if (++frame.Visited > 3500 || depth > 60)
            {
                OnTreeGap(depth>60?"depth":"tree-limit",depth,inDocument);
                frame.Incomplete=true;
                shot.Sensitive = true;
                return;
            }
            var c = e.Cached;
            if (c.IsPassword || c.ProcessId != shot.Target.Pid)
            {
                // Never read the name, value, or descendants of a protected field.
                // An embedded foreign process must not be included in an image.
                shot.Sensitive = true;
                int handle=0;
                if(!c.IsPassword && c.ControlType==ControlType.Pane)
                    handle=frame.ToggleOnly?TogglePaneHandle(e,c.ProcessId):c.NativeWindowHandle;
                if(handle==0)frame.NoArtwork=true;
                else frame.Panes.Add(Tuple.Create(c.ProcessId,(long)handle));
                return;
            }
            string role = Role(c.ControlType);
            // Groups and panes can own a ScrollPattern even when they have no
            // model-facing node. Keep their providers local to this request.
            if(frame.Scroll!=null)frame.Scroll.Visit(e,depth,inDocument || c.ControlType==ControlType.Document,role);
            // Only an explicit find-field request indexes off-screen edits.
            // This index never becomes part of a Shot or model payload.
            if(fields!=null)fields.Visit(e,shot,depth,inDocument || c.ControlType==ControlType.Document,role);
            // An explicit list search may inspect button names beyond the
            // viewport. Never include hidden items in a Shot or model payload.
            if(frame.FindButton!=null && c.ControlType==ControlType.Button && !e.Current.IsPassword &&
                string.Equals((e.Current.Name??"").Trim(),frame.FindButton,StringComparison.OrdinalIgnoreCase))
                frame.Matches.Add(e);
            // Two tabs can have the same title, field names, values and geometry.
            // Include the selected tab even when it has scrolled out of the tab strip.
            // A checkbox check needs the selected tab, never selection state
            // for every other row. Keep NotSupported distinct from true.
            bool selectedTab=c.ControlType == ControlType.TabItem && object.Equals(frame.ToggleOnly ?
                e.GetCurrentPropertyValue(SelectionItemPattern.IsSelectedProperty,true) :
                e.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty,true),true);
            if (selectedTab)
                frame.Pages.Add("tab:" + string.Join(",", e.GetRuntimeId()));
            if (c.ControlType == ControlType.Document && !c.IsOffscreen)
            {
                frame.Pages.Add("doc:" + string.Join(",", e.GetRuntimeId()));
                inDocument=true;
            }
            Node node = new Node { Role = role, Enabled = !frame.ToggleOnly && c.IsEnabled };
            bool visible=depth!=0 && role!="" && !c.IsOffscreen && Place(node,c.BoundingRectangle,shot);
            if(visible && frame.Scroll!=null) {
                // A scroll token needs the active page and protected-branch
                // checks, not toolbar captions or a copy of every child row.
                if(++frame.Scroll.Visible>450) { frame.Incomplete=shot.Sensitive=true;return; }
                if(!selectedTab && role!="document" && role!="field" && role!="combobox") {
                    if(e.Current.IsPassword) { frame.NoArtwork=shot.Sensitive=true;return; }
                    if(inDocument && SecretLabel.IsMatch((e.Current.Name??"").Trim()))frame.NoArtwork=true;
                    visible=false;
                }
            }
            if (visible)
            {
                // A truncated table cannot vouch for the privacy of the entire
                // image. Suppress it before skipping any field-level checks.
                if (shot.Nodes.Count >= 450)
                {
                    OnTreeGap("node-limit",depth,inDocument);
                    frame.Incomplete=true;
                    shot.Sensitive = true;
                    return;
                }
                var a = new Anchor { Element = e, RuntimeId = e.GetRuntimeId() };
                node.RuntimeKey = string.Join(",", a.RuntimeId);
                // Do not cache ValueProperty or NameProperty on an entire subtree.
                // Query each name only after checking IsPassword on all ancestors.
                if (e.Current.IsPassword)
                {
                    frame.NoArtwork=true;
                    shot.Sensitive = true;
                    return;
                }
                node.Name = Clip((e.Current.Name ?? "").Trim(), 180);
                if(inDocument && SecretLabel.IsMatch(node.Name))frame.NoArtwork=true;
                if (role == "field" || role == "combobox" || role == "document")
                {
                    IntPtr edit = EditHandle(e, shot.Target);
                    if (SecretLabel.IsMatch(node.Name) || (edit != IntPtr.Zero && ProtectedEdit(edit)))
                    {
                        frame.NoArtwork=true;
                        shot.Sensitive = true;
                        return;
                    }
                    // A checkbox snapshot never needs an editor's contents.
                    // Keep the address of the read-only Edge document and
                    // the editable/occlusion metadata of ordinary documents.
                    if(frame.ToggleOnly && role=="document" && !ToggleDocument(e,shot.Target,edit,node,a)) {
                        frame.NoArtwork=shot.Sensitive=true;
                        return;
                    }
                    // During image tracking only the document address is
                    // needed. Still visit every branch, check password status,
                    // protected names and edit styles, and keep all geometry.
                    bool readValue=!frame.ToggleOnly && (!frame.ArtworkOnly || (role=="document" &&
                        (frame.Scroll==null || shot.Target.Name=="msedge")));
                    ValuePattern p = readValue?Pattern<ValuePattern>(e, ValuePattern.Pattern):null;
                    if (p != null && !e.Current.IsPassword)
                    {
                        bool writable=!p.Current.IsReadOnly;
                        if(frame.Scroll!=null && writable) { frame.NoArtwork=shot.Sensitive=true;return; }
                        string value=writable?EditableValue(e,shot.Target,p,edit):p.Current.Value ?? "";
                        if(value!=null) {
                            node.Editable=writable;
                            node.ValueClipped=value.Length>512;
                            node.Value=Clip(value,512);
                            a.ValueDigest=Digest(value);
                        }
                    }
                    else if (readValue && p == null && edit != IntPtr.Zero)
                    {
                        string value = ClassicValue(e, shot.Target);
                        if (value != null)
                        {
                            node.Editable = true;
                            node.ValueClipped = value.Length > 512;
                            node.Value = Clip(value, 512);
                            a.ValueDigest = Digest(value);
                        }
                    }
                }
                if (role == "checkbox" && !frame.ArtworkOnly)
                {
                    // Disabled siblings still count for overlap and duplicate
                    // labels. Only the checkbox action needs an enabled bit.
                    if(frame.ToggleOnly)node.Enabled=e.Current.IsEnabled;
                    TogglePattern p = Pattern<TogglePattern>(e, TogglePattern.Pattern);
                    if (p != null) node.Value = p.Current.ToggleState.ToString();
                }
                if (node.Name.Length != 0 || (role != "text" && role != "image" && role != "custom"))
                {
                    if (a.ValueDigest != null) node.ValueHash=Convert.ToBase64String(a.ValueDigest);
                    // Single-page navigation can reuse both the document and
                    // control runtime IDs. Bind approvals to the address too.
                    if(role=="document" && !node.Editable && node.ValueHash!=null &&
                        (shot.Target.Name=="msedge" || shot.Target.Name=="chrome"))
                        frame.Pages.Add("address:"+node.ValueHash);
                    node.Id = shot.Nodes.Count + 1;
                    if(selectedTab && !inDocument && (shot.Target.Name=="msedge" || shot.Target.Name=="chrome"))
                        frame.SelectedBrowserTab=node.Id;
                    shot.Nodes.Add(node);
                    frame.Anchors.Add(node.Id, a);
                    if(inDocument && (role=="field" || role=="button") &&
                        c.BoundingRectangle.Left>=shot.Left && c.BoundingRectangle.Top>=shot.Top &&
                        c.BoundingRectangle.Right<=shot.Left+shot.Width && c.BoundingRectangle.Bottom<=shot.Top+shot.Height)
                        frame.DocumentControls.Add(node.Id);
                    // Only controls admitted by this walk can bind raw input.
                    // Focus stays local to this frame.
                    if(!frame.ToggleOnly && c.HasKeyboardFocus) {
                        if(frame.FocusedId!=0)frame.AmbiguousFocus=true;
                        frame.FocusedId=node.Id;
                    }
                    if(inDocument && role=="image" && !frame.NoArtwork &&
                        c.BoundingRectangle.Left>=shot.Left && c.BoundingRectangle.Top>=shot.Top &&
                        c.BoundingRectangle.Right<=shot.Left+shot.Width && c.BoundingRectangle.Bottom<=shot.Top+shot.Height)
                        frame.DocumentImages.Add(node.Id);
                }
            }
            var children = e.CachedChildren;
            if (children == null) return;
            foreach (AutomationElement child in children)
            {
                if (frame.Visited > 3500) break;
                try { Walk(child, shot, frame, depth + 1, token,inDocument,fields); }
                catch (ElementNotAvailableException) { frame.Incomplete=shot.Sensitive=true;OnTreeGap("unavailable",depth+1,inDocument); }
                catch (COMException) { frame.Incomplete=shot.Sensitive=true;OnTreeGap("provider",depth+1,inDocument); }
                catch (InvalidOperationException) { frame.Incomplete=shot.Sensitive=true;OnTreeGap("invalid",depth+1,inDocument); }
            }
        }

        static bool ToggleDocument(AutomationElement e,Target target,IntPtr edit,Node node,Anchor anchor)
        {
            var value=Pattern<ValuePattern>(e,ValuePattern.Pattern);
            if(e.Current.IsPassword)return false;
            bool writable=value!=null && !value.Current.IsReadOnly;
            if(target.Name=="msedge") {
                if(value==null || writable || edit!=IntPtr.Zero || e.Current.IsPassword)return false;
                string address=value.Current.Value;
                if(string.IsNullOrEmpty(address) || address.Length>512 || DriveOrigin(address)==null)return false;
                node.Value=address;
                anchor.ValueDigest=Digest(address);
                return true;
            }
            if(edit!=IntPtr.Zero) {
                // A classic multiline edit may have no ValuePattern. Never
                // issue WM_GETTEXT or infer writability from a failed query.
                int style=GetWindowLong(edit,-16);
                if(style==0 || (style&0x800)!=0 || EditHandle(e,target)!=edit || ProtectedEdit(edit))return false;
                writable=value==null || writable;
            }
            if(!writable || e.Current.IsPassword)return false;
            node.Editable=true;
            return true;
        }

        // Window enumeration authorizes a specific source caption. Do this
        // check before UIA can materialize the source's fields, and again
        // after a potentially slow provider returns.
        internal static void CheckCopySource(Target target)
        {
            var title=new StringBuilder(512);
            if(Current(target)) {
                int length=GetWindowText(new IntPtr(target.Handle),title,title.Capacity);
                if(length>0 && length<title.Capacity-1 && title.ToString()==target.Title)return;
            }
            throw new InvalidOperationException("来源窗口已变化，请重新选择。 Source window changed. Select it again.");
        }

        // Compiled away unless a test host measures access to the UIA subtree.
        static partial void OnTreeRead(Target target);
        static Shot ReadTree(Target target, CancellationToken token, string findButton=null,bool copySource=false,
            bool artworkOnly=false,bool scrollRegions=false,bool toggleOnly=false,FieldSearch fields=null)
        {
            token.ThrowIfCancellationRequested();
            if (target == null) throw new InvalidOperationException("Select an application first.");
            if(copySource)CheckCopySource(target);
            var shot = new Shot { Target = new Target {
                Handle = target.Handle, Born = target.Born, Pid = target.Pid,
                Title = target.Title, Name = target.Name } };
            target = shot.Target;
            if (!Bounds(target, out shot.Left, out shot.Top, out shot.Width, out shot.Height))
                throw new InvalidOperationException("Select a visible application window.");
            Guard(shot, token);
            var request = new CacheRequest { TreeScope = TreeScope.Subtree, TreeFilter = Automation.ControlViewCondition };
            request.Add(AutomationElement.ProcessIdProperty);
            request.Add(AutomationElement.IsPasswordProperty);
            if(!toggleOnly) {
                request.Add(AutomationElement.NativeWindowHandleProperty);
                request.Add(AutomationElement.IsEnabledProperty);
                request.Add(AutomationElement.HasKeyboardFocusProperty);
            }
            request.Add(AutomationElement.IsOffscreenProperty);
            request.Add(AutomationElement.ControlTypeProperty);
            request.Add(AutomationElement.BoundingRectangleProperty);
            if(!toggleOnly)request.Add(SelectionItemPattern.IsSelectedProperty);
            if(scrollRegions || fields!=null)request.Add(AutomationElement.IsScrollPatternAvailableProperty);
            IntPtr hwnd = new IntPtr(target.Handle);
            AutomationElement root = AutomationElement.FromHandle(hwnd);
            if (root == null || root.Current.ProcessId != target.Pid)
                throw new InvalidOperationException("Cannot identify the application window.");
            Frame frame = Frames.GetOrCreateValue(shot);
            if(scrollRegions)frame.Scroll=new ScrollIndex();
            frame.ArtworkOnly=artworkOnly;
            frame.ToggleOnly=toggleOnly;
            frame.FindButton=findButton;
            frame.Root = root.GetRuntimeId();
            frame.Class = WindowClass(hwnd);
            var caption = new StringBuilder(512);
            GetWindowText(hwnd, caption, caption.Capacity);
            if(copySource && caption.ToString()!=target.Title)
                throw new InvalidOperationException("来源窗口已变化，请重新选择。 Source window changed. Select it again.");
            shot.Target.Title = frame.Caption = caption.ToString();
            AutomationElement cached;
            OnTreeRead(target);
            if(scrollRegions)OnScrollStage("request");
            if(toggleOnly)OnToggleTiming("request");
            try { cached=root.GetUpdatedCache(request); }
            catch (IndexOutOfRangeException ex)
            {
                // Edge can replace the document while UIA is decoding the tree.
                throw new InvalidOperationException("窗口正在更新，请重新预览。 Window is changing. Preview again.",ex);
            }
            if(scrollRegions)OnScrollStage("cached");
            if(toggleOnly)OnToggleTiming("cached");
            Walk(cached, shot, frame, 0, token,false,fields);
            shot.Surface = string.Join("|", target.Pid, target.Born, target.Handle, frame.Class,
                string.Join(",", frame.Root), string.Join("/", frame.Pages), frame.Caption);
            Guard(shot, token);
            if(copySource)CheckCopySource(target);
            return shot;
        }

        internal static Shot CaptureCopySource(Target target,CancellationToken token)
        {
            using(new PhysicalPixels())return ReadTree(target,token,null,true);
        }

        // Keep only the identity and verified edit, never the image or the UIA tree.
        public static Step FollowUp(Shot shot, Step step, Receipt receipt)
        {
            if (!receipt.Verified || shot.Surface == null) return null;
            if (step.Op == "scroll") return new Step { Op="scroll", Amount=step.Amount, Surface=shot.Surface };
            var field = Rules.Bound(shot, step);
            if (step.Op != "set" || field == null || string.IsNullOrEmpty(field.RuntimeKey)) return null;
            return new Step { Op="set", Id=field.Id, Why=field.Name, Text=step.Text,
                Surface=shot.Surface, RuntimeKey=field.RuntimeKey, ListStamp=step.ListStamp };
        }

        static byte[] ImageOf(Shot shot, CancellationToken token)
        {
            if ((long)shot.Width * shot.Height > 24000000)
                throw new InvalidOperationException("Window too large for capture. Resize the window first.");
            using (var bitmap = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppRgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Black);
                    IntPtr hdc = g.GetHdc();
                    // PW_RENDERFULLCONTENT. Deliberately no screen-copy fallback.
                    try
                    {
                        if (!PrintWindow(new IntPtr(shot.Target.Handle), hdc, 2))
                            throw new InvalidOperationException("This application did not allow a window capture.");
                    }
                    finally { g.ReleaseHdc(hdc); }
                }
                Guard(shot, token);
                bool blank = true;
                for (int y = 0; blank && y < shot.Height; y += Math.Max(1, shot.Height / 24))
                    for (int x = 0; blank && x < shot.Width; x += Math.Max(1, shot.Width / 24))
                        blank = (bitmap.GetPixel(x, y).ToArgb() & 0xffffff) == 0;
                if (blank) return null;
                using (var output = new MemoryStream())
                {
                    bitmap.Save(output, ImageFormat.Jpeg);
                    return output.ToArray();
                }
            }
        }

        public static Shot Capture(Target target, bool includeImage, CancellationToken token)
        {
            using (new PhysicalPixels())
            {
                Shot first = ReadTree(target, token);
                if (!includeImage || first.Sensitive) return first;
                byte[] jpeg = ImageOf(first, token);
                Shot last = ReadTree(target, token);
                Guard(first, token);
                if (jpeg != null && !last.Sensitive && SameSurface(first, last)) last.Jpeg = jpeg;
                return last;
            }
        }

        static Anchor Reference(Shot shot, int id)
        {
            Frame frame;
            Anchor anchor;
            if (!Frames.TryGetValue(shot, out frame) || !frame.Anchors.TryGetValue(id, out anchor))
                throw new InvalidOperationException("Unknown control. Preview the window again.");
            return anchor;
        }

        static bool SameReference(Anchor before, Anchor after)
        {
            return before.RuntimeId != null && after.RuntimeId != null &&
                before.RuntimeId.SequenceEqual(after.RuntimeId) &&
                (before.ValueDigest == null ? after.ValueDigest == null :
                    after.ValueDigest != null && before.ValueDigest.SequenceEqual(after.ValueDigest));
        }

        // Model responses can arrive after the user has switched pages or the
        // picture has changed. Compare only the area to be marked, so a clock
        // or caret elsewhere does not invalidate a visual answer.
        internal static bool SameMark(Shot first,Shot next,Step step)
        {
            if(step.Id>0)return Rules.StillBound(first,next,step);
            if(first.Sensitive || next.Sensitive || first.Jpeg==null || next.Jpeg==null ||
                string.IsNullOrEmpty(first.Surface) || first.Surface!=next.Surface ||
                first.Left!=next.Left || first.Top!=next.Top || first.Width!=next.Width ||
                first.Height!=next.Height || step.X<0 || step.Y<0)return false;
            try {
                using(var a=new MemoryStream(first.Jpeg))
                using(var b=new MemoryStream(next.Jpeg))
                using(var before=new Bitmap(a))
                using(var after=new Bitmap(b)) {
                    if(before.Width!=first.Width || before.Height!=first.Height || before.Size!=after.Size)return false;
                    CheckPatch(before,after,step.X,step.Y);
                    if(step.X2>=0 && step.Y2>=0) {
                        CheckPatch(before,after,step.X2,step.Y2);
                        for(int y=1;y<=3;y++)for(int x=1;x<=3;x++)
                            CheckPatch(before,after,step.X+(step.X2-step.X)*x/4,step.Y+(step.Y2-step.Y)*y/4);
                    }
                }
                return true;
            } catch(InvalidOperationException) { return false; }
        }

        // Direct coordinates have no UIA identity. Check the approved pixels
        // again immediately before using them, including the destination of a
        // drag. Compare patches instead of the whole image to tolerate clocks.
        static void CheckPixels(Shot shot, Step step, CancellationToken token)
        {
            byte[] next = ImageOf(shot, token);
            if (shot.Jpeg == null || next == null)
                throw new InvalidOperationException("Direct pointer input needs a fresh, visible window image.");
            using (var oldStream = new MemoryStream(shot.Jpeg))
            using (var newStream = new MemoryStream(next))
            using (var before = new Bitmap(oldStream))
            using (var after = new Bitmap(newStream))
            {
                CheckPatch(before, after, step.X, step.Y);
                if (step.Op == "drag") CheckPatch(before, after, step.X2, step.Y2);
            }
            Guard(shot, token);
        }

        static void CheckPatch(Bitmap before, Bitmap after, int x, int y)
        {
            if (before.Size != after.Size || x < 0 || y < 0 || x >= before.Width || y >= before.Height)
                throw new InvalidOperationException("Invalid pointer location.");
            int changed = 0;
            for (int yy = Math.Max(0, y - 16); yy < Math.Min(before.Height, y + 17); yy++)
                for (int xx = Math.Max(0, x - 16); xx < Math.Min(before.Width, x + 17); xx++)
                {
                    Color a = before.GetPixel(xx, yy), b = after.GetPixel(xx, yy);
                    if (Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) > 75 && ++changed > 20)
                        throw new InvalidOperationException("The image at the pointer changed. Preview again.");
                }
        }
    }
}
