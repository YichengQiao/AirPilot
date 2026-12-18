using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AirPilot
{
    // Used only by the disposable x64 speech worker. Its owner verifies and
    // holds the four files open against replacement for the worker lifetime.
    internal sealed class NativeSense : IDisposable
    {
        const int Rate=16000;
        const uint SearchDllDirectory=0x100,SearchSystem32=0x800;
        static readonly Encoding Utf8=new UTF8Encoding(false,true);
        readonly object gate=new object();
        IntPtr runtime,library,recognizer;

        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
        static extern IntPtr LoadLibraryExW(string path,IntPtr file,uint flags);
        [DllImport("kernel32.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
        static extern IntPtr GetProcAddress(IntPtr library,string name);
        [DllImport("kernel32.dll",ExactSpelling=true)]
        static extern bool FreeLibrary(IntPtr library);

        // sherpa_onnx_core-2.0.4-py3-none-win_amd64.whl, include/sherpa-onnx/
        // c-api/c-api.h: SherpaOnnxOfflineRecognizerConfig, x64 pack 8.
        // Features 8, OfflineModelConfig 520, LM 16, decoder and options 96.
        // Reserve all unused sub-models as zeros, per the C API contract.
        [StructLayout(LayoutKind.Explicit,Size=640)]
        struct Config
        {
            [FieldOffset(0)] internal int SampleRate;
            [FieldOffset(4)] internal int FeatureDim;
            [FieldOffset(8+96)] internal IntPtr Tokens;
            [FieldOffset(8+104)] internal int Threads;
            [FieldOffset(8+112)] internal IntPtr Provider;
            [FieldOffset(8+152)] internal IntPtr Model;
            [FieldOffset(8+160)] internal IntPtr Language;
            [FieldOffset(8+168)] internal int UseItn;
            [FieldOffset(544)] internal IntPtr DecodingMethod;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Version();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Create(ref Config config);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr Obtain(IntPtr owner);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Release(IntPtr handle);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Accept(
            IntPtr stream,int rate,[In] float[] samples,int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void Decode(IntPtr model,IntPtr stream);
        readonly Obtain createStream,getResult;
        readonly Release destroyStream,destroyResult,destroyRecognizer;
        readonly Accept accept;
        readonly Decode decode;

        static IntPtr Load(string path)
        {
            var handle=LoadLibraryExW(path,IntPtr.Zero,SearchDllDirectory|SearchSystem32);
            if(handle==IntPtr.Zero)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            return handle;
        }

        T Resolve<T>(string name) where T:class
        {
            var address=GetProcAddress(library,"SherpaOnnx"+name);
            if(address==IntPtr.Zero)throw new EntryPointNotFoundException(name);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(address,typeof(T));
        }

        static string ReadUtf8(IntPtr p,int limit)
        {
            if(p==IntPtr.Zero)throw new InvalidDataException();
            int n=0;
            while(n<=limit && Marshal.ReadByte(p,n)!=0)n++;
            if(n>limit)throw new InvalidDataException();
            var bytes=new byte[n];
            Marshal.Copy(p,bytes,0,n);
            return Utf8.GetString(bytes);
        }

        internal NativeSense(string directory,int threads)
        {
            if(IntPtr.Size!=8 || !BitConverter.IsLittleEndian)throw new PlatformNotSupportedException();
            if(threads<1 || threads>32)throw new ArgumentOutOfRangeException("threads");
            if(string.IsNullOrEmpty(directory) || directory.Length<3 || directory[1]!=':' ||
                !((directory[0]>='A' && directory[0]<='Z') || (directory[0]>='a' && directory[0]<='z')) ||
                (directory[2]!='\\' && directory[2]!='/') || directory.IndexOf(':',2)>=0)
                throw new ArgumentException("Expected an absolute local model directory.");
            directory=Path.GetFullPath(directory);
            var names=new[]{Path.Combine(directory,"tokens.txt"),Path.Combine(directory,"model.int8.onnx"),
                "cpu","auto","greedy_search"};
            var pointers=new IntPtr[names.Length];
            try {
                runtime=Load(Path.Combine(directory,"onnxruntime.dll"));
                library=Load(Path.Combine(directory,"sherpa-onnx-c-api.dll"));
                if(ReadUtf8(Resolve<Version>("GetVersionStr")(),64)!="2.0.4")
                    throw new InvalidDataException("Unexpected speech runtime version.");
                var create=Resolve<Create>("CreateOfflineRecognizer");
                destroyRecognizer=Resolve<Release>("DestroyOfflineRecognizer");
                createStream=Resolve<Obtain>("CreateOfflineStream");
                destroyStream=Resolve<Release>("DestroyOfflineStream");
                accept=Resolve<Accept>("AcceptWaveformOffline");
                decode=Resolve<Decode>("DecodeOfflineStream");
                getResult=Resolve<Obtain>("GetOfflineStreamResult");
                destroyResult=Resolve<Release>("DestroyOfflineRecognizerResult");
                for(int i=0;i<names.Length;i++) {
                    var utf8=Utf8.GetBytes(names[i]+"\0");
                    pointers[i]=Marshal.AllocHGlobal(utf8.Length);
                    Marshal.Copy(utf8,0,pointers[i],utf8.Length);
                }
                var config=new Config { SampleRate=Rate,FeatureDim=80,Threads=threads,UseItn=1,
                    Tokens=pointers[0],Model=pointers[1],Provider=pointers[2],Language=pointers[3],
                    DecodingMethod=pointers[4] };
                recognizer=create(ref config);
                if(recognizer==IntPtr.Zero)throw new InvalidDataException("Cannot initialize the speech model.");
            } catch {
                Dispose();
                throw;
            } finally {
                foreach(var ptr in pointers)if(ptr!=IntPtr.Zero)Marshal.FreeHGlobal(ptr);
            }
        }

        // Match trim_quiet_lead in tools/SenseServer.py. Keep a complete
        // 50 ms pre-roll and do not trim English or an all-quiet recording.
        static int QuietLead(byte[] pcm)
        {
            const int size=Rate/20;
            int frames=pcm.Length/(2*size),quiet=0;
            for(int i=0;i<frames;i++) {
                long power=0;
                bool silent=true;
                for(int j=i*size;j<(i+1)*size;j++) {
                    int sample=BitConverter.ToInt16(pcm,2*j);
                    if(sample < -10 || sample>10)silent=false;
                    power+=sample*sample;
                }
                if(i==quiet && i<3 && silent)quiet++;
                if(quiet==0)return 0;
                if(power>=180*180*size)return Math.Min(quiet,i-1)*size;
            }
            return 0;
        }

        internal string Transcribe(byte[] pcm) { return Transcribe(pcm,false); }

        internal string Transcribe(byte[] pcm,bool chinese)
        {
            if(pcm==null || pcm.Length==0 || pcm.Length>Rate*2*60 || (pcm.Length&1)!=0)
                throw new ArgumentException("Expected up to 60 seconds of mono PCM16.");
            lock(gate) {
                if(recognizer==IntPtr.Zero)throw new ObjectDisposedException("NativeSense");
                int skip=chinese?QuietLead(pcm):0;
                var samples=new float[pcm.Length/2-skip];
                for(int i=0;i<samples.Length;i++)samples[i]=BitConverter.ToInt16(pcm,(skip+i)*2)/32768f;
                var stream=createStream(recognizer);
                if(stream==IntPtr.Zero)throw new InvalidOperationException("Speech stream unavailable.");
                try {
                    accept(stream,Rate,samples,samples.Length);
                    decode(recognizer,stream);
                    var result=getResult(stream);
                    if(result==IntPtr.Zero)throw new InvalidDataException("Speech result unavailable.");
                    try {
                        // The first field of SherpaOnnxOfflineRecognizerResult
                        // is a UTF-8 text pointer owned by the result snapshot.
                        string text=ReadUtf8(Marshal.ReadIntPtr(result),16000);
                        if(text.Length>4000)throw new InvalidDataException("Transcript too long.");
                        var clean=new StringBuilder(text.Length);
                        foreach(char c in text)clean.Append(char.IsControl(c)?' ':c);
                        return clean.ToString().Trim();
                    } finally { destroyResult(result); }
                } finally { destroyStream(stream); }
            }
        }

        public void Dispose()
        {
            lock(gate) {
                if(recognizer!=IntPtr.Zero) { destroyRecognizer(recognizer);recognizer=IntPtr.Zero; }
                if(library!=IntPtr.Zero) { FreeLibrary(library);library=IntPtr.Zero; }
                if(runtime!=IntPtr.Zero) { FreeLibrary(runtime);runtime=IntPtr.Zero; }
            }
        }
    }
}
