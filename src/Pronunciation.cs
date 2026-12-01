using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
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
        // Read just one initial-letter bucket, without keeping a dictionary resident in the tray.
        public static string Lookup(string text)
        {
            var match = Regex.Match(text.Trim(), @"^[\p{P}\s]*?([a-zA-Z]+(?:['’\-][a-zA-Z]+)*)[\p{P}\s]*$");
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
