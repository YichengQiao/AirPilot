using System;
using System.Text.RegularExpressions;

namespace AirPilot
{
    public sealed partial class VoiceInput
    {
        internal void UseLocalPauseCheck()
        {
            CheckPause=LocalPause=SpokenCommand.CheckPause;
        }

        partial void ReadAlternative(string text,byte[] pcm,Func<byte[],string> read,ref string alternative)
        {
            alternative=SpokenCommand.ReadDraft(text,pcm,read);
        }
    }

    internal static partial class SpokenCommand
    {
        internal static string ReadDraft(string text,byte[] pcm,Func<byte[],string> read)
        {
            if(pcm==null || pcm.Length==0 || pcm.Length>6*SpeechAudio.BytesPerSecond || !CanRehear(text))return null;
            // Change the acoustic context without removing or substituting
            // any samples. The stored recording and onset clock are unchanged.
            const int lead=60*SpeechAudio.BytesPerSecond/1000;
            var copy=new byte[pcm.Length+lead];
            Buffer.BlockCopy(pcm,0,copy,lead,pcm.Length);
            string second=read(copy);
            return AlternateMatches(text,second)?second:null;
        }

        // A punctuation boundary is enough for an explicit destination
        // change. An unpunctuated string alone never provides this evidence.
        internal static VoiceInput.Parts InlineField(string text)
        {
            if(!CanEdit(text) || text.Length>180)return null;
            int cut=text.IndexOfAny(new[]{',','，','.','。'});
            if(cut<=0 || cut==text.Length-1)return null;
            string start=text.Substring(0,cut).TrimEnd(),next=text.Substring(cut+1).TrimStart();
            string label,value,name;
            bool review;
            if(!QuickFill(start,out label,out value) || !FieldReply(next,out name,out review) || name==null)return null;
            return new VoiceInput.Parts(start,next);
        }

        static readonly TimeSpan PauseBudget=TimeSpan.FromMilliseconds(60);
        static readonly Regex RevisionVerb=new Regex(@"改填到?|填到|改写到|改成|改为|换成",Options,PauseBudget);

        // This is a veto only. A missing or conflicting pause check must not
        // turn a field change into literal text. Quoted values stay literal.
        internal static bool UnverifiedRevision(string text)
        {
            if(!CanEdit(text))return false;
            try {
                var match=Regex.Match(text,@"\A(?:(?:请帮我|请|帮我)?(?:在|把|将|往|向)?[\u3400-\u9fff]{1,32}?"+
                    @"(?:填入|填写|输入|写入|设为)|(?:please +)?(?:fill|set) +[a-z][a-z0-9 ]{0,47}? +(?:with|to) +)"+
                    @" *(?<body>[\p{L}\p{Nd}][\p{L}\p{Nd} ,，。.!！?？]*)\z",Options,PauseBudget);
                if(!match.Success)return false;
                string body=match.Groups["body"].Value;
                // Require some text before the change. Even a truncated
                // correction is unsafe to submit as part of the first value.
                return RevisionVerb.IsMatch(body,1) ||
                    Regex.IsMatch(body,@"(?:[,，。.] *盖成|[ ,.] *(?:change +to\b|(?:use|put +it +in(?:to)?) +.+ +instead\b))",
                        Options,PauseBudget);
            } catch(RegexMatchTimeoutException) { return true; }
        }

        // Only built-in Chinese command recognition installs this check.
        // A short internal pause can hide an explicit revision in one final.
        // Neither half is published as an onset or as a standalone command.
        internal static VoiceInput.Parts CheckPause(string text,byte[] audio,Func<byte[],string> decode)
        {
            if(!CanEdit(text) || text.Length>128)return null;
            try {
                // No quotes, negatives, multiple actions or general prose.
                const string prefix=@"\A(?:请帮我|请)?(?:在|把|将)[\u3400-\u9fff]{1,32}?(?:填入|写入|设为) *";
                var m=Regex.Match(text,prefix+@"(?<body>[a-zA-Z0-9\u3400-\u9fff ]+[,，。]? *[\u3400-\u9fff]{2,}[a-zA-Z0-9\u3400-\u9fff ]*)[。.]?\z",
                    Options,PauseBudget);
                if(!m.Success)return null;
                string body=m.Groups["body"].Value;
                // Remove only a single revision verb for checking the other
                // words. The separate recognitions must still prove the verb.
                if(body.IndexOfAny(new[]{'改','填','换','成','到','为'})<0)return null;
                string rest=RevisionVerb.Replace(body,"",1);
                if(Ambiguous.IsMatch(rest) || ExtraAction.IsMatch(rest) ||
                    Regex.IsMatch(rest,@"再|先|以后|如果|拒绝|不要|确认|退出|放弃|听写|退回|滚动|撤回|什么|是否|么|吧",Options,PauseBudget))
                    return null;
                byte[] left,right;
                if(!SpeechAudio.SplitAtPause(audio,out left,out right))return null;
                string first=decode(left),field,value;
                if(!QuickFill(first,out field,out value))return null;
                string start=first.TrimEnd('。','.').Replace(" ","");
                string full=text.Replace(" ","").TrimEnd('。','.');
                if(!full.StartsWith(start,StringComparison.OrdinalIgnoreCase) || full.Length<=start.Length+2)return null;
                string tail=full.Substring(start.Length).TrimStart('，',',','。');
                string next=decode(right),destination;
                bool review;
                string replacement=QuickValue(next);
                if(replacement!=null) {
                    // A distinct, well-formed correction in the full pass
                    // cannot be overruled by splitting the audio.
                    string original=QuickValue(tail);
                    if(original!=null?!SameWords(original,replacement):!Corroborated(value,tail,next,true))return null;
                    if(FieldReply(tail,out destination,out review))return null;
                } else {
                    if(!FieldReply(next,out destination,out review) || destination==null ||
                        !tail.EndsWith(destination,StringComparison.OrdinalIgnoreCase) ||
                        QuickValue(tail)!=null)return null;
                    string original;
                    if(FieldReply(tail,out original,out review)) {
                        if(original==null || !SameWords(destination,original))return null;
                    } else if(!Corroborated(value,tail,next,false))return null;
                }
                return new VoiceInput.Parts(first,next);
            } catch(RegexMatchTimeoutException) { return null; }
        }

        // A second pass must corroborate the end of the original recording.
        // Accept a repeated end of the first word, or disagreement on the
        // first syllable of the verb. Never discard arbitrary intervening
        // words or invent a destination from phonetic similarity.
        static bool Corroborated(string value,string tail,string next,bool replacing)
        {
            string heard=next.TrimEnd('.','。').Replace(" ","");
            if(tail.Length<3 || heard.Length<3)return false;
            if(tail.Length>heard.Length && tail.EndsWith(heard,StringComparison.OrdinalIgnoreCase)) {
                string echo=tail.Substring(0,tail.Length-heard.Length);
                return echo.Length<=3 && value.TrimEnd('.','。').EndsWith(echo,StringComparison.OrdinalIgnoreCase);
            }
            if(tail[0]==heard[0] || (!replacing && tail.Length!=heard.Length))return false;
            return heard.Substring(1).StartsWith(tail.Substring(1),StringComparison.OrdinalIgnoreCase);
        }

        static bool SameWords(string left,string right)
        {
            return string.Equals(left.TrimEnd('.','。'),right.TrimEnd('.','。'),StringComparison.OrdinalIgnoreCase);
        }
    }
}
