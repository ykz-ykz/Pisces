using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Pisces
{
    internal sealed class DictionarySense
    {
        public string pos { get; set; }
        public string meaning { get; set; }
    }

    internal sealed class DictionaryEntry
    {
        public string ipa { get; set; }
        public DictionarySense[] senses { get; set; }
        internal readonly Dictionary<string,string> ReadingLabels=new Dictionary<string,string>();
        internal string Model;
        internal Gemini.Usage Tokens;

        static string CleanIpa(string line,string word)
        {
            string s=line.Trim().Trim('*','`','_').Trim();
            if(s.Length==0 || s.IndexOfAny(new[]{'|','｜'})>=0)return null;
            if(!String.IsNullOrEmpty(word) && s.StartsWith(word,StringComparison.OrdinalIgnoreCase) &&
                s.Length>word.Length && (Char.IsWhiteSpace(s[word.Length]) || s[word.Length]==':' || s[word.Length]=='：'))
                s=s.Substring(word.Length).TrimStart(' ',':','：');
            s=Regex.Replace(s,@"^(?:US\s+|UK\s+)?(?:IPA|音标)\s*[:：]\s*","",RegexOptions.IgnoreCase).Trim('*','`','_',' ');
            if(Regex.IsMatch(s,@"\A/[^/\r\n]+/\z"))return s;
            if(Regex.IsMatch(s,@"\A\[[^\[\]\r\n]+\]\z"))return "/"+s.Substring(1,s.Length-2)+"/";
            return null;
        }
        static string CleanPos(string raw,string word)
        {
            string pos=Regex.Replace(raw.Trim(),@"^(?:[-*•+]\s*|\d+[.)、]\s*)+","");
            pos=pos.Trim('*','`','_',' ');
            if(!String.IsNullOrEmpty(word) && pos.StartsWith(word,StringComparison.OrdinalIgnoreCase) &&
                pos.Length>word.Length && (Char.IsWhiteSpace(pos[word.Length]) || pos[word.Length]==':' || pos[word.Length]=='：' || pos[word.Length]=='(' || pos[word.Length]=='（'))
                pos=pos.Substring(word.Length).TrimStart(' ',':','：');
            pos=pos.Trim('*','`','_',' ',':','：');
            if(pos.Length>2 && ((pos[0]=='(' && pos[pos.Length-1]==')') || (pos[0]=='（' && pos[pos.Length-1]=='）')))
                pos=pos.Substring(1,pos.Length-2).Trim();
            if(pos.Length==0 || pos.Length>24 || pos.IndexOf(':')>=0 || pos.IndexOf('：')>=0)return null;
            return pos;
        }
        internal static DictionaryEntry Parse(string text,string knownIpa,string word,string[] variants)
        {
            var entry=new DictionaryEntry();
            var rows=new List<DictionarySense>();
            bool matchedWord=false;
            foreach(string raw in text.Split('\n'))
            {
                string line=raw.Trim();
                if(line.Length==0 || line.StartsWith("```",StringComparison.Ordinal))continue;
                if(knownIpa==null)
                {
                    string ipa=CleanIpa(line,word);
                    if(ipa!=null) { knownIpa=ipa; continue; }
                }
                int split=line.IndexOfAny(new[]{'|','｜'});
                if(split<=0) continue;
                if(line.StartsWith("@",StringComparison.Ordinal))
                {
                    string label=line.Substring(split+1).Trim();
                    if(split==1)
                    {
                        if(!String.Equals(label.Replace('’','\''),word.Replace('’','\''),StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("模型返回的词条与所选词不一致。");
                        matchedWord=true;
                        continue;
                    }
                    int number;
                    if(variants!=null && Int32.TryParse(line.Substring(1,split-1),out number) && number>=1 &&
                        number<=variants.Length && label.Length>0 && label.Length<=64)
                        entry.ReadingLabels[variants[number-1]]=label;
                    continue;
                }
                string pos=CleanPos(line.Substring(0,split),word);
                string gloss=line.Substring(split+1).Trim().Trim('*','`').Trim().TrimEnd('；','。');
                if(pos!=null && gloss.Length>0) rows.Add(new DictionarySense { pos=pos, meaning=gloss });
            }
            if(!matchedWord || knownIpa==null || rows.Count==0) throw new InvalidOperationException("模型返回的词条不完整。");
            entry.ipa=knownIpa;
            entry.senses=rows.GroupBy(s=>new { s.pos,s.meaning }).Select(g=>g.First()).Take(6).ToArray();
            return entry;
        }
    }

    internal sealed class DictionaryExample
    {
        public string Sentence { get; set; }
        public string Translation { get; set; }
    }

    internal sealed class SenseExamples
    {
        public DictionaryExample[] Items { get; set; }
        internal string Model;
        internal Gemini.Usage Tokens;

        internal static DictionaryExample[] Parse(string text,int count)
        {
            var items=new List<DictionaryExample>();
            foreach(string raw in (text??"").Split('\n'))
            {
                string line=raw.Trim();
                if(line.Length==0 || line.StartsWith("```",StringComparison.Ordinal))continue;
                int split=line.IndexOfAny(new[]{'|','｜'});
                if(split<=0)continue;
                string sentence=Regex.Replace(line.Substring(0,split).Trim(),@"^(?:[-*•+]\s*|\d+[.)、]\s*)+","").Trim();
                string translation=line.Substring(split+1).Trim().Trim('*','`').Trim();
                if(sentence.Length>0 && translation.Length>0)
                    items.Add(new DictionaryExample { Sentence=sentence, Translation=translation });
                if(items.Count==count)break;
            }
            if(items.Count==0)throw new InvalidOperationException("模型返回的例句格式不完整。");
            return items.ToArray();
        }
    }
}
