using System;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    // Simulated audio, dispatcher and worker callbacks. A successful Claim
    // increments a test counter only. This assembly contains no input code.
    static class ScrollMotionTests
    {
        static int checks,failures;
        static void Check(bool ok,string reason)
        {
            checks++;
            if(!ok) { failures++;Console.WriteLine("FAIL "+reason); }
        }
        static int Plan(ScrollMotion m,int direction)
        {
            int actual;
            int ticket=m.Plan(out actual);
            Check(actual==direction && m.Direction==direction,"expected direction "+direction+", got "+actual);
            return ticket;
        }
        static void Idle(ScrollMotion m,string reason)
        {
            int direction;
            int ticket=m.Plan(out direction);
            Check(direction==0 && m.Direction==0 && !m.Claim(ticket),reason);
        }
        static void Final(ScrollMotion m,int id,string word,bool single=false)
        {
            m.Freeze(id);
            Check(m.Hearing(id) && m.Direction==0,"onset failed to halt prior motion");
            Check(m.Listen(id,word,true,single) && !m.Hearing(id),"final failed to close utterance");
        }
        static ScrollMotion Pair(string word="down")
        {
            var m=new ScrollMotion();
            m.Freeze(1);
            m.Listen(1,word,false);
            m.Listen(1,word,false);
            return m;
        }
        static void Epochs()
        {
            var m=new ScrollMotion();
            Idle(m,"initially running");
            Check(m.Speed==1 && m.Interval==760,"unexpected default pace");
            m.Freeze(0);m.Freeze(-1);
            Check(!m.Hearing(-1) && !m.Hearing(0) && !m.Listen(0,"down",true),"invalid onset accepted");
            Final(m,1,"resume");
            Idle(m,"resume invented a direction");
            Final(m,2,"down");
            int first=Plan(m,1);
            Check(m.Claim(first) && m.Direction==1,"continuous direction ended after one step");
            m.Freeze(2);m.Freeze(1);
            Check(!m.Hearing(2) && !m.Listen(2,"up",true) && !m.Listen(1,"pause",false) &&
                m.Direction==1,"stale onset or duplicate final changed motion");
            m.Freeze(4);
            Check(!m.Claim(first) && m.Hearing(4) && !m.Hearing(2),"queue survived a new onset");
            foreach(string word in new[]{"down","up","faster","slower","pause","resume","stop",null}) {
                Check(!m.Listen(3,word,true) && !m.Listen(2,word,false) && !m.Listen(5,word,true),
                    "stale or future callback accepted");
            }
            Idle(m,"old callback restarted motion");
            m.Freeze(4);
            Check(m.Listen(4,"up",true) && m.Direction==-1,"stale stop killed the new utterance");
            int latest=Plan(m,-1);
            Check(!m.Claim(int.MinValue) && !m.Claim(int.MaxValue),"unknown version was claimable");
            Check(!m.Boundary(first),"reported the previous direction's edge");
            Check(!m.Claim(first) && m.Claim(latest),"old boundary or ticket impacted the active direction");
            Check(m.Boundary(latest) && !m.Boundary(latest),"missing or duplicate boundary report");
            Idle(m,"current boundary did not stop motion");
            Check(!m.Claim(latest) && !m.Listen(4,"down",true),"old motion resumed at boundary");
            Final(m,5,"down");
            Check(m.Claim(Plan(m,1)),"new direction after boundary was lost");
            Final(m,6,null);
            Idle(m,"unrecognized final resumed motion");
            Final(m,7,"scroll down");
            Idle(m,"raw wording was interpreted as an approved direction");
            m.Freeze(int.MaxValue);m.Freeze(8);
            Check(m.Hearing(int.MaxValue) && !m.Hearing(8),"utterance comparisons overflowed");
        }
        static void DelayedBoundary()
        {
            // The first confirmed direction points away from the new edge.
            // An intervening trial that reaches it must retire that direction,
            // whichever arrives first, the readback or the transcript.
            foreach(string word in new[]{"up","down"})foreach(bool early in new[]{false,true}) {
                var m=new ScrollMotion();
                string previous=word=="up"?"down":"up";
                Final(m,1,previous);
                Check(m.Claim(Plan(m,previous=="down"?1:-1)),"initial step not issued");
                m.Freeze(2);
                m.Listen(2,word,false);m.Listen(2,word,false);
                int ticket=Plan(m,word=="down"?1:-1);
                Check(m.Claim(ticket),"reverse trial not issued");
                if(early)m.Listen(2,word,true);
                Check(m.Boundary(ticket),"edge lost during reversal");
                if(!early)m.Listen(2,word,true);
                Final(m,3,"resume");
                Idle(m,"resume moved after reaching the edge");
                Final(m,4,previous);
                Check(m.Claim(Plan(m,previous=="down"?1:-1)),"explicit direction failed after edge");
            }
            // The native worker may finish an already claimed partial after
            // the dispatcher has processed another token from the same utterance.
            foreach(string word in new[]{"up","down"})foreach(bool interim in new[]{false,true}) {
                var m=Pair(word);
                int ticket=Plan(m,word=="down"?1:-1);
                Check(m.Claim(ticket),"missing step before delayed boundary");
                if(interim)m.Listen(1,null,false);
                else m.Listen(1,word,true);
                Check(m.Boundary(ticket) && !m.Boundary(ticket),"delayed trial boundary was lost or repeated");
                if(interim)m.Listen(1,word,true);
                Idle(m,"delayed boundary lost to "+(interim?"intermediate hypothesis":"final")+" "+word);
                Final(m,2,word);
                int next=Plan(m,word=="down"?1:-1);
                Check(!m.Boundary(ticket),"obsolete boundary replaced the new state");
                Check(m.Claim(next),"old boundary canceled a new utterance with the same direction");
            }
            var state=Pair();
            int v=Plan(state,1);
            state.Claim(v);
            state.Freeze(2);
            Check(!state.Boundary(v),"old boundary reported after a new onset");
            Check(!state.Listen(1,null,true),"late rejection changed the current utterance");
            Check(state.Hearing(2) && state.Listen(2,"up",true) && state.Direction==-1,
                "previous phrase boundary closed the new speech window");
            foreach(bool final in new[]{false,true}) {
                state=Pair();
                v=Plan(state,1);
                Check(state.Claim(v),"missing step before pause");
                state.Listen(1,"pause",final);
                Check(!state.Boundary(v),"late edge replaced a more recent pause");
            }
            state=Pair();
            v=Plan(state,1);
            Check(state.Claim(v),"missing step near the bottom");
            state.Listen(1,"down",true,true);
            Check(state.Boundary(v) && !state.Boundary(v),"single-step edge was lost or repeated");
        }
        static void Partials()
        {
            var m=new ScrollMotion();
            m.Freeze(1);
            foreach(var fragment in new[]{"down",null,"down","up","faster","slower","resume","up"}) {
                Check(m.Listen(1,fragment,false),"current partial rejected");
                Idle(m,"nonconsecutive partials moved");
            }
            Check(m.Speed==1,"partial speed changed pace");
            m.Listen(1,"up",false);
            int provisional=Plan(m,-1);
            Check(m.Claim(provisional) && !m.Claim(provisional),"provisional ticket has more than one use");
            Check(!m.ContinuingTrial,"provisional step allowed another without a final");
            Check(m.PausedAt(provisional),"missing pending confirmation");
            for(int i=0;i<12;i++) {
                m.Listen(1,"up",false);
                Idle(m,"repeated hypothesis issued another step");
            }
            m.Listen(1,"up",true);
            Check(m.Direction==-1 && !m.Claim(provisional),"continuous final reused its provisional ticket");
            Check(m.ContinuingTrial,"final lost an already issued provisional step");
            Check(!m.PausedAt(provisional),"late provisional reply could replace a newer status");
            int final=Plan(m,-1);
            m.Freeze(2);
            Check(!m.Claim(final),"queued continuous step survived new speech");
            m.Listen(2,"down",false);
            m.Freeze(3);
            m.Listen(3,"down",false);
            Idle(m,"two different utterances supplied one partial each");
            m.Listen(3,"down",false);
            Idle(m,"a delayed final did not block the second direction");
            Check(!m.Listen(2,"up",true),"superseded direction changed the new utterance");
            m.Listen(3,"down",false);
            Idle(m,"a vote from before an older final was retained");
            m.Listen(3,"down",false);
            int tentative=Plan(m,1);
            m.Freeze(4);
            Check(!m.Claim(tentative) && !m.Listen(3,"down",true),"superseded provisional motion survived");
            m.Listen(4,"faster",true);
            Idle(m,"overlap inherited an unconfirmed direction");
        }
        static void PendingFinals()
        {
            // While Whisper is decoding a possible Stop, an independent
            // recognizer can already have heard the next complete direction.
            foreach(string early in new[]{"open","pause","edge"})foreach(bool stop in new[]{false,true}) {
                var m=new ScrollMotion();
                m.Freeze(9); // no assumed earlier onsets
                if(early=="pause")m.Listen(9,"pause",false);
                if(early=="edge") {
                    m.Listen(9,"up",false);m.Listen(9,"up",false);
                    Check(m.Boundary(Plan(m,-1)),"could not close tentative motion at top");
                }
                m.Freeze(10);
                for(int i=0;i<3;i++) {
                    m.Listen(10,"down",false);
                    Idle(m,"new hint passed pending "+early+" final");
                }
                Check(!m.TryStop(9,false),"an old hypothesis ended listening");
                if(stop) {
                    Check(m.TryStop(9,true) && !m.TryStop(9,true),"delayed Stop did not end exactly once");
                    Check(!m.Listen(10,"down",true),"new final revived a stopped recording");
                    Idle(m,"motion survived a late Stop");
                } else {
                    Check(!m.Listen(9,null,true),"a late miss changed the latest command");
                    m.Listen(10,"down",false);
                    Idle(m,"one fresh fragment was sufficient after a late miss");
                    m.Listen(10,"down",false);
                    Check(m.Claim(Plan(m,1)),"two fresh fragments did not move after a late miss");
                    m.Listen(10,"down",true,true);
                    Idle(m,"a one-shot repeated after a late miss");
                }
            }
            var chain=new ScrollMotion();
            chain.Freeze(1);chain.Freeze(2);chain.Freeze(3);
            chain.Listen(2,"up",true);chain.Listen(2,"up",true);
            chain.Listen(4,null,true);
            chain.Listen(3,"down",false);chain.Listen(3,"down",false);
            Idle(chain,"duplicate or future results consumed an older open phrase");
            chain.Listen(3,"down",true);
            Idle(chain,"an out-of-order final ran before an older phrase");
            chain.Listen(1,"up",true);
            Idle(chain,"settling an old phrase replayed a discarded command");
            Final(chain,4,"resume");
            Idle(chain,"a discarded final became the resume direction");
            Final(chain,5,"up");
            Check(chain.Claim(Plan(chain,-1)),"a fresh final stayed blocked");
            chain.Freeze(6);chain.Freeze(7);
            chain.Listen(7,"faster",true);
            Check(chain.Speed==1 && chain.TryStop(6,true),"an early speed final bypassed a pending Stop");
            Idle(chain,"a speed adjustment crossed a delayed Stop");
        }
        static void Revisions()
        {
            foreach(bool issued in new[]{false,true}) {
                var m=Pair();
                int provisional=Plan(m,1);
                if(issued)Check(m.Claim(provisional),"first step missing");
                m.Listen(1,null,false);
                Check(!m.Claim(provisional),"uncertain tail did not invalidate the queue");
                for(int i=0;i<3;i++)m.Listen(1,"down",false);
                Idle(m,"a partial restarted motion after an uncertain tail");
                m.Listen(1,"down",true);
                Check(m.Claim(Plan(m,1)),"an unambiguous matching final could not continue");
                m=Pair();
                int pending=Plan(m,1);
                if(issued)m.Claim(pending);
                m.Listen(1,null,true);
                Idle(m,"unrecognized final allowed a partial step");
                Check(!m.Claim(pending),"stale provisional ticket remained valid");
                foreach(string word in new[]{"down","up","resume","faster","slower",null}) {
                    m=Pair();
                    int v=Plan(m,1);
                    if(issued)m.Claim(v);
                    m.Boundary(v);
                    m.Listen(1,"down",false);
                    m.Listen(1,"down",false);
                    m.Listen(1,word,true);
                    Idle(m,"boundary reopened by same phrase final "+word+" after claim "+issued);
                    Check(!m.Claim(v),"ticket still valid past boundary");
                }
            }
            foreach(string word in new[]{"up",null,"resume","faster","slower"}) {
                var m=Pair();
                m.Claim(Plan(m,1));
                m.Listen(1,"up",false);
                m.Listen(1,"up",false);
                Idle(m,"partial reversed a dispatched step");
                m.Listen(1,word,true);
                Idle(m,"different final automatically compensated for provisional step");
            }
            var opposite=Pair();
            opposite.Claim(Plan(opposite,1));
            opposite.Listen(1,"up",true);
            Idle(opposite,"opposite final undid a dispatched partial");
        }
        static void PauseAndSpeed()
        {
            foreach(bool provisional in new[]{false,true})foreach(bool issued in new[]{false,true}) {
                if(issued && !provisional)continue;
                foreach(string final in new[]{"resume","faster","slower","up","down",null}) {
                    var state=new ScrollMotion();
                    Final(state,1,"up");
                    state.Freeze(2);
                    if(provisional) {
                        state.Listen(2,"down",false);state.Listen(2,"down",false);
                        if(issued)state.Claim(Plan(state,1));
                    }
                    state.Listen(2,"pause",false);
                    state.Listen(2,"down",false);state.Listen(2,"down",false);
                    Idle(state,"pause was overridden by partials");
                    state.Listen(2,final,true);
                    Idle(state,"explicit pause overridden by same phrase final "+final+
                        " provisional="+provisional+" issued="+issued);
                    Final(state,3,"down");
                    Check(state.Direction==1,"a new affirmative phrase after pause was lost");
                }
            }
            var m=new ScrollMotion();
            Final(m,1,"down");Final(m,2,"faster");
            Check(m.Speed==2 && m.Interval==360 && m.Direction==1,"accelerating lost confirmed direction");
            Final(m,3,"faster");
            Check(m.Speed==2 && m.Interval==360,"exceeded top speed");
            Final(m,4,"pause");Final(m,5,"slower");
            Check(m.Speed==1 && m.Interval==760 && m.Direction==0,"speed resumed paused motion");
            Final(m,6,"slower");Final(m,7,"slower");
            Check(m.Speed==0 && m.Interval==1400 && m.Direction==0,"slow floor or paused direction changed");
            Final(m,8,"resume");
            Check(m.Speed==0 && m.Direction==1,"resume did not use the last confirmed direction");
            Final(m,9,"up");Final(m,10,"faster");
            Check(m.Direction==-1 && m.Speed==1 && m.Interval==760,"speed reversed upward movement");
            Final(m,11,"down",true);Final(m,12,"faster");
            Idle(m,"pace turned an unissued single step into continuous motion");
            m=Pair();
            m.Listen(1,"pause",false);
            m.Listen(1,"pause",true);
            Final(m,2,"resume");
            Idle(m,"resume invented a direction from an unconfirmed partial");
            Final(m,3,"up");m.Freeze(4);
            m.Listen(4,"down",false);m.Listen(4,"down",false);m.Listen(4,"pause",false);
            m.Listen(4,null,true);
            Final(m,5,"resume");
            Check(m.Direction==-1,"resume used the provisional direction instead of the confirmed one");
        }
        static void EarlyChecks()
        {
            foreach(int sign in new[]{-1,1}) {
                string word=sign<0?"up":"down";
                foreach(string change in new[]{"match","other","unknown","pause","stop","onset","final","ended","early"}) {
                    var m=new ScrollMotion();
                    m.Freeze(1);
                    m.Listen(1,word,false);
                    int dir,version=m.Plan(out dir);
                    Check(dir==0 && m.Prepare(version,ref dir) && dir==sign,"first direction not prepared");
                    int other=0;
                    Check(!m.Prepare(version,ref other) && other==0,"repeated inspection of one hypothesis");
                    Idle(m,"one vote allowed a normal step");
                    if(change=="early") {
                        Check(!m.ClaimPrepared(ref version,dir),"one hint authorized a prepared step");
                        m.Listen(1,word,false);
                        Check(m.Claim(Plan(m,sign)),"an early inspection consumed the later confirmed step");
                        continue;
                    }
                    if(change=="other" || change=="unknown") {
                        m.Listen(1,change=="unknown"?null:sign>0?"up":"down",false);
                        m.Listen(1,word,false);m.Listen(1,word,false);
                    } else if(change=="onset") {
                        m.Freeze(2);m.Listen(1,null,true);
                        m.Listen(2,word,false);m.Listen(2,word,false);
                    } else if(change=="final")m.Listen(1,word,true);
                    else {
                        m.Listen(1,word,false);
                        if(change=="ended")m.End();
                        else if(change!="match")m.Listen(1,change,false);
                    }
                    if(change=="match") {
                        Check(m.ClaimPrepared(ref version,dir),"matching prefix and confirmation failed");
                        Check(!m.Claim(version) && !m.ClaimPrepared(ref version,dir),"duplicate inspection claim");
                        m.Listen(1,word,true);
                        Check(m.Boundary(version),"lost actual move version after confirmation");
                    } else {
                        Check(!m.ClaimPrepared(ref version,dir),"stale prepared step after "+change);
                    }
                }
            }
        }
        static void SingleSteps()
        {
            foreach(string dir in new[]{"down","up"})foreach(bool issued in new[]{false,true}) {
                var m=Pair(dir);
                int sign=dir=="down"?1:-1;
                int v=Plan(m,sign);
                if(issued)Check(m.Claim(v),"early single step was lost");
                m.Listen(1,dir,true,true);
                Check(!m.Claim(v),"stale single ticket accepted after final");
                if(!issued)Check(m.Claim(Plan(m,sign)),"single final never issued a step");
                Idle(m,"single final replayed a step");
                Check(!m.Listen(1,dir,true,true),"duplicate single final accepted");
                Final(m,2,"slower");
                Idle(m,"pace extended a completed one-shot");
                Final(m,3,dir,true);
                Check(m.Claim(Plan(m,sign)),"single final without partial not claimable");
                Idle(m,"single final without partial repeated");
            }
            foreach(string phrase in new[]{"Scroll down the page a little more.","向上滚动列表一点点。"}) {
                var m=new ScrollMotion();
                m.Freeze(1);
                string first=phrase.StartsWith("Scroll")?"Scroll down":"向上滚动";
                int steps=0;
                foreach(string part in new[]{first,phrase,phrase,phrase}) {
                    m.Listen(1,ScrollSpeech.Control(part,true),false);
                    int direction;
                    if(m.Claim(m.Plan(out direction)))steps++;
                }
                m.Listen(1,ScrollSpeech.Control(phrase,false),true,ScrollSpeech.SingleStep(phrase));
                int last;
                if(m.Claim(m.Plan(out last)))steps++;
                Check(steps==1 && m.Direction==0,"natural one-shot repeated "+phrase);
            }
        }
        static void Termination()
        {
            for(int mode=0;mode<3;mode++) {
                var m=Pair();
                int v=Plan(m,1);
                if(mode==0)m.End();
                else Check(m.Listen(1,"stop",mode==1),"stop not accepted");
                m.End();Check(!m.Boundary(v),"ended motion accepted an edge");m.Freeze(99);
                Check(!m.Hearing(1) && !m.Hearing(99) && !m.Claim(v) &&
                    !m.Listen(1,"down",true) && !m.Listen(99,"resume",true),"ended session was revived");
                Idle(m,"ended session moved");
            }
        }
        // Synchronize starts; assert only outcomes that hold for all possible
        // lock orders. A lost race never changes which phrase owns the session.
        static void Race(int count,Action<int> act)
        {
            using(var ready=new CountdownEvent(count))
            using(var go=new ManualResetEventSlim(false)) {
                var workers=new Task[count];
                for(int n=0;n<count;n++) {
                    int index=n;
                    workers[n]=Task.Factory.StartNew(()=>{
                        ready.Signal();
                        if(!go.Wait(6000))throw new TimeoutException("worker start");
                        act(index);
                    },CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
                }
                bool complete=ready.Wait(5000);
                go.Set();
                if(!Task.WaitAll(workers,8000) || !complete)throw new TimeoutException("motion race");
            }
        }
        static void Concurrency()
        {
            var m=Pair();
            int count=0,ticket=Plan(m,1);
            Race(8,i=>{ if(m.Claim(ticket))Interlocked.Increment(ref count); });
            Check(count==1,"multiple workers claimed one provisional step");
            m=new ScrollMotion();
            Race(8,i=>m.Freeze(i+1));
            Check(m.Hearing(8) && !m.Hearing(7),"concurrent older onset won");
            Race(7,i=>m.Listen(i+1,"down",true));
            Check(m.Listen(8,"up",true) && m.Direction==-1,"an older direction won");
            m=new ScrollMotion();
            m.Freeze(1);m.Freeze(2);
            m.Listen(2,"down",false);
            count=0;
            Race(4,i=>{
                if(i==0)m.TryStop(1,true);
                else {
                    m.Listen(2,"down",i==3);
                    int d;
                    if(m.Claim(m.Plan(out d)))Interlocked.Increment(ref count);
                }
            });
            Check(count==0 && !m.Current(2),"a fragment or final raced past an earlier Stop");
            for(int round=0;round<12;round++) {
                m=Pair();
                ticket=Plan(m,1);count=0;
                Race(3,i=>{
                    if(i==0)m.Listen(1,"down",true,true);
                    else if(m.Claim(ticket))Interlocked.Increment(ref count);
                });
                int direction;
                if(m.Claim(m.Plan(out direction)))count++;
                Check(count==1 && m.Direction==0,"final racing a worker lost or duplicated one step");
            }
            m=Pair();
            ticket=Plan(m,1);
            Check(m.Claim(ticket),"worker failed to start delayed step");
            Race(2,i=>{ if(i==0)m.Boundary(ticket);else m.Listen(1,"down",true); });
            Idle(m,"same-utterance final raced past boundary");
            m=Pair();
            ticket=Plan(m,1);
            Race(6,i=>{if(i==0)m.Freeze(2);else m.Listen(1,"down",true);});
            Check(m.Hearing(2) && m.Direction==0 && !m.Claim(ticket),"new onset lost to a stale final");
            Race(8,i=>{
                if(i==0)m.End();
                else {m.Freeze(2+i);m.Listen(2+i,"up",true);}
            });
            m.Freeze(100);
            Check(!m.Hearing(100) && !m.Listen(100,"down",true),"concurrent End did not seal the session");
            Idle(m,"concurrent shutdown left motion active");
        }
        static void OpeningChecks()
        {
            foreach(var text in new[]{"Scroll.","Please, scroll.","Please scroll","请向上。","往下","请 帮 我 向 下！"})
                Check(ScrollSpeech.Opening(text) && ScrollSpeech.Control(text,true)==null,"A prefix counted as a vote: "+text);
            foreach(var text in new[]{"No, scroll","Don't scroll","向上滚","不要向下","please","up","Scroll down","Scroll\n",""})
                Check(!ScrollSpeech.Opening(text),"Unexpected opening fragment: "+text);
            foreach(var name in new[]{"up","down"}) {
                int expected=name=="up"?-1:1;
                var motion=new ScrollMotion();
                motion.Freeze(1);
                motion.Listen(1,null,false);
                int start=Plan(motion,0);
                Check(motion.CanInspect(start) && motion.InspectedPair(ref start)==0 && !motion.Claim(start),
                    "A bare verb moved the page.");
                motion.Listen(1,name,false);
                Check(motion.InspectedPair(ref start)==null && !motion.CanInspect(start),
                    "An incomplete pair reused the opening inspection.");
                motion.Listen(1,name,false);
                Check(motion.InspectedPair(ref start)==expected && motion.Claim(start) &&
                    !motion.Claim(start) && motion.InspectedPair(ref start)==0,
                    "Expected one opening step after two complete directions.");
                var edge=new ScrollMotion();
                edge.Freeze(1);
                int idle=Plan(edge,0);
                edge.Listen(1,name,false);edge.Listen(1,name,false);
                Check(edge.InspectedPair(ref idle)==expected && edge.Boundary(idle),
                    "A confirmed direction at the edge kept the opening pair active.");
                edge.Listen(1,name=="up"?"down":"up",true);
                Idle(edge,"A conflicting final restarted the completed edge trial.");
                foreach(string interruption in new[]{"onset","reversal","unknown","pause","stop","final","end"}) {
                    var m=new ScrollMotion();
                    m.Freeze(1);m.Listen(1,null,false);
                    int ticket=Plan(m,0);
                    m.Listen(1,name,false);
                    Check(m.InspectedPair(ref ticket)==null && m.InspectedPair(ref ticket)==null &&
                        !m.Claim(ticket) && m.Direction==0,"Repeated inspections became a direction vote.");
                    if(interruption=="onset")m.Freeze(2);
                    else if(interruption=="reversal")m.Listen(1,name=="up"?"down":"up",false);
                    else if(interruption=="unknown")m.Listen(1,null,false);
                    else if(interruption=="end")m.End();
                    else if(interruption=="final")m.Listen(1,name,true);
                    else m.Listen(1,interruption,false);
                    m.Listen(1,name,false);m.Listen(1,name,false);
                    Check(m.InspectedPair(ref ticket)==0 && !m.Claim(ticket),"Stale inspection after "+interruption);
                }
                var race=new ScrollMotion();
                race.Freeze(1);
                int read=Plan(race,0);
                race.Listen(1,name,false);race.Listen(1,name,false);
                Check(race.InspectedPair(ref read)==expected,"Missing raced pair.");
                race.Freeze(2);
                Check(!race.Claim(read) && !race.CanInspect(Plan(race,0)),
                    "An onset overtook the final authorization check.");
            }
        }
        static void VoicedEvidence()
        {
            var m=new ScrollMotion();
            m.Freeze(1);
            m.Listen(1,"up",false,voiced:16000);
            m.Listen(1,"up",false,voiced:16000);
            m.Listen(1,"up",false,voiced:14400);
            Idle(m,"A quiet or stale snapshot confirmed a direction");
            m.Listen(1,"up",false,voiced:16800);
            int prior=Plan(m,-1);
            m.Listen(1,"down",false,voiced:16800);
            Check(!m.Claim(prior),"A conflict on the same voiced frame failed to revoke a pair");
            m.Freeze(2);
            m.Listen(1,null,true);
            m.Listen(2,"up",false,voiced:8000);
            m.Listen(2,null,false,voiced:8000);
            m.Listen(2,"up",false,voiced:8000);
            m.Listen(2,"up",false,voiced:8800);
            Idle(m,"Same audio restarted voting after a gap");
            m.Listen(2,"up",false,voiced:9600);
            prior=Plan(m,-1);
            m.Listen(2,"pause",false,voiced:9600);
            Check(!m.Claim(prior),"Pause on unchanged audio failed to revoke motion");
        }

        static int Main()
        {
            VoicedEvidence();
            OpeningChecks();
            Epochs();Partials();PendingFinals();Revisions();DelayedBoundary();PauseAndSpeed();EarlyChecks();SingleSteps();Termination();Concurrency();
            var motion=new ScrollMotion();
            motion.Freeze(1);
            Check(motion.Listen(1,"up",true,false,-1) && motion.Speed==0 && motion.Direction==-1,
                "Slow direction did not update both settings.");
            motion.Freeze(2);
            Check(motion.Listen(2,"down",true,false,1) && motion.Speed==2 && motion.Direction==1,
                "Fast direction did not update both settings.");
            motion.Freeze(3);
            Check(motion.Listen(3,"pause",false) && motion.Current(3) && !motion.Current(2) && !motion.Hearing(3),
                "A stop should still close the latest paused utterance.");
            motion.End();
            Check(!motion.Current(3),"An ended session was still current.");
            motion=Pair();
            motion.Listen(1,"down",true);
            motion.Freeze(2);
            motion.Listen(2,"down",true);
            int pending=Plan(motion,1);
            Check(!motion.TryStop(0,true) && !motion.TryStop(3,true) && !motion.TryStop(1,false),
                "Invalid, future or stale tentative word stopped the session.");
            Check(motion.TryStop(1,true) && !motion.Claim(pending) && !motion.TryStop(2,true),
                "A delayed final stop must revoke the entire recording exactly once.");
            motion.Freeze(3);
            Idle(motion,"A new onset revived an ended recording.");
            motion=Pair();
            Check(motion.TryStop(1,false) && !motion.Current(1),"Current interim stop ignored.");
            Console.WriteLine("{0} scroll motion and concurrency checks, {1} failures",checks,failures);
            return failures==0?0:1;
        }
    }
}
