using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AirPilot
{
    // One native model per enabled session. Only this process's redirected
    // pipes carry PCM and UTF-8 results. No HTTP, filenames for audio, or
    // connection to a recognizer discovered elsewhere on this computer.
    internal sealed class PortableSpeech : IDisposable
    {
        internal const string WorkerArgument="--speech-worker";
        const int Ready=0x41505332,MaxAudio=16000*2*60;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        readonly Process child;
        readonly BinaryReader replies;
        readonly BinaryWriter requests;
        readonly SemaphoreSlim serial=new SemaphoreSlim(1,1);
        int disposed,broken;
        internal bool Available
        {
            get {
                if(Volatile.Read(ref disposed)!=0 || Volatile.Read(ref broken)!=0)return false;
                try { return !child.HasExited; }
                catch(InvalidOperationException) { return false; }
                catch(System.ComponentModel.Win32Exception) { return false; }
            }
        }

        internal void NotifyOnExit(Action notify)
        {
            child.Exited+=delegate { if(Volatile.Read(ref disposed)==0)notify(); };
            child.EnableRaisingEvents=true;
        }
        internal int ProcessId { get; private set; }

        static byte[] Read(BinaryReader reader,int size,int limit)
        {
            if(size<0 || size>limit)throw new InvalidDataException();
            var data=reader.ReadBytes(size);
            if(data.Length!=size)throw new EndOfStreamException();
            return data;
        }

        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int id);
        [DllImport("kernel32.dll")] static extern uint GetFileType(IntPtr file);

        // On .NET Framework Process.Start flushes the StandardInput text
        // wrapper before exposing its BaseStream. A UTF-8 parent console can
        // therefore precede the binary header with one encoding preamble.
        // Consume it only here, never inside a length or PCM payload.
        internal static bool ReadGreeting(BinaryReader input)
        {
            byte first=input.ReadByte();
            if(first==0xef) {
                if(input.ReadByte()!=0xbb || input.ReadByte()!=0xbf)return false;
                first=input.ReadByte();
            }
            return first==(Ready&255) && input.ReadByte()==((Ready>>8)&255) &&
                input.ReadUInt16()==(Ready>>16);
        }

        internal static int RunWorker()
        {
            // This entry point runs before the window, settings or input
            // hooks exist. Do not treat files or a console as a live parent.
            if(GetFileType(GetStdHandle(-10))!=3 || GetFileType(GetStdHandle(-11))!=3)return 2;
            try {
                using(var input=new BinaryReader(Console.OpenStandardInput()))
                using(var output=new BinaryWriter(Console.OpenStandardOutput())) {
                    if(!ReadGreeting(input))return 2;
                    string path=Utf8.GetString(Read(input,input.ReadInt32(),8192));
                    if(path.Length<3 || path[1]!=':' || path[2]!='\\' || Path.GetFullPath(path)!=path)return 2;
                    int threads=Math.Max(1,Math.Min(4,Environment.ProcessorCount/2));
                    using(SpeechPack.VerifyAndLock(path,CancellationToken.None))
                    using(var engine=new NativeSense(path,threads)) {
                        output.Write(Ready);
                        output.Flush();
                        while(true) {
                            int language=input.BaseStream.ReadByte();
                            if(language==-1)return 0;
                            if(language!=0 && language!=1)return 2;
                            var pcm=Read(input,input.ReadInt32(),MaxAudio);
                            var text=Utf8.GetBytes(engine.Transcribe(pcm,language==1));
                            output.Write(text.Length);
                            output.Write(text);
                            output.Flush();
                        }
                    }
                }
            } catch(InvalidDataException) { return 3; }
            catch(IOException) { return 4; }
            catch(UnauthorizedAccessException) { return 5; }
            catch(DllNotFoundException) { return 6; }
            catch(Exception) { return 1; }
        }

        internal PortableSpeech(string directory,CancellationToken stop,string executable=null)
        {
            stop.ThrowIfCancellationRequested();
            var name=Utf8.GetBytes(Path.GetFullPath(directory));
            if(name.Length>8192)throw new InvalidDataException();
            var start=new ProcessStartInfo(executable??Assembly.GetExecutingAssembly().Location,WorkerArgument) {
                WorkingDirectory=Environment.SystemDirectory, UseShellExecute=false, CreateNoWindow=true,
                WindowStyle=ProcessWindowStyle.Hidden, RedirectStandardInput=true,
                RedirectStandardOutput=true, RedirectStandardError=true
            };
            child=Process.Start(start);
            try {
                ProcessId=child.Id;
                child.BeginErrorReadLine(); // Drain native diagnostics without logging paths or content.
                requests=new BinaryWriter(child.StandardInput.BaseStream);
                replies=new BinaryReader(child.StandardOutput.BaseStream);
                using(var limit=CancellationTokenSource.CreateLinkedTokenSource(stop))
                using(limit.Token.Register(Terminate)) {
                    limit.CancelAfter(45000);
                    requests.Write(Ready);
                    requests.Write(name.Length);
                    requests.Write(name);
                    requests.Flush();
                    if(replies.ReadInt32()!=Ready || limit.IsCancellationRequested)throw new InvalidDataException();
                }
                stop.ThrowIfCancellationRequested();
            } catch(Exception reason) {
                int? code=null;
                try { if(child.WaitForExit(300))code=child.ExitCode; }
                catch(InvalidOperationException) {}
                Dispose();
                stop.ThrowIfCancellationRequested();
                throw new InvalidOperationException("The offline speech worker could not start"+
                    (code.HasValue?" (exit "+code.Value+")":"")+".",reason);
            }
        }

        internal string Transcribe(byte[] pcm,string language,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(pcm==null || pcm.Length==0 || pcm.Length>MaxAudio || (pcm.Length&1)!=0 ||
                (language!="zh-CN" && language!="en-US"))throw new ArgumentException();
            if(!Available)throw new InvalidOperationException("Offline speech stopped. Enable it again.");
            serial.Wait(stop);
            // Return to the voice loop promptly on cancellation. The single
            // in-flight exchange still owns the pipes until its reply is drained.
            var pending=Task.Run(()=>Exchange(pcm,language,stop));
            pending.Wait(stop);
            stop.ThrowIfCancellationRequested();
            if(pending.Result==null)throw new InvalidOperationException("Offline speech stopped. Enable it again.");
            return pending.Result;
        }

        string Exchange(byte[] pcm,string language,CancellationToken stop)
        {
            try {
                if(stop.IsCancellationRequested || Volatile.Read(ref disposed)!=0)return null;
                using(var deadline=new CancellationTokenSource(45000))
                using(deadline.Token.Register(Terminate)) {
                    requests.Write((byte)(language=="zh-CN"?1:0));
                    requests.Write(pcm.Length);
                    requests.Write(pcm);
                    requests.Flush();
                    var result=Utf8.GetString(Read(replies,replies.ReadInt32(),16000));
                    if(deadline.IsCancellationRequested || Volatile.Read(ref disposed)!=0 || stop.IsCancellationRequested)
                        return null;
                    return result;
                }
            } catch(Exception) {
                Terminate();
                return null;
            } finally { serial.Release(); }
        }

        void Terminate()
        {
            Interlocked.Exchange(ref broken,1);
            try { if(!child.HasExited)child.Kill(); }
            catch(InvalidOperationException) {}
            catch(System.ComponentModel.Win32Exception) {}
        }

        public void Dispose()
        {
            if(Interlocked.Exchange(ref disposed,1)!=0)return;
            Terminate();
            try { child.WaitForExit(2000); } catch(InvalidOperationException) {}
            // A failed pipe write may leave buffered data for Dispose to flush.
            // Closing the remaining handles must still succeed after a crash.
            try { if(requests!=null)requests.Dispose(); } catch(IOException) {}
            try { if(replies!=null)replies.Dispose(); } catch(IOException) {}
            child.Dispose();
        }
    }
}
