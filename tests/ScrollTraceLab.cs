// BrowserLab only. Keep the existing stage sequence (including the fault
// injection gates) untouched. Do no console I/O during the timed movement.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace AirPilot
{
    public static partial class Desktop
    {
        static partial void OnScrollDetail(string stage)
        {
            if(ScrollTiming!=null)ScrollTrace.Mark(stage);
        }

        static class ScrollTrace
        {
            static readonly List<Tuple<string,long>> marks=new List<Tuple<string,long>>(128);
            static readonly List<bool> providers=new List<bool>(16);
            static ScrollTrace()
            {
                AppDomain.CurrentDomain.ProcessExit+=delegate {
                    var line=new StringBuilder();
                    long prior=0;
                    lock(marks)foreach(var mark in marks) {
                        if(mark.Item1=="begin") {
                            if(line.Length!=0)Console.WriteLine(line);
                            line.Clear();
                            line.Append("Scroll detail ms");
                        } else if(prior!=0) {
                            double ms=(mark.Item2-prior)*1000.0/Stopwatch.Frequency;
                            line.Append(' ').Append(mark.Item1).Append('=').Append(ms.ToString("F2",CultureInfo.InvariantCulture));
                        }
                        prior=mark.Item2;
                    }
                    if(line.Length!=0)Console.WriteLine(line);
                    lock(providers)foreach(bool direct in providers)
                        Console.WriteLine("Scroll provider "+(direct?"Edge":"UIA client"));
                };
            }

            internal static void Provider(bool direct)
            {
                lock(providers)providers.Add(direct);
            }

            internal static void Mark(string stage)
            {
                lock(marks)if(marks.Count<256)marks.Add(Tuple.Create(stage,Stopwatch.GetTimestamp()));
            }
        }
    }
}
