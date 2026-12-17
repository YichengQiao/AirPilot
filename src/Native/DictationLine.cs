using System;
using System.Globalization;

namespace AirPilot
{
    // Shared by the recognizer and the native write boundary. Validate the
    // original UTF-16 units, without replacing, dropping or normalizing them.
    internal static class DictationLine
    {
        // Framework 4.8's Unicode table reports newer symbols such as the
        // person in 🧑‍💻 as unassigned. Permit only known assigned symbol runs.
        static bool NewerSymbols(int c)
        {
            return (c>=0x1f6dc && c<=0x1f6ec) || (c>=0x1f6f0 && c<=0x1f6fc) ||
                (c>=0x1f7e0 && c<=0x1f7eb) || c==0x1f7f0 || (c>=0x1f900 && c<=0x1f9ff) ||
                (c>=0x1fa70 && c<=0x1fa7c) || (c>=0x1fa80 && c<=0x1fa89) ||
                (c>=0x1fa8f && c<=0x1fac6) || (c>=0x1face && c<=0x1fadc) ||
                (c>=0x1fadf && c<=0x1fae9) || (c>=0x1faf0 && c<=0x1faf8);
        }

        static bool Picture(int c)
        {
            return (c>=0x1f000 && c<=0x1faff && !(c>=0x1f3fb && c<=0x1f3ff)) ||
                (c>=0x2600 && c<=0x27bf) || (c>=0x2194 && c<=0x21ff) ||
                (c>=0x2300 && c<=0x23ff) || (c>=0x2b00 && c<=0x2bff) ||
                c==0xa9 || c==0xae || c==0x203c || c==0x2049 || c==0x2122 || c==0x2139 ||
                c==0x24c2 || c==0x2934 || c==0x2935 || c==0x3030 || c==0x303d || c==0x3297 || c==0x3299;
        }

        internal static bool VisibleLine(string text,int limit)
        {
            if(text==null || text.Length>limit || string.IsNullOrWhiteSpace(text))return false;
            bool attached=false,picture=false,allowStyle=false;
            for(int i=0;i<text.Length;i++) {
                if(char.IsSurrogate(text[i]) && !char.IsSurrogatePair(text,i))return false;
                int c=char.ConvertToUtf32(text,i);
                var category=CharUnicodeInfo.GetUnicodeCategory(text,i);
                if(c>0xffff)i++;
                if(c==0xfe0e || c==0xfe0f) {
                    if(!allowStyle)return false;
                    allowStyle=false;
                    continue;
                }
                // An emoji may have a skin tone or a presentation selector
                // before its joiner. Never allow joiners between ordinary text.
                if(c==0x200d) {
                    int next=i+1;
                    if(!picture || next>=text.Length ||
                        (char.IsSurrogate(text[next]) && !char.IsSurrogatePair(text,next)) ||
                        !Picture(char.ConvertToUtf32(text,next)))return false;
                    attached=picture=allowStyle=false;
                    continue;
                }
                if(category==UnicodeCategory.Control || category==UnicodeCategory.Format ||
                    category==UnicodeCategory.LineSeparator || category==UnicodeCategory.ParagraphSeparator ||
                    (category==UnicodeCategory.OtherNotAssigned && !NewerSymbols(c)) || category==UnicodeCategory.PrivateUse ||
                    (category==UnicodeCategory.SpaceSeparator && c!=32) || c==0xfffd ||
                    c==0x034f || c==0x115f || c==0x1160 || c==0x17b4 || c==0x17b5 ||
                    c==0x2800 || c==0x3164 || c==0xffa0 || (c>=0x180b && c<=0x180f) ||
                    (c>=0xfe00 && c<=0xfe0d) || (c>=0xe0100 && c<=0xe01ef))return false;
                bool tone=c>=0x1f3fb && c<=0x1f3ff;
                if(tone && !picture)return false;
                if(!attached && (category==UnicodeCategory.NonSpacingMark ||
                    category==UnicodeCategory.EnclosingMark || category==UnicodeCategory.SpacingCombiningMark))return false;
                attached=c!=32;
                picture=tone || Picture(c);
                bool keycap=(c=='#' || c=='*' || (c>='0' && c<='9')) && i+2<text.Length &&
                    text[i+1]==0xfe0f && text[i+2]==0x20e3;
                allowStyle=(!tone && picture) || keycap;
            }
            return true;
        }
    }
}
