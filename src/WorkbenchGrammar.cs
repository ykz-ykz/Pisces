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
            if(source.GrammarCacheKey==key && source.CachedGrammar!=null)return source.CachedGrammar;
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
            var roles=new int[input.Tokens.Length];
            foreach(var group in analysis.Groups)
                for(int i=group.First-1;i<group.Last;i++)roles[i]=group.Kind;
            foreach(var clause in analysis.Clauses)
                for(int i=clause.ConnectorFirst-1;i>=0 && i<clause.ConnectorLast;i++)
                    if(roles[i]<8)roles[i]=7;
            var sentence=new TextBlock {FontSize=15,TextWrapping=TextWrapping.Wrap};
            int end=0;
            for(int i=0;i<input.Tokens.Length;i++)
            {
                var token=input.Tokens[i];
                if(end<token.Start)sentence.Inlines.Add(new Run(input.Text.Substring(end,token.Start-end)));
                var run=new Run(token.Text);
                var ink=WorkbenchGrammarInk(roles[i]);
                if(ink!=null)run.Foreground=ink;
                sentence.Inlines.Add(run);
                end=token.End;
            }
            if(end<input.Text.Length)sentence.Inlines.Add(new Run(input.Text.Substring(end)));
            contents.Children.Add(sentence);

            var legend=new WrapPanel {Margin=new Thickness(0,4,0,0)};
            foreach(int role in roles.Distinct().Where(role=>role>0 && role<WorkbenchRoles.Length && WorkbenchRoles[role].Length>0).OrderBy(role=>role))
                legend.Children.Add(new TextBlock {Text=WorkbenchRoles[role],Foreground=WorkbenchGrammarInk(role) ?? Muted,
                    FontSize=11.5,Margin=new Thickness(0,0,9,3)});
            if(legend.Children.Count>0)contents.Children.Add(legend);
            foreach(var phrase in analysis.Phrases)
                contents.Children.Add(new TextBlock {Text=phrase.Text+"  "+phrase.Gloss,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)});
            if(preferences.ShowTokenUsage && analysis.Usage!=null)
                contents.Children.Add(new TextBlock {Text=analysis.Usage.Label(false),Foreground=Muted,FontSize=11,
                    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)});
        }
    }
}
