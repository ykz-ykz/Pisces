using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace Pisces
{
    internal sealed class MorphPart
    {
        public string Form,Hint,Kind;
        public string[] Members;
        public bool Restricted;
        public FamilyWord[] GeneratedFamily;
    }
    internal sealed class FamilyWord
    {
        public string Word,Gloss;
        public int Rank;
    }
    internal sealed class MorphLesson
    {
        public string Word,Input;
        public MorphPart[] Parts,Roots;
        internal Gemini.Usage Tokens;
        public string Context()
        {
            var pieces=Parts.Concat(Roots).Select(p=>p.Kind+" "+p.Form+(String.IsNullOrEmpty(p.Hint) ? "" : " ("+p.Hint+")"));
            return Word+": "+String.Join("; ",pieces);
        }
    }
    internal sealed class Morphology
    {
        static readonly Lazy<Morphology> bank=new Lazy<Morphology>(()=>new Morphology());
        internal static Morphology English { get { return bank.Value; } }
        readonly Dictionary<string,List<MorphPart>> rules=new Dictionary<string,List<MorphPart>>(StringComparer.Ordinal);
        readonly Dictionary<string,List<MorphPart>> roots=new Dictionary<string,List<MorphPart>>(StringComparer.Ordinal);
        readonly Dictionary<string,List<MorphPart>> atlasMembers=new Dictionary<string,List<MorphPart>>(StringComparer.Ordinal);
        readonly List<MorphPart> atlasParts=new List<MorphPart>();
        readonly Dictionary<string,List<string>> inflectedForms=new Dictionary<string,List<string>>(StringComparer.Ordinal);
        readonly Dictionary<string,KeyValuePair<string,MorphPart>> inflections=new Dictionary<string,KeyValuePair<string,MorphPart>>(StringComparer.Ordinal);
        readonly HashSet<string> stops=new HashSet<string>(StringComparer.Ordinal);
        readonly Dictionary<string,FamilyWord> glossary=new Dictionary<string,FamilyWord>(StringComparer.Ordinal);
        Morphology()
        {
            var assembly=typeof(Morphology).Assembly;
            using(var zip=new ZipArchive(assembly.GetManifestResourceStream("Pisces.Morph.Gloss"),ZipArchiveMode.Read))
            using(var lines=new StreamReader(zip.GetEntry("words.tsv").Open()))
            {
                string line;
                while((line=lines.ReadLine())!=null)
                {
                    var v=line.Split('\t');
                    glossary.Add(v[0],new FamilyWord {Word=v[0],Rank=Int32.Parse(v[1]),Gloss=v[2]});
                }
            }
            using(var lines=new StreamReader(assembly.GetManifestResourceStream("Pisces.Morph.Rules")))
            {
                string line;
                while((line=lines.ReadLine())!=null)
                {
                    if(line.Length==0 || line[0]=='#')continue;
                    var v=line.Split('\t');
                    if(v[0]=="B"){stops.UnionWith(v[1].Split(' '));continue;}
                    var members=v[3].Split(' ');
                    if(v[0]=="I")
                    {
                        var sense=rules[v[1]].Single(r=>r.Hint==v[2]);
                        foreach(string pair in members){
                            var item=pair.Split(':');
                            inflections.Add(item[0],new KeyValuePair<string,MorphPart>(item[1],sense));
                            List<string> forms;
                            if(!inflectedForms.TryGetValue(item[1],out forms))inflectedForms.Add(item[1],forms=new List<string>());
                            forms.Add(item[0]);
                        }
                        continue;
                    }
                    bool historical=v[0]=="R" || v[0]=="C" || v[0]=="H";
                    var part=new MorphPart {Form=v[1],Hint=v[2],Members=members,Restricted=v[0]=="S" || historical,
                        Kind=v[0]=="R" ? "词根" : v[0]=="C" ? "组合成分" : v[1].EndsWith("-",StringComparison.Ordinal) ? "前缀" : "后缀"};
                    if(historical){foreach(string word in members)Add(roots,word,part);}
                    else Add(rules,part.Form,part);
                    atlasParts.Add(part);
                    foreach(string word in members)Add(atlasMembers,word,part);
                }
            }
        }
        static void Add(Dictionary<string,List<MorphPart>> map,string key,MorphPart part)
        {
            List<MorphPart> list;
            if(!map.TryGetValue(key,out list))map.Add(key,list=new List<MorphPart>());
            list.Add(part);
        }
        MorphPart Rule(string form,string word,string pos)
        {
            List<MorphPart> options;
            if(!rules.TryGetValue(form,out options))return null;
            var named=options.FirstOrDefault(r=>Array.IndexOf(r.Members,word)>=0);
            if(named!=null)return named;
            if(form=="-ly" && pos=="R")return options[0];
            if(form=="un-" && pos=="J")return options[0];
            if(form=="-al" && (pos=="J" || pos=="N"))return options[pos=="J" ? 0 : 1];
            return options.FirstOrDefault(r=>!r.Restricted);
        }
        MorphPart Basis(string word)
        {
            FamilyWord entry;
            return new MorphPart {Form=word,Kind="词基",Hint=glossary.TryGetValue(word,out entry) ? entry.Gloss : null};
        }
        // Require an attested edge AND a transparent modern spelling change. In particular,
        // accepting a familiar ending by itself would incorrectly split words like "corner".
        static bool Transparent(string word,string basis,string form)
        {
            if(basis.Length<2 || basis.Length>=word.Length)return false;
            if(form.EndsWith("-",StringComparison.Ordinal))return word==form.TrimEnd('-')+basis || word==form+basis;
            string suffix=form.Substring(1);
            if(!word.EndsWith(suffix,StringComparison.Ordinal))return false;
            var stem=word.Substring(0,word.Length-suffix.Length);
            if(stem==basis || stem==basis+"-" || stem==basis+basis[basis.Length-1])return true;
            string shorter=basis.Substring(0,basis.Length-1);
            return (basis.EndsWith("y",StringComparison.Ordinal) && stem==shorter+"i") ||
                (basis.EndsWith("e",StringComparison.Ordinal) && stem==shorter);
        }
        List<MorphPart> Segment(MorphIndex index,string word,int depth)
        {
            var whole=new List<MorphPart>{Basis(word)};
            if(depth>=3 || stops.Contains(word))return whole;
            KeyValuePair<string,MorphPart> inflection;
            if(inflections.TryGetValue(word,out inflection))
            {
                var stems=Segment(index,inflection.Key,depth+1);
                stems.Add(inflection.Value);
                return stems;
            }
            List<MorphPart> found=null;
            if(index==null)return whole;
            foreach(int at in index.Parents(word))
            {
                string basis=index.Base(at),form=index.Form(at);
                var part=Rule(form,word,index.Pos(at));
                if(part==null || !Transparent(word,basis,form))continue;
                var candidate=Segment(index,basis,depth+1);
                candidate.Insert(part.Kind=="前缀" ? 0 : candidate.Count,part);
                if(found!=null && !found.Select(p=>p.Form+"|"+p.Hint).SequenceEqual(candidate.Select(p=>p.Form+"|"+p.Hint)))
                    return whole; // Competing readings (e.g. unlockable) need a sense-specific analysis.
                found=candidate;
            }
            return found ?? whole;
        }
        internal MorphLesson Analyze(MorphIndex index,string input)
        {
            string word=input.ToLowerInvariant();
            var parts=Segment(index,word,0);
            var historical=new List<MorphPart>();
            foreach(var key in new[]{word,parts.First(p=>p.Kind=="词基").Form}.Distinct()){
                List<MorphPart> known;
                if(roots.TryGetValue(key,out known))historical.AddRange(known);
            }
            if(parts.Count==1 && (historical.Count>0 || index==null || !index.Children(word).Any(w=>w!=word && !stops.Contains(w) && glossary.ContainsKey(w))))parts.Clear();
            return parts.Count==0 && historical.Count==0 ? null :
                new MorphLesson {Word=word,Parts=parts.ToArray(),Roots=historical.Distinct().ToArray()};
        }
        internal FamilyWord Entry(string word)
        {
            FamilyWord entry;
            return glossary.TryGetValue(word,out entry) ? entry : null;
        }
        internal IEnumerable<MorphPart> NamedParts(string word)
        {
            List<MorphPart> parts;
            return atlasMembers.TryGetValue(word,out parts) ? (IEnumerable<MorphPart>)parts : Enumerable.Empty<MorphPart>();
        }
        internal IEnumerable<MorphPart> AllParts {get{return atlasParts;}}
        // A base can be attested even when we cannot assign a particular sense to the affix.
        internal string AttestedBase(MorphIndex index,string word)
        {
            if(index==null || stops.Contains(word))return null;
            string found=null;
            foreach(int edge in index.Parents(word)){
                string basis=index.Base(edge),form=index.Form(edge);
                if(!rules.ContainsKey(form)||!Transparent(word,basis,form))continue;
                if(found!=null && found!=basis)return null;
                found=basis;
            }
            return found!=null && glossary.ContainsKey(found)?found:null;
        }
        IEnumerable<string> AttestedExamples(MorphIndex index,MorphPart part)
        {
            if(index==null)yield break;
            foreach(int edge in index.AffixEdges(part.Form)){
                string word=index.Derived(edge);
                if(glossary.ContainsKey(word) && !stops.Contains(word) && Rule(part.Form,word,index.Pos(edge))==part &&
                    Transparent(word,index.Base(edge),part.Form))yield return word;
            }
        }
        internal FamilyWord[] Related(MorphIndex index,string word,MorphPart part,int limit=5,bool includeInflections=false)
        {
            var result=new List<FamilyWord>();
            var seen=new HashSet<string>(StringComparer.Ordinal){word};
            Action<string> take=w=>{
                FamilyWord item;
                if(result.Count<limit && seen.Add(w) && glossary.TryGetValue(w,out item))result.Add(item);
            };
            if(part.Members!=null)foreach(string w in part.Members)take(w);
            if(result.Count==limit)return result.ToArray();
            bool basis=part.Kind=="词基";
            string key=part.Form;
            // Only these restricted senses have a part-of-speech rule in Rule().
            // Historical roots and the other closed lists keep their attested members.
            bool expandSense=includeInflections && part.Restricted &&
                (key=="-ly"||key=="-al"||key=="un-") && rules.ContainsKey(key) && rules[key].Contains(part);
            if(part.Restricted && !expandSense)return result.ToArray();
            if(basis)take(key);
            List<string> forms;
            var rest=index==null ? Enumerable.Empty<string>() : basis ? index.Children(key) :
                expandSense ? AttestedExamples(index,part) : index.WithAffix(key);
            foreach(var item in rest.Where(w=>!stops.Contains(w) && glossary.ContainsKey(w) && !seen.Contains(w))
                .Distinct().Select(w=>glossary[w]).OrderBy(w=>w.Rank).ThenBy(w=>w.Word,StringComparer.Ordinal))
            {
                take(item.Word);
                if(result.Count==limit)break;
            }
            if(includeInflections && basis && inflectedForms.TryGetValue(key,out forms))foreach(string w in forms)take(w);
            return result.ToArray();
        }
    }
}
