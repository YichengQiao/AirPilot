using System;
using System.Threading;

namespace AirPilot
{
    // A complete ordinary command may carry a stable, low level noise floor.
    // Estimate it from the natural endpoint, never from an unconfirmed pause.
    // Keep the original recording for segmentation, evidence and cancellation.
    internal static class CommandNoise
    {
        const int Frame=SpeechAudio.BytesPerSecond/20, Tail=13;
        const int Size=512, Hop=Size/2;
        static readonly double[] Window=new double[Size], Cos=new double[Hop], Sin=new double[Hop];

        static CommandNoise()
        {
            // Sine windows overlap by 50%. Their squared weights add to one.
            for(int i=0;i<Size;i++)Window[i]=Math.Sin(Math.PI*(i+0.5)/Size);
            for(int i=0;i<Hop;i++) {
                Cos[i]=Math.Cos(-2*Math.PI*i/Size);
                Sin[i]=Math.Sin(-2*Math.PI*i/Size);
            }
        }

        internal static byte[] ForRecognition(byte[] pcm,CancellationToken stop)
        {
            stop.ThrowIfCancellationRequested();
            if(pcm==null || pcm.Length<SpeechAudio.BytesPerSecond || pcm.Length>8*SpeechAudio.BytesPerSecond ||
                pcm.Length%Frame!=0)return pcm;
            int end=pcm.Length-Frame*Tail;
            var block=new byte[Frame];
            int? background=null;
            long low=long.MaxValue,high=0;
            for(int i=end;i<pcm.Length;i+=Frame) {
                Buffer.BlockCopy(pcm,i,block,0,Frame);
                long power=SpeechAudio.MeanSquare(block);
                if(power<180*180 || power>280*280)return pcm;
                int? kind=SpeechSegments.SteadyNoiseHz(block,power);
                if(!kind.HasValue || (background.HasValue && background!=kind))return pcm;
                background=kind;
                low=Math.Min(low,power);
                high=Math.Max(high,power);
            }
            // Reject large level changes and weak recordings. Do not infer
            // anything from a steady tone or from background noise alone.
            if(high>1.5*low)return pcm;
            int strong=0;
            for(int i=0;i<end && strong<4;i+=Frame) {
                Buffer.BlockCopy(pcm,i,block,0,Frame);
                if(SpeechAudio.MeanSquare(block)>=4*high)strong++;
            }
            if(strong<4)return pcm;
            return Subtract(pcm,stop);
        }

        static byte[] Subtract(byte[] pcm,CancellationToken stop)
        {
            int count=pcm.Length/2;
            var real=new double[Size];
            var imaginary=new double[Size];
            var floor=new double[Hop+1];
            int samples=0;
            // Use the last 600 ms, leaving the first 50 ms for soft endings.
            for(int i=count-Size;i>=count-12*Frame/2;i-=Hop) {
                stop.ThrowIfCancellationRequested();
                Spectrum(pcm,i,real,imaginary);
                for(int k=0;k<=Hop;k++)floor[k]+=Power(real,imaginary,k);
                samples++;
            }
            for(int k=0;k<=Hop;k++)floor[k]*=4.0/samples;

            var output=new double[count];
            for(int i=-Hop;i<count;i+=Hop) {
                stop.ThrowIfCancellationRequested();
                Spectrum(pcm,i,real,imaginary);
                for(int k=0;k<=Hop;k++) {
                    // Subtract estimated power, leaving at least 3% of the
                    // amplitude in each bin. Keep the phase and conjugate pair.
                    double ratio=floor[k]/(1+Power(real,imaginary,k));
                    double gain=Math.Sqrt(Math.Max(0.03*0.03,1-ratio));
                    real[k]*=gain;
                    imaginary[k]*=gain;
                    if(k>0 && k<Hop) {
                        real[Size-k]*=gain;
                        imaginary[Size-k]*=gain;
                    }
                }
                Transform(real,imaginary,true);
                for(int j=Math.Max(0,-i);j<Math.Min(Size,count-i);j++)output[i+j]+=Window[j]*real[j]/Size;
            }
            var reduced=new byte[pcm.Length];
            for(int i=0;i<count;i++) {
                int sample=(int)Math.Max(short.MinValue,Math.Min(short.MaxValue,Math.Round(output[i])));
                reduced[2*i]=unchecked((byte)sample);
                reduced[2*i+1]=unchecked((byte)(sample>>8));
            }
            return reduced;
        }

        static double Power(double[] real,double[] imaginary,int k)
        {
            return real[k]*real[k]+imaginary[k]*imaginary[k];
        }

        static void Spectrum(byte[] pcm,int start,double[] real,double[] imaginary)
        {
            for(int j=0;j<Size;j++) {
                int offset=(start+j)*2;
                real[j]=offset<0 || offset>=pcm.Length?0:BitConverter.ToInt16(pcm,offset)*Window[j];
                imaginary[j]=0;
            }
            Transform(real,imaginary,false);
        }

        // Fixed-size radix-2 FFT. Inverse scaling is done during overlap-add.
        static void Transform(double[] real,double[] imaginary,bool inverse)
        {
            for(int i=1,j=0;i<Size;i++) {
                int bit=Hop;
                while((j&bit)!=0) { j^=bit;bit>>=1; }
                j^=bit;
                if(i>=j)continue;
                double a=real[j],b=imaginary[j];
                real[j]=real[i];imaginary[j]=imaginary[i];
                real[i]=a;imaginary[i]=b;
            }
            for(int width=2;width<=Size;width*=2) {
                int half=width/2;
                for(int start=0;start<Size;start+=width) {
                    for(int i=start,k=0;i<start+half;i++,k+=Size/width) {
                        int j=i+half;
                        double c=Cos[k],s=inverse?-Sin[k]:Sin[k];
                        double re=real[j]*c-imaginary[j]*s,im=real[j]*s+imaginary[j]*c;
                        real[j]=real[i]-re;imaginary[j]=imaginary[i]-im;
                        real[i]+=re;imaginary[i]+=im;
                    }
                }
            }
        }
    }
}
