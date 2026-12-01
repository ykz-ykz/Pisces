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
        internal string Model;
        internal Gemini.Usage Tokens;

        internal static DictionaryEntry Parse(string text,string knownIpa)
        {
            var rows=new List<DictionarySense>();
            foreach(string raw in text.Split('\n'))
            {
                string line=raw.Trim();
                if(knownIpa==null && Regex.IsMatch(line,@"\A/[^/\r\n]+/\z")) { knownIpa=line; continue; }
                int split=line.IndexOfAny(new[]{'|','｜'});
                if(split<=0) continue;
                string pos=line.Substring(0,split).Trim();
                string gloss=line.Substring(split+1).Trim().TrimEnd('；','。');
                if(pos.Length>0 && gloss.Length>0) rows.Add(new DictionarySense { pos=pos, meaning=gloss });
            }
            if(knownIpa==null || rows.Count==0) throw new InvalidOperationException("模型返回的词条不完整。");
            return new DictionaryEntry { ipa=knownIpa, senses=rows.GroupBy(s=>new { s.pos,s.meaning })
                .Select(g=>g.First()).Take(6).ToArray() };
        }
    }
}
