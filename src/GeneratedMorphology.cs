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
            public FamilyWord[] related {get;set;}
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
            var related=new {type="array",items=example,maxItems=5};
            var piece=new {type="object",properties=new {kind=str,form=str,gloss=str,related=related},required=new[]{"kind","form","gloss","related"}};
            var list=new {type="array",items=piece};
            var schema=new {type="object",properties=new {word=str,parts=list,roots=list},required=new[]{"word","parts","roots"}};
            string instruction="Analyze the English word in the JSON data. For an obvious typo give its corrected spelling in word. "+
                "parts: meaningful modern prefix/base/suffix in order; form is the surface spelling, together spelling word exactly. "+
                "roots: only well-established historical roots or combining forms, kind root/combining. "+
                "For every piece in parts and roots include related: up to 5 distinct common English words sharing that base, affix or root in the same sense, most familiar first. "+
                "Exclude the analyzed word, synonyms without that morpheme, and mere spelling matches. Use fewer or [] when unsure. "+
                "Use brief Chinese glosses for all pieces and related words. Omit speculative splits; empty arrays are valid.";
            string input=new JavaScriptSerializer().Serialize(new {word=word});
            var answer=await ModelApi.Request(input,instruction,schema,profile,token,"AI 构词",false,
                " Return only JSON: {\"word\":\"…\",\"parts\":[{\"kind\":\"base\",\"form\":\"…\",\"gloss\":\"…\",\"related\":[{\"word\":\"…\",\"gloss\":\"…\"}]}],\"roots\":[]}.").ConfigureAwait(false);
            var lesson=Parse(word,answer.Text);
            lesson.Tokens=answer.Tokens;
            return lesson;
        }
        static InvalidOperationException Invalid()
        {
            return new InvalidOperationException("AI 返回的构词信息不完整或与单词不符。");
        }
        static string Form(string raw)
        {
            string form=(raw??"").Trim().ToLowerInvariant().Replace('’','\'').Replace('‐','-').Replace('‑','-').Trim('-');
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
            if(parts.Length>0 && (!parts.Any(p=>p.Kind=="词基") ||
                String.Concat(parts.Select(p=>p.Form.Replace("-","")))!=word.Replace("-","")))throw Invalid();
            return new MorphLesson{Input=input,Word=word,Parts=parts,Roots=roots};
        }
        static MorphPart Convert(Piece piece,bool historical,string word)
        {
            if(piece==null)throw Invalid();
            string kind;
            switch(piece.kind)
            {
                case "prefix":kind="前缀";break;
                case "suffix":kind="后缀";break;
                case "base":kind="词基";break;
                case "root":kind="词根";break;
                case "combining":kind="组合成分";break;
                default:throw Invalid();
            }
            if(historical!=(kind=="词根" || kind=="组合成分"))throw Invalid();
            string form=Form(piece.form),hint=(piece.gloss??"").Trim();
            if(hint.Length==0 || hint.Length>100 || hint.Any(Char.IsControl))throw Invalid();
            return new MorphPart{Form=kind=="前缀" ? form+"-" : kind=="后缀" ? "-"+form : form,Hint=hint,Kind=kind,
                GeneratedFamily=ReadFamily(piece.related,word)};
        }
        static FamilyWord[] ReadFamily(FamilyWord[] entries,string word)
        {
            if(entries==null)throw Invalid();
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase){word};
            var family=new List<FamilyWord>(5);
            foreach(var entry in entries)
            {
                if(entry==null)continue;
                string term=LanguageRouting.DictionaryTerm(entry.Word,"en");
                string gloss=(entry.Gloss??"").Trim();
                if(term==null || LanguageRouting.Recognize(term,"en","zh")!="en" ||
                    gloss.Length==0 || gloss.Length>100 || gloss.Any(Char.IsControl))continue;
                term=term.Replace('’','\'').Replace('‐','-').Replace('‑','-');
                if(!seen.Add(term))continue;
                family.Add(new FamilyWord{Word=term,Gloss=gloss});
                if(family.Count==5)break;
            }
            return family.ToArray();
        }
    }
}
