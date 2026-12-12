using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Pisces
{
    // Keep separators in the original string; free-form model output never owns the layout.
    internal sealed class TextLayout
    {
        static readonly Regex StudyEmphasis = new Regex(@"【([A-Za-z]+(?:['’\- ][A-Za-z]+)*)】",RegexOptions.Compiled);
        readonly string source;
        readonly List<int> starts = new List<int>();
        public readonly List<string> Cells = new List<string>();
        public TextLayout(string value)
        {
            source = value;
            // Match content between line breaks, tabs and explicit table column separators.
            foreach (Match part in Regex.Matches(value, @"[^\r\n\u2028\u2029\t|]+"))
            {
                var m = Regex.Match(part.Value, @"^(?:\s*)(?:(?:[-*•+]|[0-9]+[.)、]|#{1,6})\s+)?(?<body>\S(?:.*?\S)?)\s*$");
                if (!m.Success) continue;
                var cell = m.Groups["body"];
                if (!Regex.IsMatch(cell.Value, @"\p{L}")) continue;
                int offset = part.Index + cell.Index;
                starts.Add(offset);
                Cells.Add(cell.Value);
            }
        }
        public string Restore(string[] translated)
        {
            if (translated == null || translated.Length != Cells.Count || translated.Any(String.IsNullOrWhiteSpace))
                throw new InvalidOperationException("部分文字未翻译完整，请重试。");
            var result = new StringBuilder();
            int offset = 0;
            for (int i = 0; i < starts.Count; i++)
            {
                int start = starts[i];
                result.Append(source, offset, start - offset);
                result.Append(Regex.Replace(translated[i].Trim(), @"[\r\n\t]+", " "));
                offset = start + Cells[i].Length;
            }
            return result.Append(source, offset, source.Length - offset).ToString();
        }
        public string MarkedContext(string before, string after)
        {
            var input = new StringBuilder(Escape(before));
            int offset = 0;
            for (int i = 0; i < starts.Count; i++)
            {
                input.Append(Escape(source.Substring(offset, starts[i] - offset)));
                input.Append("<t>").Append(Escape(Cells[i])).Append("</t>");
                offset = starts[i] + Cells[i].Length;
            }
            return input.Append(Escape(source.Substring(offset))).Append(Escape(after)).ToString();
        }
        static string Escape(string value) { return (value ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;"); }
        internal string TranslationInput(string before,string after)
        {
            if(!String.IsNullOrWhiteSpace(before) || !String.IsNullOrWhiteSpace(after))
                return StudyEmphasis.Replace(MarkedContext(before,after),"$1");
            return StructuredTranslationInput(null,null);
        }
        internal string StructuredTranslationInput(string before,string after)
        {
            var data=new Dictionary<string,object>{{"selected",Cells.Select(cell=>StudyEmphasis.Replace(cell,"$1")).ToArray()}};
            if(!String.IsNullOrWhiteSpace(before))data["before"]=StudyEmphasis.Replace(before,"$1");
            if(!String.IsNullOrWhiteSpace(after))data["after"]=StudyEmphasis.Replace(after,"$1");
            return new JavaScriptSerializer().Serialize(data);
        }
    }

    internal sealed class ImageBlock
    {
        internal System.Drawing.Rectangle ScreenBounds;
        public string text { get; set; }
        public int[] box { get; set; }
        public bool Positioned
        {
            get { return box != null && box.Length == 4 && box.All(v => v >= 0 && v <= 1000) && box[2] > box[0] && box[3] > box[1]; }
        }
    }

    internal sealed class Translation
    {
        static readonly Regex Words = new Regex(@"\p{L}[\p{L}\p{M}]*(?:['’\-][\p{L}\p{M}]+)*",RegexOptions.Compiled);
        static readonly Regex LatinWord = new Regex(@"\A[\p{P}\s]*[A-Za-z]+(?:['’\-][A-Za-z]+)*[\p{P}\s]*\z",RegexOptions.Compiled);
        public string[] cells { get; set; }
        public ImageBlock[] blocks { get; set; }
        public string direction { get; set; }
        public string ipa { get; set; }
        public string expansion { get; set; }
        public string readingId { get; set; }
        internal string[] WordReadings;
        public string readings { get; set; }
        public string Plain { get; private set; }
        internal string ModelId;

        static string[] Directions(Reading source)
        {
            if(source.PhraseLookup)return new[]{source.SecondLanguage+"-"+source.FirstLanguage};
            return new[]{source.FirstLanguage+"-"+source.SecondLanguage,source.SecondLanguage+"-"+source.FirstLanguage,"mixed","other-"+source.FirstLanguage};
        }
        public static object Schema(Reading source,bool image,bool askIpa,bool askExpansion=false)
        {
            var text = new { type = "string" };
            var props = new Dictionary<string, object>();
            props["direction"] = new { type = "string", @enum = Directions(source) };
            if (!image) props["cells"] = new { type = "array", items = text };
            else props["blocks"] = new { type = "array", items = new {
                type = "object", properties = new { text = text, box = new { type = "array", items = new { type = "integer" } } },
                required = new[] { "text", "box" } } };
            var required=props.Keys.ToList();
            if(askIpa)props["ipa"]=text;
            if(askExpansion)props["expansion"]=text;
            if(source.ContextChoices!=null)
            {
                props["readingId"]=new {type="string",@enum=source.ContextChoices
                    .Select((v,i)=>Pronunciation.ChoiceId(source.DictionarySourceWord,v,i)).Concat(new[]{"?"}).ToArray()};
                required.Add("readingId");
            }
            if(source.IncludeReadings)props["readings"]=text;
            return new { type = "object", properties = props, required = required };
        }
        public static string ChatFormat(Reading source,bool image,bool askIpa,bool askExpansion=false)
        {
            var extra=source.IncludeReadings ? ",\"readings\":\"word=/IPA/ …\"" : "";
            if(source.ContextChoices!=null)extra+=",\"readingId\":\"…\"";
            if(askExpansion)extra+=",\"expansion\":\"Full Form\"";
            return " JSON only: {\"direction\":\""+Directions(source)[0]+"\","+
                (image ? "\"blocks\":[{\"text\":\"…\",\"box\":[0,0,100,100]}]" : "\"cells\":[\"…\"]")+
                (askIpa ? ",\"ipa\":\"/…/\"" : "")+extra+"}. Allowed directions: "+String.Join(", ",Directions(source))+".";
        }
        internal static string InferDirection(Reading source,string translated)
        {
            string target=LanguageRouting.Recognize(translated,source.FirstLanguage,source.SecondLanguage);
            if(target==source.SecondLanguage)return source.FirstLanguage+"-"+source.SecondLanguage;
            if(target==source.FirstLanguage)return "other-"+source.FirstLanguage;
            return "unknown";
        }
        public static Translation Parse(Reading source, string json)
        {
            Translation result;
            try { result = new JavaScriptSerializer().Deserialize<Translation>(json); }
            catch (Exception) { throw new InvalidOperationException("译文格式不完整，请重试。"); }
            if (result == null) throw new InvalidOperationException("没有收到译文，请重试。");
            result.direction=(result.direction??"").Trim().ToLowerInvariant();
            if (source.Image == null)
            {
                result.Plain=source.Layout.Restore(result.cells);
                if(!Directions(source).Contains(result.direction))
                    throw new InvalidOperationException("模型未按要求返回翻译方向，请重试。");
                for(int i=0;i<result.cells.Length;i++)CheckCell(source,source.Layout.Cells[i],result.cells[i],result.direction);
            }
            else
            {
                if (result.blocks == null) throw new InvalidOperationException("截图译文格式不完整，请重试。");
                result.blocks = result.blocks.Where(b => b != null && !String.IsNullOrWhiteSpace(b.text)).ToArray();
                if (result.blocks.Length == 0) throw new InvalidOperationException("未识别到可翻译的文字，请重新框选。");
                result.Plain = String.Join("\n", result.blocks.Select(b => b.text));
            }
            if(!Directions(source).Contains(result.direction))
                result.direction=Regex.IsMatch(result.direction,@"^[a-z]{2,3}-"+Regex.Escape(source.FirstLanguage)+"$")
                    ? "other-"+source.FirstLanguage : InferDirection(source,result.Plain);
            NormalizeDirection(source,result);
            result.expansion=CleanExpansion(source,result.expansion);
            result.ApplyPronunciation(source);
            return result;
        }
        static string CleanExpansion(Reading source,string expansion)
        {
            if(String.IsNullOrWhiteSpace(expansion) || source.Image!=null || source.Layout.Cells.Count!=1)return null;
            expansion=Regex.Replace(expansion.Trim().Trim('"','“','”','(',')','（','）'),@"\s+"," ");
            string term=source.Layout.Cells[0].Trim();
            if(expansion.Length<=term.Length || expansion.Length>120 || String.Equals(expansion,term,StringComparison.OrdinalIgnoreCase))return null;
            return expansion;
        }
        static void NormalizeDirection(Reading source,Translation result)
        {
            if(source.Image!=null || source.Layout.Cells.Count!=1)return;
            string original=source.Layout.Cells[0],first=source.FirstLanguage,second=source.SecondLanguage;
            string from=LanguageRouting.Recognize(original,first,second);
            string output=LanguageRouting.Recognize(result.Plain,first,second);
            if(result.direction=="mixed")
            {
                if(from!=null && output!=null && from!=output)result.direction=from+"-"+output;
                return;
            }
            if(result.direction=="other-"+first && output==first)
            {
                if(second=="en")
                {
                    string term=LanguageRouting.DictionaryTerm(original,"en");
                    if(term!=null && (Morphology.English.Entry(term.ToLowerInvariant())!=null ||
                        (Pronunciation.Lookup(term)!=null && EnglishContext(source))))
                        result.direction="en-"+first;
                }
                else if(from==second && LanguageRouting.HasDistinctScript(second))
                    result.direction=second+"-"+first;
            }
        }
        static bool EnglishContext(Reading source)
        {
            string ctx=(source.Before??"")+" "+(source.After??"");
            int hits=0;
            foreach(Match m in Regex.Matches(ctx,@"\b[A-Za-z]{2,}\b"))
                if(Morphology.English.Entry(m.Value.ToLowerInvariant())!=null && ++hits>=2)return true;
            return false;
        }
        static void CheckCell(Reading source,string original,string value,string direction)
        {
            if(Regex.IsMatch(value,@"</?t>",RegexOptions.IgnoreCase) && !Regex.IsMatch(original,@"</?t>",RegexOptions.IgnoreCase))
                throw new InvalidOperationException("模型把上下文标记带进了译文，请重试。");
            // Only reject an obvious word gloss for a much longer selection; a complete CJK
            // sentence can be much shorter and does not have to contain spaces.
            bool sentenceSized=original.Length>=44 && Words.Matches(original).Count>=8;
            if(sentenceSized && (LatinWord.IsMatch(value) || value.Count(Char.IsLetter)<=3 && !value.Any(Char.IsDigit)))
                throw new InvalidOperationException("模型只译出了选区中的一个词，请重试。");
            foreach(bool before in new[]{true,false})
            {
                string context=before ? source.Before : source.After;
                if(String.IsNullOrWhiteSpace(context))continue;
                // A long verbatim passage outside the selection is evidence of a context echo.
                string edge=context.Trim();
                if(edge.Length<16)continue;
                string excerpt=before ? edge.Substring(edge.Length-16) : edge.Substring(0,16);
                if(!original.Contains(excerpt) && value.Contains(excerpt))
                {
                    // A parallel translation next to a selected sentence can legitimately
                    // coincide with its translation. A word lookup still cannot return it wholesale.
                    var excerptLanguage=LanguageRouting.Recognize(excerpt,source.FirstLanguage,source.SecondLanguage);
                    if(!sentenceSized || !direction.EndsWith("-"+excerptLanguage,StringComparison.Ordinal))
                        throw new InvalidOperationException("模型返回了选区外的文字，请重试。");
                }
            }
            if(direction=="mixed" || String.Equals(original.Trim(),value.Trim(),StringComparison.OrdinalIgnoreCase))return;
            string declared=direction.Split('-')[0];
            if(source.Layout.Cells.Count==1 && declared!="other" && !LanguageRouting.CanBeSource(original,declared))
                throw new InvalidOperationException("模型返回的语言方向与选区不符，请重试。");
            var from=LanguageRouting.Recognize(original,source.FirstLanguage,source.SecondLanguage);
            var output=LanguageRouting.Recognize(value,source.FirstLanguage,source.SecondLanguage);
            if(from!=null && from==output && !direction.EndsWith("-"+from,StringComparison.Ordinal))
                throw new InvalidOperationException("模型回复的语言与目标语言不符，请重试。");
        }
        public static Translation Single(Reading source, string direction, string text, string ipa)
        {
            var result = new Translation { direction = direction, ipa = ipa, cells = new[] { text } };
            result.Plain = source.Layout.Restore(result.cells);
            result.ApplyPronunciation(source);
            return result;
        }
        void ApplyPronunciation(Reading source)
        {
            if (source.Phonetic && (direction==source.FirstLanguage+"-"+source.SecondLanguage || direction==source.SecondLanguage+"-"+source.FirstLanguage))
            {
                bool output=direction==source.FirstLanguage+"-"+source.SecondLanguage;
                string study=output ? cells[0] : source.Layout.Cells[0];
                if(!LanguageRouting.ShortTerm(study,source.SecondLanguage)){ipa=null;return;}
                string known=source.SecondLanguage!="en" ? null : output ? Pronunciation.Lookup(study) : source.SourcePronunciation ?? Pronunciation.Lookup(study);
                if (known != null)
                {
                    WordReadings=Pronunciation.SplitVariants(known);
                    if(WordReadings==null){ipa=known;return;}
                    if(!output)
                    {
                        ipa=known;
                        string id=source.ResolvedReadingId ?? (source.ContextChoices==null ? null : readingId);
                        if(id!=null)
                            for(int i=0;i<WordReadings.Length;i++)
                                if(String.Equals(id,Pronunciation.ChoiceId(source.DictionarySourceWord,WordReadings[i],i),StringComparison.OrdinalIgnoreCase))
                                {ipa=WordReadings[i];break;}
                        return;
                    }
                    var variants=WordReadings;
                    string wanted=Pronunciation.Key(ipa);
                    string preferred=variants.FirstOrDefault(v=>Pronunciation.Key(v)==wanted);
                    if(preferred==null && !wanted.Contains("ˈ"))
                        preferred=variants.FirstOrDefault(v=>Pronunciation.Key(v).Replace("ˈ","")==wanted);
                    if(preferred==null)preferred=variants.FirstOrDefault(v=>KeyForDisplay(v)==KeyForDisplay(ipa));
                    ipa=preferred ?? known;
                }
            }
            else ipa = null;
        }
        static string KeyForDisplay(string value)
        {
            return Pronunciation.Key(Pronunciation.EnglishDisplay(value)).Replace("ˈ","");
        }
        internal string[] DictionaryReadings()
        {
            if(WordReadings==null)return null;
            return WordReadings.OrderByDescending(v=>v==ipa).ToArray();
        }
    }
}

