using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Windows.Data.Text;

namespace Pisces
{
    internal static class LanguageRouting
    {
        [Flags]
        enum Script { None=0, Latin=1, Han=2, Kana=4, Hangul=8, Cyrillic=16, Arabic=32,
            Devanagari=64, Bengali=128, Tamil=256, Thai=512, Greek=1024, Hebrew=2048, Other=4096 }

        static Script Scripts(string code)
        {
            switch(code)
            {
                case "zh": return Script.Han;
                case "ja": return Script.Han|Script.Kana;
                case "ko": return Script.Han|Script.Hangul;
                case "ru": case "uk": return Script.Cyrillic;
                case "ar": case "fa": case "ur": return Script.Arabic;
                case "hi": return Script.Devanagari;
                case "bn": return Script.Bengali;
                case "ta": return Script.Tamil;
                case "th": return Script.Thai;
                case "el": return Script.Greek;
                case "he": return Script.Hebrew;
                default: return Script.Latin;
            }
        }
        static Script LetterScript(int c)
        {
            if(c<=0x024f || c>=0x1e00 && c<=0x1eff || c>=0xff21 && c<=0xff5a)return Script.Latin;
            if(c>=0x3400 && c<=0x9fff || c>=0xf900 && c<=0xfaff || c>=0x20000 && c<=0x323af)return Script.Han;
            if(c>=0x3040 && c<=0x30ff || c>=0xff66 && c<=0xff9f)return Script.Kana;
            if(c>=0xac00 && c<=0xd7af || c>=0x1100 && c<=0x11ff || c>=0x3130 && c<=0x318f)return Script.Hangul;
            if(c>=0x0400 && c<=0x052f)return Script.Cyrillic;
            if(c>=0x0600 && c<=0x06ff || c>=0x0750 && c<=0x077f || c>=0x08a0 && c<=0x08ff)return Script.Arabic;
            if(c>=0x0900 && c<=0x097f)return Script.Devanagari;
            if(c>=0x0980 && c<=0x09ff)return Script.Bengali;
            if(c>=0x0b80 && c<=0x0bff)return Script.Tamil;
            if(c>=0x0e00 && c<=0x0e7f)return Script.Thai;
            if(c>=0x0370 && c<=0x03ff || c>=0x1f00 && c<=0x1fff)return Script.Greek;
            if(c>=0x0590 && c<=0x05ff)return Script.Hebrew;
            return Script.Other;
        }
        static Script Letters(string text)
        {
            Script letters=Script.None;
            if(text==null)return letters;
            for(int i=0;i<text.Length;i++)
            {
                if(Char.IsLetter(text,i))
                    letters|=LetterScript(Char.ConvertToUtf32(text,i));
                if(Char.IsSurrogatePair(text,i))i++;
            }
            return letters;
        }
        // A script match never proves that input is in the first language: French and
        // English share Latin, and a Japanese word may consist entirely of Han characters.
        internal static bool CanBeSource(string text,string language)
        {
            var letters=Letters(text);
            return letters==Script.None || (letters & Scripts(language))!=0;
        }
        // Translated output, unlike input, has only two possible languages.
        internal static string Recognize(string text,string first,string second)
        {
            var letters=Letters(text);
            if(letters==Script.None)return null;
            bool a=(letters & ~Scripts(first))==0,b=(letters & ~Scripts(second))==0;
            return a==b ? null : a ? first : second;
        }
        internal static bool LooksLikeAbbreviation(string text)
        {
            if(String.IsNullOrWhiteSpace(text))return false;
            string t=text.Trim().TrimEnd('.',',',';',':','!','?','。','，');
            if(t.Length<2 || t.Length>12)return false;
            if(Regex.IsMatch(t,@"^(?:[A-Za-z]\.){2,5}[A-Za-z]?$"))return true;
            if(!Regex.IsMatch(t,@"^[A-Za-z0-9&/\-]+$") || Regex.IsMatch(t,@"^[0-9&/\-]+$"))return false;
            string core=t.EndsWith("s") && t.Length>2 ? t.Substring(0,t.Length-1) : t;
            int upper=core.Count(Char.IsUpper),letters=core.Count(Char.IsLetter);
            return upper>=2 && upper*3>=letters*2;
        }
        internal static string TrimTermEdges(string text)
        {
            return Regex.Replace(text??"",@"\A[\s\p{Cf}]+|[\s\p{Cf}]+\z","");
        }
        internal static bool ShortTerm(string text,string code)
        {
            text=TrimTermEdges(text);
            if(String.IsNullOrWhiteSpace(text) || text.Length>64)return false;
            if(!Regex.IsMatch(text.Trim(),@"^[\p{L}\p{M}]+(?:[’'‐‑\-][\p{L}\p{M}]+)*(?:\s+[\p{L}\p{M}]+(?:[’'‐‑\-][\p{L}\p{M}]+)*){0,3}[.!?,;:。！？]?$"))return false;
            return code!="zh" && code!="ja" && code!="th" || text.Length<=12;
        }
        internal static string DictionaryTerm(string text,string code)
        {
            text=TrimTermEdges(text);
            if(String.IsNullOrWhiteSpace(text) || text.Length>80)return null;
            var word=TrimTermEdges(text.Trim('“','”','‘','’','\'','"',',','.','!','?',':',';','(',')','，','。','！','？','「','」'));
            if(!Regex.IsMatch(word,@"^\p{L}[\p{L}\p{M}]*(?:['’‐‑\-]\p{L}[\p{L}\p{M}]*)*$"))return null;
            if(code!="zh" && code!="ja" && code!="th")return word;
            try
            {
                var segmenter=new WordsSegmenter(code);
                var token=segmenter.GetTokenAt(word,0);
                if(token!=null && segmenter.ResolvedLanguage!="und")
                    return token.SourceTextSegment.StartPosition==0 && token.SourceTextSegment.Length==word.Length ? word : null;
            }
            catch(ArgumentException) {}
            catch(COMException) {}
            return word.Length<=2 ? word : null;
        }
        internal static bool HasDistinctScript(string code)
        {
            switch(code)
            {
                case "ko": case "ru": case "uk": case "ar": case "fa": case "ur":
                case "hi": case "bn": case "ta": case "th": case "el": case "he": return true;
                default: return false;
            }
        }
        internal static bool IsSingleWord(string text,string code)
        {
            if(String.IsNullOrWhiteSpace(text))return false;
            string lang=code;
            if(String.IsNullOrEmpty(lang) || lang=="other")
            {
                var scripts=Letters(text);
                if((scripts & Script.Kana)!=0)lang="ja";
                else if((scripts & Script.Han)!=0)lang="zh";
                else if((scripts & Script.Thai)!=0)lang="th";
            }
            return DictionaryTerm(text,lang)!=null;
        }
    }
}
