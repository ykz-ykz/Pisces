using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        static readonly string[] WorkbenchRoles = { "", "主语", "谓语", "宾语", "补语", "", "状语", "连接词",
            "主语补足语", "宾语补足语" };
        static readonly Brush[] WorkbenchRoleInk = { null, Frozen(Color.FromRgb(40,84,121)), Accent,
            Frozen(Color.FromRgb(119,76,20)), Frozen(Color.FromRgb(132,60,85)), null,
            Frozen(Color.FromRgb(87,66,127)), Frozen(Color.FromRgb(128,72,39)) };
        Reading grammarWorkbenchSource;
        Translation grammarWorkbenchTranslation;
        GrammarInput grammarWorkbenchInput;
        CancellationTokenSource grammarWorkbenchRequest;

        async Task<GrammarAnalysis> AnalyzeGrammar(Reading source,GrammarInput input,CancellationToken token)
        {
            var profile=preferences.Active;
            if(profile==null || !profile.HasCredentials())throw new InvalidOperationException(ApiHint());
            string key=profile.Route+"\n"+input.Language+"\n"+input.GlossLanguage+"\n"+input.Text;
            if(source.GrammarCacheKey==key && source.CachedGrammar!=null)return source.CachedGrammar.AsCached();
            var analysis=await GrammarAnalysis.Generate(input,profile,token);
            token.ThrowIfCancellationRequested();
            source.GrammarCacheKey=key;
            source.CachedGrammar=analysis;
            return analysis;
        }

        void UpdateWorkbenchGrammar(bool translated)
        {
            var source=translated ? workbenchReading : null;
            var result=source==null ? null : source.Result;
            if(source!=grammarWorkbenchSource || result!=grammarWorkbenchTranslation)
            {
                CloseWorkbenchGrammar();
                grammarWorkbenchInput=GrammarInput.From(source);
                grammarWorkbenchSource=source;
                grammarWorkbenchTranslation=result;
            }
            Part<Button>("HomeGrammar").Visibility=grammarWorkbenchInput==null ? Visibility.Hidden : Visibility.Visible;
        }

        void CloseWorkbenchGrammar()
        {
            var request=grammarWorkbenchRequest;
            grammarWorkbenchRequest=null;
            if(request!=null)request.Cancel();
            if(view==null)return;
            Part<Border>("WorkbenchGrammar").Visibility=Visibility.Collapsed;
            Part<StackPanel>("WorkbenchGrammarContent").Children.Clear();
            Part<Button>("HomeGrammar").Content="⌄  句法解析";
        }

        async Task ToggleWorkbenchGrammar()
        {
            var panel=Part<Border>("WorkbenchGrammar");
            if(panel.Visibility==Visibility.Visible){CloseWorkbenchGrammar();return;}
            var source=grammarWorkbenchSource;
            var input=grammarWorkbenchInput;
            if(input==null || !WorkbenchMatchesInput)return;
            var contents=Part<StackPanel>("WorkbenchGrammarContent");
            panel.Visibility=Visibility.Visible;
            Part<Button>("HomeGrammar").Content="⌃  句法解析";
            contents.Children.Add(new TextBlock { Text="正在分析句法…", Foreground=Muted });
            if(WorkspaceMotion)panel.BeginAnimation(OpacityProperty,Transition(.7,1));
            using(var request=new CancellationTokenSource())
            {
                grammarWorkbenchRequest=request;
                try
                {
                    var analysis=await AnalyzeGrammar(source,input,request.Token);
                    if(!request.IsCancellationRequested && !quitting)ShowWorkbenchGrammar(input,analysis);
                }
                catch(Exception ex)
                {
                    if(!request.IsCancellationRequested && !quitting)
                    {
                        contents.Children.Clear();
                        contents.Children.Add(new TextBlock {Text=ex is OperationCanceledException ? "句法解析超时，可收起后重试。" : ex.Message,
                            Foreground=Muted,TextWrapping=TextWrapping.Wrap});
                    }
                }
                finally{if(grammarWorkbenchRequest==request)grammarWorkbenchRequest=null;}
            }
        }

        static Brush WorkbenchGrammarInk(int role)
        {
            if(role>=8)role=4;
            return SystemParameters.HighContrast || role<1 || role>=WorkbenchRoleInk.Length ? null : WorkbenchRoleInk[role];
        }

        void ShowWorkbenchGrammar(GrammarInput input,GrammarAnalysis analysis)
        {
            var contents=Part<StackPanel>("WorkbenchGrammarContent");
            contents.Children.Clear();
            if(!analysis.IsSentence)
            {
                contents.Children.Add(new TextBlock {Text="这段文字不像完整句子，已跳过解析。",Foreground=Muted,TextWrapping=TextWrapping.Wrap});
                return;
            }
            var sentence=new TextBlock {FontSize=15,TextWrapping=TextWrapping.Wrap};
            var span=new Span();
            sentence.Inlines.Add(span);
            int[] roles;
            var runs=TranslationBubble.AddGrammarRuns(span,input,analysis,WorkbenchGrammarInk,out roles);
            var guides=new TranslationBubble.ClauseGuides(sentence,analysis.Clauses.Select(c=>
                new TextRange(runs[c.First-1].ContentStart,runs[c.Last-1].ContentEnd)).ToArray(),WorkbenchGrammarInk(7) ?? Muted);
            var layer=new Grid();
            layer.Children.Add(guides);
            layer.Children.Add(sentence);
            contents.Children.Add(layer);

            var legend=new WrapPanel {Margin=new Thickness(0,4,0,0)};
            foreach(int role in roles.Distinct().Where(role=>role>0 && role<WorkbenchRoles.Length && WorkbenchRoles[role].Length>0).OrderBy(role=>role))
            {
                var item=new TextBlock {Text=WorkbenchRoles[role],Foreground=WorkbenchGrammarInk(role) ?? Muted,
                    FontSize=11.5,Margin=new Thickness(0,0,9,3)};
                guides.BindRole(item,role,roles,runs);
                legend.Children.Add(item);
            }
            if(legend.Children.Count>0)contents.Children.Add(legend);
            for(int i=0;i<analysis.Clauses.Length;i++)
            {
                int index=i;
                var clause=analysis.Clauses[i];
                string name=TranslationBubble.GrammarClauses[clause.Kind];
                if(clause.ConnectorFirst>0)name+=" · "+TranslationBubble.GrammarSlice(input,clause.ConnectorFirst,clause.ConnectorLast);
                var link=new Hyperlink(new Run(name)){Foreground=Muted,TextDecorations=null};
                link.Click+=delegate{guides.Toggle(index);};
                var row=new TextBlock(link){Margin=new Thickness(0,3,0,2),TextWrapping=TextWrapping.Wrap};
                contents.Children.Add(row);
            }
            foreach(var phrase in analysis.Phrases)
            {
                string expression=phrase.Text;
                var link=new Hyperlink(new Run(expression)){Foreground=Accent,TextDecorations=null};
                link.Click+=async delegate{
                    guides.Clear();
                    var point=System.Windows.Forms.Cursor.Position;
                    await StartTranslation(new Reading{Selection=expression,Anchor=point,Before="",After=""},point,null,true,keepSource:true);
                };
                var row=new TextBlock(link){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)};
                row.Inlines.Add(new Run("   "+phrase.Gloss));
                contents.Children.Add(row);
            }
            if(preferences.ShowTokenUsage)
                contents.Children.Add(new TextBlock {Text=analysis.Meter(false),Foreground=Muted,FontSize=11,
                    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)});
        }
    }
}
