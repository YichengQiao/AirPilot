// Deterministic 16 kHz, signed 16-bit little-endian mono test signal.
// No device, file, clock, shared state or recognizer dependency.
using System;

namespace AirPilot
{
    internal sealed class SpeechBackground
    {
        const uint Seed=0x5EED173B;
        readonly int peak;
        readonly int[] tone;
        uint state=Seed;
        int phase;
        long energy;
        internal long Samples { get; private set; }
        internal long Clipped { get; private set; }
        internal double Rms { get { return Samples==0?0:Math.Sqrt((double)energy/Samples); } }

        internal SpeechBackground(string profile)
        {
            // Uniform integers in [-n,n] have RMS sqrt(n*(n+1)/3).
            switch(profile) {
            case "Hiss": peak=372;break;
            case "Quiet": peak=78;break;
            case "Hum":
                peak=78;
                tone=new int[16000/50];
                for(int i=0;i<tone.Length;i++)tone[i]=(int)Math.Round(330*Math.Sin(i*2*Math.PI/tone.Length));
                break;
            default: throw new ArgumentException("Expected Quiet, Hiss or Hum.","profile");
            }
        }

        // Variable UI wait times may add idle frames. Keep the noise over
        // each recorded clip reproducible, then carry it into the idle tail.
        internal void BeginClip() { state=Seed;phase=0; }

        internal byte[] Mix(byte[] clean)
        {
            if(clean==null || (clean.Length&1)!=0)throw new ArgumentException("Expected PCM16.","clean");
            var mixed=new byte[clean.Length];
            for(int i=0;i<clean.Length;i+=2) {
                state^=state<<13;state^=state>>17;state^=state<<5;
                int noise=(int)(((long)(state>>8)*(2*peak+1))>>24)-peak;
                if(tone!=null) {
                    noise+=tone[phase];
                    if(++phase==tone.Length)phase=0;
                }
                energy+=noise*noise;
                int value=unchecked((short)(clean[i]|clean[i+1]<<8))+noise;
                if(value>short.MaxValue) { value=short.MaxValue;Clipped++; }
                if(value<short.MinValue) { value=short.MinValue;Clipped++; }
                mixed[i]=unchecked((byte)value);
                mixed[i+1]=unchecked((byte)(value>>8));
            }
            Samples+=clean.Length/2;
            return mixed;
        }
    }
}
