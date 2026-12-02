using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal static class GeneratedMorphology
    {
        sealed class Piece
        {
            public string kind {get;set;}
            public string form {get;set;}
            public string gloss {get;set;}
            public object[] related {get;set;}
        }
        sealed class Analysis
        {
            public string word {get;set;}
            public Piece[] parts {get;set;}
            public Piece[] roots {get;set;}
        }
        internal static async Task<MorphLesson> Generate(string word,ApiProfile profile,CancellationToken token)
        {
            var str=new {type="string"};
            var example=new {type="object",properties=new {word=str,gloss=str},required=new[]{"word","gloss"}};
            var related=new {type="array",items=example,maxItems=4};
            var piece=new {type="object",properties=new {kind=str,form=str,gloss=str,related=related},required=new[]{"kind","form","gloss","related"}};
            var list=new {type="array",items=piece};
            var schema=new {type="object",properties=new {word=str,parts=list,roots=list},required=new[]{"word","parts","roots"}};
            string instruction="Analyze the English word in the JSON data. Correct an obvious typo in word. "+
                "parts: meaningful modern morphemes in order (kind: prefix, base, suffix); use standard dictionary forms for base and affixes (e.g. compatible + -ity, happy + -ly, run + -ing). "+
                "roots: only well-established historical roots or combining forms (kind: root or combining). "+
                "For each piece in parts and roots include related: up to 4 distinct common English words sharing that morpheme in the same sense, most familiar first (exclude the analyzed word; [] if unsure). "+
                "Use brief Chinese glosses for all pieces and related words. Omit speculative splits; empty arrays [] are valid.";
            string format=" Return ONLY raw JSON (no markdown): {\"word\":\"…\",\"parts\":[{\"kind\":\"prefix|base|suffix\",\"form\":\"…\",\"gloss\":\"…\",\"related\":[{\"word\":\"…\",\"gloss\":\"…\"}]}],\"roots\":[{\"kind\":\"root|combining\",\"form\":\"…\",\"gloss\":\"…\",\"related\":[{\"word\":\"…\",\"gloss\":\"…\"}]}]}.";
            string input=new JavaScriptSerializer().Serialize(new {word=word});
            Gemini.Usage previous=null;
            for(;;)
            {
                var answer=await ModelApi.RequestLight(input,instruction,schema,profile,token,previous==null?"AI 构词":"AI 构词 · 自动重试",false,format).ConfigureAwait(false);
                try
                {
                    var lesson=Parse(word,answer.Text);
                    lesson.Tokens=Gemini.Usage.Combine(previous,answer.Tokens);
                    return lesson;
                }
                catch(InvalidOperationException ex)
                {
                    if(previous!=null){ex.Data[typeof(Gemini.Usage)]=Gemini.Usage.Combine(previous,answer.Tokens);throw;}
                    previous=answer.Tokens;
                    instruction+=" Return valid JSON matching the exact schema and kind values only.";
                }
            }
        }
        static InvalidOperationException Invalid()
        {
            return new InvalidOperationException("AI 返回的构词信息不完整或与单词不符。");
        }
        static string Form(string raw,bool allowVariants=false)
        {
            string clean=(raw??"").Trim().ToLowerInvariant().Replace('’','\'').Replace('‐','-').Replace('‑','-');
            if(allowVariants && clean.IndexOf('/')>=0)
            {
                var items=clean.Split('/').Select(s=>Form(s,false)).Distinct().ToArray();
                if(items.Length==0 || items.Length>3)throw Invalid();
                return String.Join(" / ",items);
            }
            string form=clean.Trim('-');
            if(form.Length>80 || !Regex.IsMatch(form,@"\A\p{L}[\p{L}\p{M}]*(?:[-']\p{L}[\p{L}\p{M}]*)*\z"))throw Invalid();
            return form;
        }
        // Accept a nearby correction, never an analysis of an unrelated replacement word.
        static int Distance(string left,string right)
        {
            int[,] d=new int[left.Length+1,right.Length+1];
            for(int i=0;i<=left.Length;i++)d[i,0]=i;
            for(int j=0;j<=right.Length;j++)d[0,j]=j;
            for(int i=1;i<=left.Length;i++)for(int j=1;j<=right.Length;j++)
            {
                d[i,j]=Math.Min(Math.Min(d[i-1,j],d[i,j-1])+1,d[i-1,j-1]+(left[i-1]==right[j-1] ? 0 : 1));
                if(i>1 && j>1 && left[i-1]==right[j-2] && left[i-2]==right[j-1])
                    d[i,j]=Math.Min(d[i,j],d[i-2,j-2]+1);
            }
            return d[left.Length,right.Length];
        }
        internal static MorphLesson Parse(string input,string json)
        {
            Analysis data;
            try{data=new JavaScriptSerializer().Deserialize<Analysis>(json);}
            catch(ArgumentException){throw Invalid();}
            catch(InvalidOperationException){throw Invalid();}
            if(data==null || data.parts==null || data.roots==null || data.parts.Length>10 || data.roots.Length>6)throw Invalid();
            string source=Form(input),word=Form(data.word);
            if(Distance(source,word)>(source.Length>=7 ? 2 : 1))throw Invalid();
            var parts=data.parts.Select(p=>Convert(p,false,word)).ToArray();
            var roots=data.roots.Select(p=>Convert(p,true,word)).ToArray();
            if(parts.Length>0)
            {
                if(!parts.Any(p=>p.Kind=="词基"))throw Invalid();
                string combined=String.Concat(parts.Select(p=>p.Form.Replace("-","")));
                string target=word.Replace("-","");
                int dist=Distance(combined,target),maxLen=Math.Max(combined.Length,target.Length);
                int allowed=Math.Max(2,(parts.Length-1)*2+(maxLen>=10 ? 1 : 0));
                if(dist>allowed || dist*2>maxLen)throw Invalid();
            }
            return new MorphLesson{Input=input,Word=word,Parts=parts,Roots=roots};
        }
        static MorphPart Convert(Piece piece,bool historical,string word)
        {
            if(piece==null)throw Invalid();
            string kind;
            switch((piece.kind??"").Trim().ToLowerInvariant())
            {
                case "prefix":kind="前缀";break;
                case "suffix":kind="后缀";break;
                case "base":kind="词基";break;
                case "root":kind="词根";break;
                case "combining":kind="组合成分";break;
                default:throw Invalid();
            }
            if(historical!=(kind=="词根" || kind=="组合成分"))throw Invalid();
            string raw=(piece.form??"").Trim();
            string form=Form(raw,historical);
            string hint=(piece.gloss??"").Trim();
            if(hint.Length==0 || hint.Length>100 || hint.Any(Char.IsControl))throw Invalid();
            string display=kind=="前缀" ? form+"-" : kind=="后缀" ? "-"+form :
                kind=="组合成分" && !form.Contains("/") ? (raw.StartsWith("-",StringComparison.Ordinal) ? "-"+form : raw.EndsWith("-",StringComparison.Ordinal) ? form+"-" : form) : form;
            return new MorphPart{Form=display,Hint=hint,Kind=kind,GeneratedFamily=ReadFamily(piece.related,word)};
        }
        static string Field(IDictionary<string,object> map,string name)
        {
            foreach(var pair in map)
                if(String.Equals(pair.Key,name,StringComparison.OrdinalIgnoreCase))return pair.Value as string;
            return null;
        }
        static FamilyWord[] ReadFamily(object[] entries,string word)
        {
            if(entries==null)return new FamilyWord[0];
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){word};
            var family=new List<FamilyWord>(5);
            foreach(var entry in entries)
            {
                string rawWord=null,rawGloss=null;
                var map=entry as IDictionary<string,object>;
                if(map!=null) { rawWord=Field(map,"word"); rawGloss=Field(map,"gloss"); }
                else if(entry is string) { rawWord=(string)entry; }
                else continue;
                string term=LanguageRouting.DictionaryTerm(rawWord,"en");
                if(term==null || LanguageRouting.Recognize(term,"en","zh")!="en")continue;
                term=term.Replace('’','\'').Replace('‐','-').Replace('‑','-');
                string gloss=(rawGloss??"").Trim();
                if(gloss.Length==0)
                {
                    var known=Morphology.English.Entry(term.ToLowerInvariant());
                    if(known!=null && !String.IsNullOrWhiteSpace(known.Gloss))gloss=known.Gloss;
                }
                if(gloss.Length==0 || gloss.Length>100 || gloss.Any(Char.IsControl))continue;
                if(!seen.Add(term))continue;
                family.Add(new FamilyWord{Word=term,Gloss=gloss});
                if(family.Count==5)break;
            }
            return family.ToArray();
        }
    }
}
