// Synthetic physical pixels only. No windows, hooks, capture or input.
using System;
using System.Linq;
using System.Threading;
using System.Windows;
using PixelBox = System.Drawing.Rectangle;

namespace AirPilot
{
    internal sealed partial class Cockpit
    {
        internal static bool DictationPreviewFor(Preferences p,VoiceInput voice,bool continuous=true)
        {
            new VoiceRoute(p,continuous).Apply(voice);
            return voice.LocalDictationPreviews;
        }
    }

    public static partial class Desktop
    {
        static void Check(bool ok, string description)
        {
            if (!ok) throw new Exception(description);
        }

        static Shot ExampleShot()
        {
            var s = new Shot { Left=-1759, Top=-924, Width=1387, Height=821, Target=new Target() };
            s.Nodes.Add(new Node { Id=1, X=97, Y=59, W=351, H=103, Name="Title", Enabled=true });
            return s;
        }

        internal sealed partial class FieldWake
        {
            internal static void VerifyWait()
            {
                var token=CancellationToken.None;
                var scene=ExampleShot();
                using(var wake=WatchChanges(scene,scene.Nodes[0],token)) {
                    Check(!wake.Registered && !wake.Wait(10,token).GetAwaiter().GetResult(),
                        "An unverified control must use the timer only.");
                    for(int n=0;n<2000;n++)wake.Pulse();
                    Check(wake.Wait(500,token).GetAwaiter().GetResult() &&
                        !wake.Wait(0,token).GetAwaiter().GetResult(),"Notifications did not coalesce.");
                    var pending=wake.Wait(30000,token);
                    bool concurrent=false;
                    try { wake.Wait(0,token).GetAwaiter().GetResult(); }
                    catch(InvalidOperationException) { concurrent=true; }
                    Check(concurrent,"Concurrent reads were allowed.");
                    wake.Dispose();
                    AssertCanceled(pending);
                }
                using(var life=new CancellationTokenSource())
                using(var wake=new FieldWake(life.Token)) {
                    var pending=wake.Wait(30000,token);
                    life.Cancel();
                    AssertCanceled(pending);
                }
                Console.WriteLine("OK watch fallback, coalescing, single reader, cancellation and disposal");
            }
            static void AssertCanceled(System.Threading.Tasks.Task<bool> pending)
            {
                Check(SpinWait.SpinUntil(()=>pending.IsCompleted,2500) && pending.IsCanceled,
                    "A stopped watch was not canceled promptly.");
            }
        }

        static void Projection(double scale)
        {
            var s = ExampleShot();
            var n = s.Nodes[0];
            var dpi = new DpiScale(scale,scale);
            var origin = new Point(s.Left,s.Top);
            var size = new Size(s.Width/scale,s.Height/scale);
            double sx,sy;
            Check(Overlay.TryScale(s,origin,size,dpi,out sx,out sy),"Overlay should fit");
            var click = At(s,n.X+n.W/2,n.Y+n.H/2);
            double x = origin.X+(n.X+n.W*0.5)*sx*scale;
            double y = origin.Y+(n.Y+n.H*0.5)*sy*scale;
            Check(Math.Abs(x-click.X)<1 && Math.Abs(y-click.Y)<1,"Overlay and pointer centers disagree");
            var rounded = new Size((s.Width+0.8)/scale,(s.Height-0.8)/scale);
            Check(Overlay.TryScale(s,origin,rounded,dpi,out sx,out sy) &&
                Math.Abs((s.Width-1)*sx*scale-(s.Width-1))<0.01,"Layout rounding moved the far edge");
            Check(!Overlay.TryScale(s,new Point(0,0),size,dpi,out sx,out sy),"Wrong screen accepted");
            Check(!Overlay.TryScale(s,origin,size,new DpiScale(scale+0.25,scale+0.25),out sx,out sy),
                "Previous DPI accepted during a move");
            var work=new System.Drawing.Rectangle(-4000,-1100,(int)(1500*scale),(int)(880*scale));
            var panel=new System.Drawing.Rectangle(work.Right-(int)(480*scale),work.Top+35,
                (int)(470*scale),(int)(610*scale));
            var mark=new System.Drawing.Rectangle(panel.Left+25,panel.Top+(int)(220*scale),(int)(220*scale),(int)(140*scale));
            int gap=(int)(10*scale);
            var aside=Cockpit.Beside(work,panel,mark,gap);
            Check(work.Contains(aside) && !aside.IntersectsWith(mark) && aside.Right==mark.Left-gap &&
                aside.Size==panel.Size && aside.Top==panel.Top,"Panel failed to avoid an image on the left display");
            Check(Cockpit.Beside(work,aside,mark,gap)==aside && Cockpit.Beside(work,panel,work,gap)==panel,
                "Unnecessary panel move or an offscreen placement");
            var small=new System.Drawing.Rectangle(work.X+80,work.Y+30,220,100);
            var wide=new System.Drawing.Rectangle(work.X,small.Y+20,work.Width,53);
            var below=Cockpit.Beside(work,small,wide,gap);
            Check(below.Top==wide.Bottom+gap && below.Left==small.Left && work.Contains(below),
                "Panel could not move below a wide target");
            Console.WriteLine("OK negative origin, overlay and pointer at {0}%", scale*100);
        }

