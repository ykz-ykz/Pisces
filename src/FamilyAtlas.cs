using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Pisces
{
    // A single map owns its generated overlay. The immutable English index and glossary are shared.
    internal sealed class FamilyAtlas
    {
        internal sealed class Term
        {
            internal string Key,Text,Gloss,Kind;
            internal MorphPart Part;
        }
        internal sealed class Link
        {
            internal Term To;
            internal string Role,Via;
            internal bool Generated;
        }
        internal sealed class Item
        {
            internal Term Term;
            internal Link Edge;
            internal string Parent;
            internal int Level,Slot;
        }
        internal sealed class View
        {
            internal readonly List<Item> Items=new List<Item>(12);
            internal int Pages,Page,Branches;
            internal bool Wide;
        }
        internal sealed class Context
        {
            internal string[] Preferred=new string[0], Seen=new string[0];
            internal bool Junction;
        }
        readonly Morphology bank;
        readonly MorphIndex index;
        readonly Dictionary<string,List<Link>> overlay=new Dictionary<string,List<Link>>();
        readonly Dictionary<string,string> aiGloss=new Dictionary<string,string>();
        readonly Dictionary<string,List<Link>> displayedLinks=new Dictionary<string,List<Link>>();
        readonly Dictionary<string,Link[]> cache=new Dictionary<string,Link[]>();
        readonly Dictionary<string,FamilyWord[]> families=new Dictionary<string,FamilyWord[]>();
        internal readonly Term Start;
        static string Normal(string text)
        {
            return (text??"").Trim().Replace('’','\'').Replace('‐','-').Replace('‑','-').ToLowerInvariant();
        }
        internal FamilyAtlas(string word,string gloss,MorphIndex index,MorphLesson ai)
        {
            this.index=index;bank=Morphology.English;
            Start=Word(ai!=null ? ai.Word : word);
            if(!String.IsNullOrWhiteSpace(gloss) && (ai==null || Normal(ai.Word)==Normal(word)))Start.Gloss=gloss;
            if(ai==null)return;
            var local=bank.Analyze(index,ai.Word);
            var known=(local==null ? Enumerable.Empty<MorphPart>() : local.Parts.Concat(local.Roots)).Concat(bank.NamedParts(Start.Key)).ToArray();
            foreach(var p in ai.Parts.Concat(ai.Roots)){
                var examples=p.GeneratedFamily??new FamilyWord[0];
                var matches=known.Concat(examples.SelectMany(w=>bank.NamedParts(Normal(w.Word))))
                    .Where(k=>k.Kind==p.Kind && MatchesForm(k.Form,p.Form)).Distinct().ToArray();
                var match=matches.OrderByDescending(k=>(k.Members??new string[0]).Count(w=>examples.Any(e=>Normal(e.Word)==w))).FirstOrDefault();
                if(match==null){
                    var senses=bank.AllParts.Where(k=>k.Kind==p.Kind && MatchesForm(k.Form,p.Form)).ToArray();
                    match=senses.FirstOrDefault(k=>k.Hint==p.Hint)??(senses.Length==1?senses[0]:null);
                }
                // A generated sense which cannot be matched must not collect homographic affixes.
                var part=Part(match??new MorphPart{Kind=p.Kind,Form=p.Form,Hint=p.Hint,Restricted=true});
                part.Gloss=p.Hint;aiGloss[part.Key]=p.Hint;
                AddPair(Start,part,p.Kind,"例词");
                foreach(var item in examples){
                    var related=Word(item.Word);
                    if(!aiGloss.ContainsKey(related.Key))aiGloss[related.Key]=item.Gloss;
                    AddPair(part,related,"例词",p.Kind);
                }
            }
        }
        static bool MatchesForm(string a,string b)
        {
            var left=Normal(a).Trim('-');var right=Normal(b).Trim('-');
            return left==right || left.Split('/').Any(x=>x.Trim()==right);
        }
        Term Word(string text)
        {
            string key=Normal(text);
            var entry=bank.Entry(key);
            return new Term{Key=key,Text=key,Gloss=entry==null?null:entry.Gloss};
        }
        Term Part(MorphPart p)
        {
            if(p.Kind=="词基"){var b=Word(p.Form);if(b.Gloss==null)b.Gloss=p.Hint;return b;}
            return new Term{Key=p.Kind+"|"+Normal(p.Form)+(p.Restricted?"|"+p.Hint:""),Text=p.Form,Gloss=p.Hint,Kind=p.Kind,Part=p};
        }
        internal string Gloss(Term t){
            string value;
            if(aiGloss.TryGetValue(t.Key,out value))return value;
            return t.Key==Start.Key && !String.IsNullOrWhiteSpace(Start.Gloss)?Start.Gloss:t.Gloss??"";
        }
        void AddPair(Term a,Term b,string ab,string ba)
        {
            if(a.Key==b.Key)return;
            AddOverlay(a.Key,new Link{To=b,Role=ab,Generated=true});
            AddOverlay(b.Key,new Link{To=a,Role=ba,Generated=true});
        }
        void AddOverlay(string key,Link link)
        {
            List<Link> list;
            if(!overlay.TryGetValue(key,out list))overlay.Add(key,list=new List<Link>());
            if(!list.Any(x=>x.To.Key==link.To.Key))list.Add(link);
        }
        FamilyWord[] Family(Term term)
        {
            FamilyWord[] list;
            if(families.TryGetValue(term.Key,out list))return list;
            var part=term.Part??new MorphPart{Form=term.Text,Kind="词基"};
            list=bank.Related(index,term.Key,part,Int32.MaxValue,true);
            if(families.Count>=96)families.Clear();
            return families[term.Key]=list;
        }
        Link[] Neighbors(Term t,bool basis)
        {
            var key=(basis?"b:":"w:")+t.Key;Link[] saved;
            if(cache.TryGetValue(key,out saved))return saved;
            var result=new List<Link>();List<Link> additions;
            if(overlay.TryGetValue(t.Key,out additions))result.AddRange(additions);
            var seen=new HashSet<string>(result.Select(r=>r.To.Key)){t.Key};
            Action<Term,string> add=(node,role)=>{
                if(seen.Add(node.Key))result.Add(new Link{To=node,Role=role});
            };
            Action addFamily=delegate{
                foreach(var w in Family(t)){
                    var child=new Term{Key=w.Word,Text=w.Word,Gloss=w.Gloss};
                    add(child,t.Part==null?"相关词":"例词");
                }
            };
            if(t.Part!=null)addFamily();
            else{
                if(basis)addFamily();
                var lesson=bank.Analyze(index,t.Key);
                var parts=lesson==null?Enumerable.Empty<MorphPart>():lesson.Parts.Concat(lesson.Roots);
                foreach(var p in parts.Concat(bank.NamedParts(t.Key)))add(Part(p),p.Kind);
                if(!basis)addFamily();
                string parent=bank.AttestedBase(index,t.Key);
                if(parent!=null && !seen.Contains(parent))add(Word(parent),"词基");
            }
            List<Link> extra;
            if(displayedLinks.TryGetValue(t.Key,out extra))
                foreach(var link in extra)if(seen.Add(link.To.Key))result.Add(link);
            if(cache.Count>=144)cache.Clear();
            return cache[key]=result.ToArray();
        }
        static IEnumerable<Link> Prefer(IEnumerable<Link> source,string[] preference)
        {
            if(preference.Length==0)return source;
            return source.OrderBy(r=>{int i=Array.IndexOf(preference,r.To.Key);return i<0?Int32.MaxValue:i;});
        }
        IEnumerable<Link> Children(Link parent,HashSet<string> excluded)
        {
            var links=Neighbors(parent.To,parent.Role=="词基");
            foreach(var link in links)if(!excluded.Contains(link.To.Key) && (link.To.Part==null || link.Generated))yield return link;
            if(parent.To.Part==null && parent.Role!="词基"){
                foreach(var b in links.Where(x=>x.Role=="词基" && x.To.Key!=parent.To.Key))
                    foreach(var cousin in Neighbors(b.To,true))
                        if(cousin.To.Part==null && cousin.To.Key!=parent.To.Key && !excluded.Contains(cousin.To.Key) &&
                            (cousin.Role=="相关词"||cousin.Role=="例词"))
                            yield return new Link{To=cousin.To,Role="同词基",Via=b.To.Text};
            }
            foreach(var link in links)if(link.To.Part!=null && !link.Generated && !excluded.Contains(link.To.Key))yield return link;
        }
        void RememberLink(Term from,Link link)
        {
            List<Link> list;
            if(!displayedLinks.TryGetValue(from.Key,out list))displayedLinks.Add(from.Key,list=new List<Link>());
            if(list.Any(r=>r.To.Key==link.To.Key))return;
            list.Add(link);
            InvalidateMissing("w:"+from.Key,link.To.Key);
            if(from.Part==null)InvalidateMissing("b:"+from.Key,link.To.Key);
        }
        void InvalidateMissing(string key,string target)
        {
            Link[] links;
            if(cache.TryGetValue(key,out links)&&!links.Any(r=>r.To.Key==target))cache.Remove(key);
        }
        View Connect(View view,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            foreach(var item in view.Items){
                if(item.Parent==null)continue;
                var parent=view.Items.First(n=>n.Term.Key==item.Parent).Term;
                var edge=item.Edge;
                string reverseRole=edge.Via!=null?"同词基":parent.Kind ??
                    (edge.Role=="词基"?"相关词":edge.Role=="相关词"||edge.Role=="例词"?"词基":"例词");
                RememberLink(item.Term,new Link{To=parent,Role=reverseRole,Via=edge.Via,Generated=edge.Generated});
                // Siblings are joined via a named base. This link exists only in the
                // two-level view until both directions are retained with that same base.
                if(edge.Via!=null)RememberLink(parent,edge);
            }
            return view;
        }
        internal View Build(Term focus,bool basis,bool wide,int requestedPage,bool narrow,Context context,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            var direct=Neighbors(focus,basis);
            var preferred=context.Preferred.Where(id=>direct.Any(r=>r.To.Key==id)).Distinct().ToArray();
            // A group has the same number and lead words at both zoom levels.
            // The overview fills the remaining space with neighbouring groups.
            int count=context.Junction && preferred.Length>=3?3:2;
            var view=new View{Wide=wide,Pages=Math.Max(1,(direct.Length+count-1)/count)};
            view.Page=Math.Max(0,Math.Min(view.Pages-1,requestedPage));
            var ordered=preferred.Length==0?direct:Prefer(direct,preferred).ToArray();
            int first=view.Page*count;
            var group=ordered.Skip(first);
            if(wide)group=group.Concat(ordered.Take(first));
            var hubs=group.Take(wide?(narrow?6:8):count).ToArray();
            view.Branches=hubs.Length;
            view.Items.Add(new Item{Term=focus,Edge=new Link{To=focus,Role=basis?"词基":focus.Kind}});
            for(int i=0;i<hubs.Length;i++)view.Items.Add(new Item{Term=hubs[i].To,Edge=hubs[i],Level=1,Slot=i,Parent=focus.Key});
            if(wide)return Connect(view,cancel);
            var used=new HashSet<string>(view.Items.Select(n=>n.Term.Key));
            // Read only the displayed branches. Keep a small candidate pool plus any retained words.
            var choices=new List<Link[]>();
            foreach(var hub in hubs){
                cancel.ThrowIfCancellationRequested();
                var seen=new HashSet<string>();var options=Children(hub,used).Where(l=>seen.Add(l.To.Key));
                var pool=new List<Link>();foreach(var l in options){
                    if(pool.Count<8 || Array.IndexOf(context.Seen,l.To.Key)>=0)pool.Add(l);
                    if(context.Seen.Length==0 && pool.Count>=8)break;
                }
                choices.Add(Prefer(pool,context.Seen).ToArray());
            }
            for(int j=0;j<2;j++){
                foreach(int i in Enumerable.Range(0,hubs.Length).OrderBy(i=>choices[i].Count(l=>!used.Contains(l.To.Key)))){
                    if(j==1 && narrow && hubs.Length==3 && i>0)continue;
                    var picked=choices[i].FirstOrDefault(l=>!used.Contains(l.To.Key));
                    if(picked==null)continue;
                    used.Add(picked.To.Key);
                    view.Items.Add(new Item{Term=picked.To,Edge=picked,Level=2,Slot=2*i+j,Parent=hubs[i].To.Key});
                }
            }
            return Connect(view,cancel);
        }
    }
}
