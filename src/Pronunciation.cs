using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Pisces
{
    internal static class Pronunciation
    {
        // Index just the variant spellings from the existing compressed dictionary, on a translator worker.
        static readonly Lazy<HashSet<string>> variantWords=new Lazy<HashSet<string>>(delegate {
            var words=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Pisces.IPA"))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
                foreach(var entry in zip.Entries)
                    using(var reader=new StreamReader(entry.Open()))
                    {
                        string line;
                        while((line=reader.ReadLine())!=null)
                            if(line.IndexOf(", /",StringComparison.Ordinal)>0)words.Add(line.Substring(0,line.IndexOf('\t')));
                    }
            // The English front-end already models these strong/weak function-word pairs in context.
            words.ExceptWith(new[]{"a","an","the","and","or","to","of","for","are","is","was","were","have","has","had","can","as","at","that"});
            return words;
        });
        internal static bool HasVariants(string text)
        {
            foreach(Match token in Regex.Matches(text,@"[A-Za-z]+(?:['’\-][A-Za-z]+)*"))
                if(variantWords.Value.Contains(token.Value.Replace('’','\'')))return true;
            return false;
        }
        internal static string Key(string ipa)
        {
            return (ipa??"").Replace("ː","").Replace(".","").Replace("ɹ","r").Replace("ɡ","g")
                .Replace("ɝ","ər").Replace("ɚ","ər").Replace("ɜr","ər");
        }
        internal static string[] SplitVariants(string known)
        {
            return known!=null && known.Contains(", ") ? known.Split(new[]{", "},StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal).ToArray() : null;
        }
        // Learner-facing English notation only. The scorer keeps the lexicon's original phones.
        static readonly Regex nuclei=new Regex(@"aɪ|aʊ|eɪ|oʊ|ɔɪ|[aeiouæɑɒɔəɛɜɝɚɪʊʌɐ]|[̩]",RegexOptions.Compiled);
        internal static bool OneSyllable(string phones){return nuclei.Matches(phones).Count==1;}
        internal static string DisplaySound(string sound,bool single)
        {
            string value=sound.Replace("ɹ","r").Replace("ɫ","l").Replace("ɛ","e");
            return single ? Regex.Replace(value,"i(?!ː)","iː") : value;
        }
        internal static string EnglishDisplay(string ipa)
        {
            return ipa==null ? null : Regex.Replace(ipa,@"/([^/]+)/",m=>"/"+Regex.Replace(m.Groups[1].Value,@"\S+",w=>{
                bool single=OneSyllable(w.Value);
                return DisplaySound(single ? w.Value.TrimStart('ˈ','ˌ') : w.Value,single);
            })+"/");
        }
        internal static string Numbered(string[] variants)
        {
            return String.Join(" ",variants.Select((v,i)=>(i+1)+"="+EnglishDisplay(v)));
        }
        // The lexicon contains sounds but no form labels. Use grammatical IDs where
        // these spellings actually have both readings; the order of entries is arbitrary.
        static bool ReadInflection(string word)
        {
            return String.Equals(word,"read",StringComparison.OrdinalIgnoreCase) || String.Equals(word,"misread",StringComparison.OrdinalIgnoreCase);
        }
        internal static string VerbForm(string word,string before,string after)
        {
            if(!ReadInflection(word))return null;
            string left=(before??"").TrimEnd(),right=(after??"").TrimStart();
            const RegexOptions english=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
            if(String.Equals(word,"read",StringComparison.OrdinalIgnoreCase) &&
                Regex.IsMatch(left,@"\b(?:have|has|had)$",english) &&
                Regex.IsMatch(right,@"^(?:access|permissions?)(?:[.!?,;:]|$|\s+to\b)"))return "base";
            // The ambiguous contraction 'd (had/would) deliberately falls through.
            if(Regex.IsMatch(left,@"(?:\b(?:will|shall|can|could|may|might|must|should|would|do|does|did)(?:\s+not)?|['’]ll|\b(?:won|can|couldn|wouldn|shouldn|didn|doesn|don)['’]t)$",english))
                return "base";
            if(Regex.IsMatch(left,@"(?:\b(?:have|has|had)(?:\s+not)?|\b(?:haven|hasn|hadn)['’]t|['’]ve)(?:\s+(?:already|just|never|ever|recently))?$",english) &&
                Regex.IsMatch(right,@"^(?:it|them|him|her|me|us|this|that|these|those|the|a|an|my|your|our|his|their)\b",english))
                return "past";
            return null;
        }
        internal static string ChoiceId(string word,string ipa,int index)
        {
            if(ReadInflection(word))
            {
                string key=Key(ipa).Replace("ˈ","").Replace("ˌ","");
                if(key.EndsWith("rɛd/",StringComparison.Ordinal))return "past";
                if(key.EndsWith("rid/",StringComparison.Ordinal))return "base";
            }
            return (index+1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        internal static string Choices(string word,string[] variants)
        {
            return String.Join(", ",variants.Select((v,i)=>{
                string id=ChoiceId(word,v,i);
                if(id=="past")return "past (past tense or past participle)";
                if(id=="base")return "base (infinitive, present or noun modifier)";
                return id+"="+EnglishDisplay(v);
            }));
        }
        internal static string FormLabel(string word,string ipa,string language)
        {
            var id=ChoiceId(word,ipa,0);
            if(id=="past")return language=="zh" ? "过去式、过去分词" : language=="en" ? "past tense, past participle" : null;
            if(id=="base")return language=="zh" ? "原形、一般现在时" : language=="en" ? "base form, present tense" : null;
            return null;
        }
        // Read just one initial-letter bucket, without keeping a dictionary resident in the tray.
        public static string Lookup(string text)
        {
            var match = Regex.Match(LanguageRouting.TrimTermEdges(text), @"^[\p{P}\s]*?([a-zA-Z]+(?:['’\-][a-zA-Z]+)*)[\p{P}\s]*$");
            if (!match.Success) return null;
            string word = match.Groups[1].Value.ToLowerInvariant().Replace('’', '\'');
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pisces.IPA"))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            using (var reader = new StreamReader(zip.GetEntry(word.Substring(0,1)).Open()))
            {
                string prefix = word + "\t", entry;
                while ((entry = reader.ReadLine()) != null)
                    if (entry.StartsWith(prefix, StringComparison.Ordinal)) return entry.Substring(prefix.Length);
            }
            return null;
        }
    }
}