        static void RejectCoordinate(int pixel, int offset, int extent)
        {
            try { Absolute(pixel,offset,extent); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Accepted an unreachable pixel");
        }

        static void PanelExpansion()
        {
            // Adjacent 3840x2160 and 3840x2400 screens at 150% and 250%.
            // Reserve a 48-DIP taskbar and offset the left monitor vertically.
            var primary=new PixelBox(0,0,3840,2160-72);
            var left=new PixelBox(-3840,-240,3840,2400-120);
            foreach(var work in new[]{primary,left}) {
                double scale=work==primary?1.5:2.5;
                int w=(int)(476*scale),h=(int)(320*scale);
                var corner=new PixelBox(work.Right-w-6,work.Bottom-h-6,w,h);
                var grown=Cockpit.ExpandedPanel(work,corner,scale);
                Check(work.Contains(grown) && grown.Left==corner.Left && grown.Top<corner.Top &&
                    grown.Width==w && grown.Height==(int)Math.Ceiling(613*scale) &&
                    grown.Bottom==work.Bottom,"Expansion clipped the bottom controls or changed monitors");
                Check(Cockpit.ExpandedPanel(work,grown,scale)==grown,"Second expansion moved the panel");
                var placed=new PixelBox(work.Left+115,work.Top+70,w,h);
                Check(Cockpit.ExpandedPanel(work,placed,scale).Location==placed.Location,
                    "Expansion moved a panel that already fit");
                var across=new PixelBox(work.Right-w+18,work.Top-8,w,h);
                var fit=Cockpit.ExpandedPanel(work,across,scale);
                Check(fit.Right==work.Right && fit.Top==work.Top && work.Contains(fit),
                    "Expansion failed to respect the side or top work-area inset");
            }
            foreach(double scale in new[]{1,1.25,1.5,2,2.5}) {
                var shortWork=new PixelBox(-2110,43,1800,(int)(510*scale));
                var small=new PixelBox(-2084,shortWork.Bottom-(int)(320*scale),(int)(476*scale),(int)(320*scale));
                var fit=Cockpit.ExpandedPanel(shortWork,small,scale);
                Check(shortWork.Contains(fit) && fit.Height>small.Height &&
                    fit.Height==shortWork.Height-(int)Math.Ceiling(4*scale) && fit.Left==small.Left,
                    "Short work area did not constrain the expanded logical height");
            }
            Console.WriteLine("OK compact expansion on mixed-DPI monitors, taskbar clearance and same-position preference");
        }

        static void VirtualAxis(int origin, int extent)
        {
            for (int i=0; i<extent; i++)
            {
                int code = Absolute(origin+i,origin,extent);
                Check(code>=0 && code<=65535 && ((long)code*extent >> 16)==i,"Absolute move missed a pixel");
            }
            RejectCoordinate(origin-1,origin,extent);
            RejectCoordinate(origin+extent,origin,extent);
        }

        static void Refresh()
        {
            var a=ExampleShot(); var b=ExampleShot();
            Check(Cockpit.SamePreview(a,b),"Unchanged frame refreshed");
            b.Left+=1920;
            Check(!Cockpit.SamePreview(a,b),"Moved window kept old marks");
            b=ExampleShot(); b.Nodes[0].W++;
            Check(!Cockpit.SamePreview(a,b),"Resized control kept old marks");
            b=ExampleShot(); b.Sensitive=true;
            Check(!Cockpit.SamePreview(a,b),"Protected state ignored");
            b=ExampleShot(); a.Jpeg=new byte[] {1,2}; b.Jpeg=new byte[] {1,3};
            Check(!Cockpit.SamePreview(a,b),"Changed image ignored");
        }

        static void Binding()
        {
            var a=ExampleShot(); var b=ExampleShot();
            var step=new Step { Op="set", Id=1, Text="New" };
            a.Surface=b.Surface="same tab";
            var n=a.Nodes[0]; var m=b.Nodes[0];
            n.Editable=m.Editable=true; n.RuntimeKey=m.RuntimeKey="same control";
            n.Value=m.Value="周二十点";
            var context=FollowUp(a,new Step { Op="set", Id=1, Text=n.Value }, new Receipt { Verified=true });
            Check(Local.Parse(b,"改到十一点",context).Text=="周二十一点","Weekday lost in time correction");
            Check(Local.Parse(b,"改到二十九点",context)==null,"Invalid hour accepted");
            Check(Local.Parse(b,"Scroll down THREE steps.",null).Amount==3,"Spoken scroll amount");
            Check(Local.Commands("在标题填入「甲，然后乙」，然后在备注填入丙").Length==2,"Split quoted Chinese");
            Check(Local.Commands("Fill Title with “alpha then beta”").Length==1,"Split quoted English");
            m.RuntimeKey="replaced";
            Check(!Rules.StillBound(a,b,step) && Local.Parse(b,"Change to z",context)==null,"Reused ordinal accepted");
            m.RuntimeKey=n.RuntimeKey;
            b.Surface="new tab";
            Check(!Rules.StillBound(a,b,step) && Local.Parse(b,"改成新值",context)==null,"Tab drift accepted");
            b.Surface=a.Surface;
            n.ValueHash="full A"; m.ValueHash="full B";
            Check(!Rules.StillBound(a,b,step),"Truncated value hid an edit");
        }

        static void SpeechViewBinding()
        {
            var shot=ExampleShot();
            shot.Surface="window / first tab";
            var field=shot.Nodes[0];
            field.Role="field"; field.Editable=true; field.RuntimeKey="title"; field.ValueHash="original";
            var pin=new Node { Id=2, Role="checkbox", RuntimeKey="pin", Enabled=true, Value="Off" };
            var unknown=new Node { Id=3, Role="field", RuntimeKey="unread", Enabled=true, Editable=true };
            shot.Nodes.Add(pin); shot.Nodes.Add(unknown);
            var view=new SpeechView(shot);
            Step set=new Step { Op="set", Id=1 }, append=new Step { Op="append", Id=1 };
            var toggle=new Step { Op="toggle", Id=2 };
            bool changed;
            Check(view.SameWindow(shot) && view.Known(field,out changed) && !changed &&
                view.Unchanged(shot,set) && view.Unchanged(shot,append) && view.Unchanged(shot,toggle),
                "Unchanged speech targets rejected");
            shot.Left+=10;
            Check(!view.SameWindow(shot) && !view.Unchanged(shot,set),"A moved window retained a spoken edit.");
            shot.Left-=10;
            unknown.ValueHash="first readable value";
            Check(!view.Known(unknown,out changed) && !view.Unchanged(shot,new Step { Op="set", Id=3 }),
                "An unreadable target acquired a speech baseline");
            // An identical clipped preview can conceal an edit to the full value.
            field.ValueHash="edited";
            Check(view.Known(field,out changed) && changed && !view.Unchanged(shot,set) &&
                !view.Unchanged(shot,append) && view.Unchanged(shot,toggle),
                "Speech did not distinguish a watched value change from an unrelated edit");
            field.ValueHash="original";
            pin.Value="On";
            Check(view.Known(pin,out changed) && changed && !view.Unchanged(shot,toggle) && view.Unchanged(shot,set),
                "Checkbox changed during speech");
            field.RuntimeKey="replacement";
            Check(!view.Known(field,out changed) && !view.Unchanged(shot,set),"A replaced control inherited a phrase");
            field.RuntimeKey="title"; field.X++;
            Check(!view.Known(field,out changed) && !view.Unchanged(shot,set),"Moved speech target accepted");
            field.X--;
            foreach(var surface in new[] { "window / second tab", "", null }) {
                shot.Surface=surface;
                Check(!view.SameWindow(shot) && !view.Unchanged(shot,set),"Cross-surface speech edit accepted");
            }
            Console.WriteLine("OK speech-onset field, checkbox and tab identity");
        }

        static void SpeechSampleHistory()
        {
            var shot=ExampleShot();
            shot.Surface="tab A";
            var title=shot.Nodes[0];
            title.Role="field"; title.Editable=true; title.RuntimeKey="title"; title.ValueHash="A";
            var pin=new Node { Id=2, Role="checkbox", RuntimeKey="pin", Enabled=true, Value="Off" };
            shot.Nodes.Add(pin);
            var set=new Step { Op="set", Id=1 };
            var toggle=new Step { Op="toggle", Id=2 };
            var first=new SpeechView(shot);
            title.ValueHash="B";
            var second=new SpeechView(shot);
            first.Observe(second);
            title.ValueHash="C";
            bool changed,restored;
            Check(first.Known(title,out changed,out restored) && changed && !restored,
                "Current value C must take precedence over sampled B");
            title.ValueHash="A";
            var third=new SpeechView(shot);
            first.Observe(third); second.Observe(third);
            Check(first.Known(title,out changed,out restored) && changed && restored &&
                !first.Unchanged(shot,set) && first.Unchanged(shot,toggle) &&
                second.Known(title,out changed,out restored) && changed && !restored &&
                third.Unchanged(shot,set),"Change and restoration leaked across phrase baselines or fields");
            pin.Value="On"; third.Observe(new SpeechView(shot)); pin.Value="Off";
            Check(!third.Unchanged(shot,toggle) && third.Unchanged(shot,set),"Restored checkbox accepted");

            var lost=new SpeechView(shot);
            title.RuntimeKey="other"; lost.Observe(new SpeechView(shot)); title.RuntimeKey="title";
            Check(!lost.Known(title,out changed) && !lost.Unchanged(shot,set) && lost.Unchanged(shot,toggle),
                "A temporarily replaced control inherited the old phrase");
            var hidden=new SpeechView(shot);
            title.ValueHash=null; hidden.Observe(new SpeechView(shot)); title.ValueHash="A";
            Check(!hidden.Known(title,out changed),"A temporarily unreadable control regained its baseline");
            var tab=new SpeechView(shot);
            shot.Surface="tab B"; tab.Observe(new SpeechView(shot)); shot.Surface="tab A";
            tab.Observe(new SpeechView(shot));
            Check(!tab.SameWindow(shot) && !tab.Unchanged(shot,set) && !tab.Unchanged(shot,toggle),
                "A temporary tab switch was forgotten");
            Console.WriteLine("OK sampled speech edits, restorations, identity loss and independent phrases");
        }

        static byte[] VisualFrame(bool changed,bool elsewhere)
        {
            using(var bitmap=new System.Drawing.Bitmap(240,180))
            using(var g=System.Drawing.Graphics.FromImage(bitmap))
            using(var data=new System.IO.MemoryStream()) {
                g.Clear(System.Drawing.Color.White);
                g.FillRectangle(changed?System.Drawing.Brushes.Blue:System.Drawing.Brushes.Green,90,60,40,40);
                if(elsewhere)g.FillRectangle(System.Drawing.Brushes.Gray,205,140,25,30);
                bitmap.Save(data,System.Drawing.Imaging.ImageFormat.Jpeg);
                return data.ToArray();
            }
        }
        static void DelayedAnnotation()
        {
            var a=new Shot{ Surface="first", Width=240, Height=180, Jpeg=VisualFrame(false,false) };
            var b=new Shot{ Surface="first", Width=240, Height=180, Jpeg=VisualFrame(false,true) };
            var box=new Step{ Op="highlight", X=60,Y=30,X2=160,Y2=130 };
            Check(SameMark(a,b,box),"Unrelated pixel change hid the visual answer");
            b.Jpeg=VisualFrame(true,false);
            Check(!SameMark(a,b,box),"Replaced object accepted after inference");
            b.Jpeg=a.Jpeg; b.Surface="other";
            Check(!SameMark(a,b,box),"Same pixels on different document accepted");
            b.Surface=a.Surface; b.Sensitive=true;
            Check(!SameMark(a,b,box),"Protected image accepted");
            b.Sensitive=false; b.Jpeg=null;
            Check(!SameMark(a,b,box),"Missing image accepted");
        }

        static void BatchApproval()
        {
            var a=ExampleShot();a.Surface="a";
            var one=a.Nodes[0];one.RuntimeKey="title";one.Editable=true;one.ValueHash="original";
            var two=new Node{Id=2,RuntimeKey="save",Name="Save",Role="button",Enabled=true};
            a.Nodes.Add(two);
            var edit=new Step{Op="set",Id=1,Text="North"};
            var save=new Step{Op="click",Id=2};
            var list=new[]{edit,save};
            var group=LocalSequence.Create(a,list);
            Check(group!=null && !group.Matches(a,0),"Sequence accepted before approval");
            group.Approved=true;
            Check(group.Matches(a,0) && !group.Matches(a,1),"Sequence advanced without read-back");
            two.Name="Delete";
            Check(LocalSequence.Create(a,list)==null,"Restricted button accepted");
            two.Name="Save";two.RuntimeKey=null;
            Check(LocalSequence.Create(a,list)==null,"Unbound button accepted");
            two.RuntimeKey="save";one.ValueClipped=true;
            Check(LocalSequence.Create(a,list)==null,"Clipped value accepted");
            one.ValueClipped=false;
            Check(LocalSequence.Create(a,new[]{edit,edit})==null,"Repeated target accepted");
            Check(LocalSequence.Create(a,new[]{edit,new Step{Op="click",X=1,Y=1}})==null,"Raw input accepted");
            Check(LocalSequence.Create(a,new[]{edit,new Step{Op="keys",Text="ctrl+a"}})==null,"Drive accepted");
            Check(LocalSequence.Create(a,new[]{save,edit})==null,"Unverified intermediate button accepted");
        }

        static void PicturePolicy()
        {
            var shot=ExampleShot();shot.Sensitive=true;shot.Target.Name="msedge";
            var config=new ModelConfig{Provider="compatible",Model="airpilot-vision",SendImage=true,
                Endpoint="http://127.0.0.1:18335/v1"};
            Check(Cockpit.PictureMode(shot,config,"圈出三角形","guide"),"Local picture request not recognized");
            foreach(string mode in new[]{"background","drive"})
                Check(!Cockpit.PictureMode(shot,config,"Circle the triangle",mode),"An action requested a picture");
            Check(!Cockpit.PictureMode(shot,config,"Click the triangle","preview"),"A click requested a picture");
            config.SendImage=false;
            Check(!Cockpit.PictureMode(shot,config,"Circle the triangle","guide"),"Image opt-out ignored");
            config.SendImage=true;config.Endpoint="https://example.org/v1";
            Check(!Cockpit.PictureMode(shot,config,"Circle the triangle","preview"),"Remote picture approval");
            using(var bitmap=new System.Drawing.Bitmap(200,120))
            using(var draw=System.Drawing.Graphics.FromImage(bitmap)) {
                draw.Clear(System.Drawing.Color.Black);
                Check(!HasDetail(bitmap),"Blank crop accepted");
                draw.FillRectangle(System.Drawing.Brushes.Blue,70,35,50,50);
                Check(HasDetail(bitmap),"Visible crop discarded");
            }
        }

        [STAThread]
        static void CheckChoiceAnswers()
        {
            var list=new ControlChoices {Ids=new[]{9,3},Horizontal=true};
            int rank;
            foreach(var s in new[]{"选第二个。","第2项","选右侧那个","右边的","Choose the second one.","The right one","Option two","Number 2"}) {
                Check(ControlChoices.Parse(s,list,out rank) && rank==2,"Unmatched displayed rank: "+s);
                Check(ControlChoices.Parse(s,null,out rank) && rank==0,"Orphaned selection: "+s);
            }
            foreach(var s in new[]{"选上面的","选右干那个。","选第三个","选第二个然后点击保存","第0个","Top one","Choose the right one then click Save",
                "Choose the second one or the first","Choose the second one instead","Option three","Option 9",
                "The right one, not the left","Second one or first","Option two, not one","右边那个，别点",
                "Option two then "+new string('x',130)})
                Check(ControlChoices.Parse(s,list,out rank) && rank==0,"Unsafe choice: "+s);
            list.Vertical=true;list.Horizontal=false;
            Check(ControlChoices.Parse("选上面的",list,out rank) && rank==1 &&
                ControlChoices.Parse("The right one",list,out rank) && rank==0,"Wrong orientation");
            list.Ids=new[]{1,2,3};
            Check(ControlChoices.Parse("Bottom one",list,out rank) && rank==0,"Ambiguous direction");
            list.CopyQuestion=true;
            Check(ControlChoices.Parse("Choose the second one",list,out rank) && rank==0,"Copy picker accepted rank");
            var shot=ExampleShot();shot.Surface="same";var view=new SpeechView(shot);
            string stamp=ChoiceStamp(shot);shot.Nodes[0].Name="Replacement";
            view.Observe(new SpeechView(shot));shot.Nodes[0].Name="Title";
            Check(ChoiceStamp(shot)==stamp && !view.SameChoices(stamp),"Transient replacement was forgotten");
            Console.WriteLine("OK bilingual ranks, position, orphaned answers, multiple actions and transient choice changes");
        }

        static void DictationRoutes()
        {
            bool isolated=Preferences.Isolated;
            try {
                using(var voice=new VoiceInput(delegate { throw new Exception("Unexpected capture"); })) {
                    var single=Program.StartupPreferences(new[]{"--offline","--sense","--zh"});
                    Check(Cockpit.DictationPreviewFor(single,voice) && voice.HintEndpoint==null &&
                        voice.Endpoint==Preferences.LocalVoiceUrl && voice.Model=="sensevoice","Single SenseVoice launcher");
                    var edited=single.SettingsDraft();
                    edited.SetSpeechService(Preferences.LocalVoiceUrl,"whisper-1","",false);
                    edited.SetSpeechService(Preferences.LocalVoiceUrl,"sensevoice","",false);
                    Check(!Cockpit.DictationPreviewFor(edited,voice) && voice.WhisperPartials && single.SingleSense,
                        "Changing the model granted a launcher route or changed the original settings");
                    var both=Program.StartupPreferences(new[]{"--speech-only","--bilingual","--zh"});
                    Check(Cockpit.DictationPreviewFor(both,voice) && voice.Endpoint==Preferences.MixedVoiceUrl &&
                        voice.HintEndpoint==null,"Bilingual Chinese previews");
                    both.SelectLocalVoice(false);
                    Check(Cockpit.DictationPreviewFor(both,voice) && voice.HintEndpoint==Preferences.MixedVoiceUrl &&
                        !Cockpit.DictationPreviewFor(both,voice,false) && voice.HintEndpoint==null,"Bilingual English hint lifetime");
                    both.SetSpeechService("http://127.0.0.1:7777","sensevoice","",false);
                    Check(!Cockpit.DictationPreviewFor(both,voice) && !voice.WhisperPartials,"Custom recognizer inherited previews");
                    both.SetSpeechService(Preferences.MixedVoiceUrl,"sensevoice","",false);
                    Check(!Cockpit.DictationPreviewFor(both,voice),"Restoring an address restored a launch grant");
                    Preferences.Isolated=false;
                    Check(!Cockpit.DictationPreviewFor(single,voice) && !voice.WhisperPartials,"Non-isolated launcher route");
                }
            } finally { Preferences.Isolated=isolated; }
            Console.WriteLine("OK isolated dictation launchers and recognizer changes");
        }

        static void Main()
        {
            foreach (double scale in new[] {1,1.25,1.5,2,2.5}) Projection(scale);
            PanelExpansion();
            Refresh();
            Binding();
            SpeechViewBinding();
            SpeechSampleHistory();
            DictationRoutes();
            CheckChoiceAnswers();
            FieldWake.VerifyWait();
            DelayedAnnotation();
            BatchApproval();
            PicturePolicy();
            VirtualAxis(-1920,5760);
            VirtualAxis(-1080,3480);
            VirtualAxis(-32768,65536);
            RejectCoordinate(0,0,0);
            RejectCoordinate(0,0,65537);
            var path=DragPath(new PointPx(-193,-109),new PointPx(178,121)).ToArray();
            Check(path.Length==20 && path.Last().X==178 && path.Last().Y==121 &&
                path.Any(p=>p.X<0) && path.Any(p=>p.X>=0),"Drag across the origin missed its route");
            bool canceled=false;
            try { Send(new CancellationToken(true)); } // Empty batch, even if the guard regresses.
            catch (OperationCanceledException) { canceled=true; }
            Check(canceled,"Canceled input passed the final dispatch guard");
            Console.WriteLine("PASS geometry, preview refresh and dispatch cancellation");
        }
    }
}
