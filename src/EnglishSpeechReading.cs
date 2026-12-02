using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

namespace Pisces
{
    internal sealed class EnglishSpeechReading
    {
        internal readonly string Word,Ipa;
        readonly string[] variants;
        internal EnglishSpeechReading(string word,string ipa,string[] variants)
        {Word=word;Ipa=ipa;this.variants=variants;}

        internal static EnglishSpeechReading Selected(Reading source)
        {
            if(source.SecondLanguage!="en" || source.Result.WordReadings==null ||
                !source.Result.WordReadings.Contains(source.Result.ipa))return null;
            string word=source.DictionaryWord;
            return word==null ? null : new EnglishSpeechReading(word,source.Result.ipa,source.Result.WordReadings);
        }

        static string Phones(string ipa)
        {
            return Pronunciation.Key(ipa).Trim('/').Replace("ˈ","").Replace("ˌ","").Replace("ɫ","l");
        }
        internal bool DistinctPhones
        { get {string target=Phones(Ipa);return variants.Count(v=>Phones(v)==target)==1;} }

        // Beth reports ARPAbet phones. Reject unknown phones and ambiguous stress-only variants.
        static readonly Dictionary<string,string> arpabet=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {"aa","ɑ"},{"ae","æ"},{"ah","ʌ"},{"ao","ɔ"},{"aw","aʊ"},{"ax","ə"},{"ay","aɪ"},{"eh","ɛ"},
            {"er","ər"},{"axr","ər"},{"ey","eɪ"},{"ih","ɪ"},{"iy","i"},{"ow","oʊ"},{"oy","ɔɪ"},
            {"uh","ʊ"},{"uw","u"},{"b","b"},{"ch","tʃ"},{"d","d"},{"dh","ð"},{"f","f"},{"g","g"},
            {"hh","h"},{"jh","dʒ"},{"k","k"},{"l","l"},{"m","m"},{"n","n"},{"ng","ŋ"},{"p","p"},
            {"r","r"},{"s","s"},{"sh","ʃ"},{"t","t"},{"th","θ"},{"v","v"},{"w","w"},{"y","j"},{"z","z"},{"zh","ʒ"}
        };
        internal bool MatchesPhones(IEnumerable<string> reported)
        {
            var value=new StringBuilder();
            foreach(var item in reported)
            {
                string phone;
                if(item==null || !arpabet.TryGetValue(item.TrimEnd('0','1','2'),out phone))return false;
                value.Append(phone);
            }
            return DistinctPhones && Phones(Ipa)==value.ToString();
        }
        // Keep only unambiguous spellings that can actually resolve a dictionary variant.
        static readonly Lazy<Dictionary<string,string>> aliases=new Lazy<Dictionary<string,string>>(BuildAliases);
        static Dictionary<string,string> BuildAliases()
        {
            var result=new Dictionary<string,string>(StringComparer.Ordinal);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Pisces.IPA"))
            using(var archive=new ZipArchive(stream,ZipArchiveMode.Read))
            {
                for(int pass=0;pass<2;pass++)
                    foreach(var bucket in archive.Entries)
                        using(var reader=new StreamReader(bucket.Open()))
                        {
                            string line;
                            while((line=reader.ReadLine())!=null)
                            {
                                int tab=line.IndexOf('\t');if(tab<1)continue;
                                string ipa=line.Substring(tab+1);
                                if(pass==0)
                                {
                                    if(ipa.Contains(", "))foreach(var v in Pronunciation.SplitVariants(ipa))result[v]=null;
                                    continue;
                                }
                                string previous;
                                if(!result.TryGetValue(ipa,out previous))continue;
                                string word=line.Substring(0,tab);
                                if(word.Any(c=>c<'a' || c>'z'))continue;
                                if(previous==null || word.Length<previous.Length ||
                                    word.Length==previous.Length && String.CompareOrdinal(word,previous)<0)result[ipa]=word;
                            }
                        }
            }
            return result;
        }
        internal string SynthesisWord()
        {
            string alias;
            return aliases.Value.TryGetValue(Ipa,out alias) && alias!=null ? alias : Word;
        }
        internal string WindowsIpa { get {return Ipa.Trim('/').Replace("ɫ","l").Replace("ɡ","g");} }
    }
}
