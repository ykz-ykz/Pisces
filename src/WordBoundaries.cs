using System;
using System.Globalization;
using System.Runtime.InteropServices;
using UIA;
using Windows.Data.Text;

namespace Pisces
{
    internal static class WordBoundaries
    {
        internal const int Lookaround=64;
        struct Span
        {
            public int Start,End;
            public Span(int start,int end) { Start=start; End=end; }
        }
        internal static void Complete(IUIAutomationTextRange range, Reading reading)
        {
            string text=reading.Before+reading.Selection+reading.After;
            int start=reading.Before.Length,end=start+reading.Selection.Length;
            bool left=start>0 && CanJoin(text,start);
            bool right=end<text.Length && CanJoin(text,end);
            if(!left && !right) return;
            // Punctuation alone is an intentional selection, even inside a contraction.
            if(reading.Selection.Length==1 && !LetterOrMark(text,start)) return;
            string culture=null;
            SelectableWordsSegmenter segmenter=null;
            string lastLanguage=null;
            int first=left ? Edge(range,text,start,true,ref culture,ref segmenter,ref lastLanguage) : start;
            int last=right ? Edge(range,text,end,false,ref culture,ref segmenter,ref lastLanguage) : end;
            if((first==start && last==end) || last-first>SelectionCapture.MaxSelection) return;
            reading.Before=text.Substring(0,first);
            reading.Selection=text.Substring(first,last-first);
            reading.After=text.Substring(last);
        }
        static int Edge(IUIAutomationTextRange range,string text,int boundary,bool left,ref string culture,
            ref SelectableWordsSegmenter segmenter,ref string lastLanguage)
        {
            int probe=ScalarStart(text,left ? boundary : boundary-1);
            var native=ProviderWord(range,text,boundary,probe,left);
            if(native.HasValue)
            {
                var s=native.Value;
                bool insideRun=(s.Start>0 && CanJoin(text,s.Start)) || (s.End<text.Length && CanJoin(text,s.End));
                // Some providers report characters or an entire unspaced line as a "word".
                bool singleScalar=Char.IsSurrogatePair(text,s.Start) ? s.End-s.Start==2 : s.End-s.Start==1;
                bool suspicious=(singleScalar && insideRun) || (ScriptLanguage(text,probe)!=null &&
                    (s.End-s.Start>12 || (!insideRun && s.End-s.Start>2)));
                if(!suspicious) return left ? s.Start : s.End;
            }
            if(culture==null) culture=ReadCulture(range);
            string language=LanguageFor(text,probe,culture);
            try
            {
                if(language!=lastLanguage)
                {
                    segmenter=new SelectableWordsSegmenter(language);
                    lastLanguage=language;
                }
                if(segmenter.ResolvedLanguage=="und" && ScriptLanguage(text,probe)!=null) return boundary;
                var token=segmenter.GetTokenAt(text,(uint)probe);
                if(token!=null)
                {
                    var part=token.SourceTextSegment;
                    var s=Validate(text,(int)part.StartPosition,token.Text,probe);
                    if(s.HasValue) return left ? s.Value.Start : s.Value.End;
                }
            }
            catch(ArgumentException) { }
            catch(COMException) { }
            // No safe boundary: preserve this endpoint.
            return boundary;
        }
        static Span? ProviderWord(IUIAutomationTextRange range,string text,int boundary,int probe,bool left)
        {
            if(range==null)return null;
            var side=left ? TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start : TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
            var other=left ? TextPatternRangeEndpoint.TextPatternRangeEndpoint_End : TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
            try
            {
                var word=range.Clone();
                word.MoveEndpointByRange(other,range,side);
                word.MoveEndpointByUnit(other,TextUnit.TextUnit_Character,left ? 1 : -1);
                word.ExpandToEnclosingUnit(TextUnit.TextUnit_Word);
                if(word.CompareEndpoints(side,range,side)*(left ? 1 : -1)>0 ||
                    word.CompareEndpoints(other,range,side)*(left ? 1 : -1)<=0) return null;
                string raw=word.GetText(Lookaround+1);
                if(raw==null || raw.Length>Lookaround) return null;
                word.MoveEndpointByRange(other,range,side);
                string ext=word.GetText(Lookaround+1);
                if(ext==null) return null;
                int extension=ext.Length;
                return Validate(text,left ? boundary-extension : boundary+extension-raw.Length,raw,probe);
            }
            catch(InvalidOperationException) { return null; }
            catch(NotSupportedException) { return null; }
            catch(COMException) { return null; }
        }
        static Span? Validate(string text,int start,string raw,int probe)
        {
            int lo=0,hi=raw.Length;
            while(lo<hi && Char.IsWhiteSpace(raw[lo])) lo++;
            while(hi>lo && Char.IsWhiteSpace(raw[hi-1])) hi--;
            int first=start+lo,last=start+hi;
            if(first<0 || last>text.Length || first>probe || last<=probe || hi-lo>Lookaround ||
                Char.IsLowSurrogate(text[first]) || Char.IsHighSurrogate(text[last-1]) ||
                String.CompareOrdinal(raw,lo,text,first,hi-lo)!=0) return null;
            bool asciiLetter=false,asianScript=false;
            for(int i=first;i<last;i++)
            {
                if(!LetterOrMark(text,i) && !(Connector(text[i]) && i>first && i+1<last &&
                    LetterOrMark(text,i-1) && LetterOrMark(text,i+1))) return null;
                char c=text[i];
                asciiLetter|=(c>='A' && c<='Z') || (c>='a' && c<='z');
                asianScript|=ScriptLanguage(text,i)!=null;
            }
            if(asciiLetter && asianScript) return null;
            return new Span(first,last);
        }
        static bool CanJoin(string text,int at)
        {
            bool a=LetterOrMark(text,at-1),b=LetterOrMark(text,at);
            return a && b || (a && Connector(text[at]) && at+1<text.Length && LetterOrMark(text,at+1)) ||
                (b && Connector(text[at-1]) && at>=2 && LetterOrMark(text,at-2));
        }
        static bool Connector(char c) { return c=='\'' || c=='’' || c=='-' || c=='‐' || c=='‑' || c=='_' || c=='\u200c' || c=='\u200d'; }
        static int ScalarStart(string text,int index)
        {
            return index>0 && Char.IsSurrogatePair(text,index-1) ? index-1 : index;
        }
        static bool LetterOrMark(string text,int index)
        {
            var kind=CharUnicodeInfo.GetUnicodeCategory(text,ScalarStart(text,index));
            return kind<=UnicodeCategory.EnclosingMark || kind==UnicodeCategory.DecimalDigitNumber || kind==UnicodeCategory.LetterNumber;
        }
        static string ReadCulture(IUIAutomationTextRange range)
        {
            try
            {
                const int cultureAttributeId = 40004; // UIA_CultureAttributeId
                var value=range==null ? null : range.GetAttributeValue(cultureAttributeId);
                var culture=value as CultureInfo;
                if(culture==null && value is int) culture=CultureInfo.GetCultureInfo((int)value);
                if(culture!=null && culture.Name.Length>0) return culture.Name;
            }
            catch(ArgumentException) { }
            catch(InvalidOperationException) { }
            catch(NotSupportedException) { }
            catch(COMException) { }
            return "und";
        }
        static string ScriptLanguage(string text,int i)
        {
            char c=text[i];
            if(c>='\u3040' && c<='\u30ff' || c>='\uff66' && c<='\uff9f') return "ja";
            if(c>='\uac00' && c<='\ud7af' || c>='\u1100' && c<='\u11ff') return "ko";
            if(c>='\u3400' && c<='\u9fff' || c>='\uf900' && c<='\ufaff') return "zh";
            if(Char.IsSurrogatePair(text,i))
            {
                int scalar=Char.ConvertToUtf32(text,i);
                if(scalar>=0x20000 && scalar<=0x323af) return "zh";
            }
            if(c>='\u0e00' && c<='\u0e7f') return "th";
            if(c>='\u0e80' && c<='\u0eff') return "lo";
            if(c>='\u1780' && c<='\u17ff') return "km";
            if(c>='\u1000' && c<='\u109f') return "my";
            return null;
        }
        static string LanguageFor(string text,int probe,string culture)
        {
            string script=ScriptLanguage(text,probe);
            if(script==null) return culture;
            if(culture.StartsWith(script,StringComparison.OrdinalIgnoreCase)) return culture;
            if(script=="zh")
            {
                if(culture.StartsWith("ja",StringComparison.OrdinalIgnoreCase) || culture.StartsWith("ko",StringComparison.OrdinalIgnoreCase)) return culture;
                for(int i=Math.Max(0,probe-24);i<Math.Min(text.Length,probe+25);i++)
                {
                    var adjacent=ScriptLanguage(text,i);
                    if(adjacent=="ja" || adjacent=="ko") return adjacent;
                }
            }
            return script;
        }
    }
}
