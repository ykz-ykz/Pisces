using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // The reader and the history detail use the same document. Only these
        // local visuals are replaced; the reading, selection context and draft stay put.
        void RefreshRhineConversation()
        {
            if(RhineActive){
                RhineSet(Part<TextBlock>("TokenUsage"),TextBlock.ForegroundProperty,Transcript.Muted);
                RhineSet(Part<Button>("Send"),MinWidthProperty,81d);
                RhineSet(Part<ScrollViewer>("Scroll"),Control.PaddingProperty,new Thickness(14,13,14,13));
                RhineSet(Part<ScrollViewer>("RecentDetailScroll"),Control.PaddingProperty,new Thickness(14,13,14,13));
            }
            if(reading!=null && paper.Children.Count>0 && Content!=null){
                var scroll=Part<ScrollViewer>("Scroll");
                double offset=scroll.VerticalOffset;
                Render();
                scroll.ScrollToVerticalOffset(offset);
            }
            if(recentLoadedRow!=null){
                var scroll=Part<ScrollViewer>("RecentDetailScroll");
                double offset=scroll.VerticalOffset;
                RenderRecentDetail(recentLoadedRow);
                scroll.ScrollToVerticalOffset(offset);
            }
        }

        static class Transcript
        {
            internal static readonly Brush Ink=RhineArt.Ink("#121512");
            internal static readonly Brush Muted=RhineArt.Ink("#5D5F5A");
            internal static readonly Brush Line=RhineArt.Ink("#D3D1CA");
            internal static readonly Brush Amber=RhineArt.Ink("#EA8427");
            internal static readonly Brush Mark=RhineArt.Ink("#FFE3B7");
            internal static readonly Brush Strip=RhineArt.Wash("#ECEBE6","#E5E3DC",12);
            internal static readonly Brush Code=RhineArt.Ink("#F1EEE6");
            internal static readonly FontFamily Mono=new FontFamily("Cascadia Mono, Consolas, Courier New");

            internal static StackPanel Block(bool source)
            {
                var block=new StackPanel();
                var header=new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(2,0,0,6) };
                header.Children.Add(new Border { Width=5,Height=5,Background=source?Ink:Amber,
                    VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,6,0) });
                header.Children.Add(new TextBlock { Text=source?"原文":"译文",FontSize=12,FontWeight=FontWeights.SemiBold,
                    Foreground=Ink,VerticalAlignment=VerticalAlignment.Center });
                header.Children.Add(new TextBlock { Text=source?"SOURCE":"TARGET",FontFamily=Mono,FontWeight=FontWeights.Medium,
                    FontSize=11,Foreground=Muted,Margin=new Thickness(7,1,0,0),VerticalAlignment=VerticalAlignment.Center });
                block.Children.Add(header);
                return block;
            }
            internal static void Selection(RichTextBox text)
            {
                text.SelectionBrush=Amber;
                text.SelectionOpacity=.36;
                text.IsInactiveSelectionHighlightEnabled=true;
                text.Background=Brushes.Transparent;
                text.BorderThickness=new Thickness(0);
                text.IsReadOnly=true;
                text.IsReadOnlyCaretVisible=false;
                text.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
                text.VerticalScrollBarVisibility=ScrollBarVisibility.Disabled;
                text.Padding=new Thickness(0);
                text.Margin=new Thickness(0);
            }
            internal static RichTextBox Source(string before,string selection,string after)
            {
                bool context=!String.IsNullOrEmpty(before) || !String.IsNullOrEmpty(after);
                var p=new Paragraph { Margin=new Thickness(0),LineHeight=25 };
                if(!String.IsNullOrEmpty(before))p.Inlines.Add(new Run(before){Foreground=Muted});
                p.Inlines.Add(new Run(selection){Foreground=Ink,Background=context?Mark:Brushes.Transparent,
                    FontWeight=context?FontWeights.SemiBold:FontWeights.Normal});
                if(!String.IsNullOrEmpty(after))p.Inlines.Add(new Run(after){Foreground=Muted});
                var text=new RichTextBox(new FlowDocument(p){FontFamily=UiFonts.Text,PagePadding=new Thickness(),TextAlignment=TextAlignment.Left}){FontSize=16};
                Selection(text);
                return text;
            }

            // Style only this copy of the parsed Markdown, including nested list items.
            // Other surfaces retain their own quote, heading and inline code palettes.
            internal static void StyleBlocks(BlockCollection blocks)
            {
                if(SystemParameters.HighContrast)return;
                foreach(Block b in blocks){
                    var section=b as Section;
                    var list=b as System.Windows.Documents.List;
                    var paragraph=b as Paragraph;
                    if(section!=null){
                        section.Background=Code;
                        section.BorderThickness=new Thickness(0);
                        StyleBlocks(section.Blocks);
                    }else if(list!=null){
                        foreach(var item in list.ListItems)StyleBlocks(item.Blocks);
                    }else if(paragraph!=null){
                        paragraph.Foreground=Ink;
                        if(paragraph.Background!=null){
                            paragraph.Background=Code;
                            paragraph.BorderBrush=Line;
                        }
                        StyleSpans(paragraph.Inlines);
                    }
                }
            }
            static void StyleSpans(InlineCollection inlines)
            {
                foreach(Inline item in inlines){
                    var span=item as Span;
                    if(span==null)continue;
                    if(span.Background!=null){span.Background=Code;span.Foreground=Ink;}
                    StyleSpans(span.Inlines);
                }
            }
        }

        // A short pair is easier to compare in parallel. Stack for narrow panes,
        // multi-column text or long excerpts so wrapping never sacrifices line length.
        sealed class BilingualExcerpt : Panel
        {
            const double Gap=28;
            bool parallel;
            readonly bool brief;
            internal BilingualExcerpt(FrameworkElement source,FrameworkElement target,bool brief)
            {
                this.brief=brief;
                Margin=new Thickness(0,1,0,7);
                Children.Add(source);
                Children.Add(target);
            }
            protected override Size MeasureOverride(Size available)
            {
                double width=Double.IsInfinity(available.Width)?560:available.Width;
                parallel=brief && width>=500;
                var size=new Size(parallel?(width-Gap)*.5:width,Double.PositiveInfinity);
                foreach(UIElement child in Children)child.Measure(size);
                double first=Children[0].DesiredSize.Height,second=Children[1].DesiredSize.Height;
                return new Size(width,parallel?Math.Max(first,second):first+second+15);
            }
            protected override Size ArrangeOverride(Size final)
            {
                double w=parallel?Math.Max(0,(final.Width-Gap)*.5):final.Width;
                double h=Children[0].DesiredSize.Height;
                Children[0].Arrange(new Rect(0,0,w,h));
                Children[1].Arrange(new Rect(parallel?w+Gap:0,parallel?0:h+15,w,Children[1].DesiredSize.Height));
                return final;
            }
        }

        void AddRhineExcerpt(StackPanel page,string before,string original,string after,string translated,string expansion,string ipa,string language)
        {
            StackPanel source=null,target=null;
            if(!String.IsNullOrWhiteSpace(original)){
                source=Transcript.Block(true);
                source.Children.Add(Transcript.Source(before,original,after));
            }
            if(!String.IsNullOrWhiteSpace(translated)){
                target=Transcript.Block(false);
                TableLayout.Populate(target,translated,delegate(string value){
                    var text=Selectable(value,17);
                    text.MinHeight=0;
                    text.Foreground=Transcript.Ink;
                    text.VerticalContentAlignment=VerticalAlignment.Top;
                    TextBlock.SetLineHeight(text,25);
                    return text;
                });
            }
            var details=target??source??new StackPanel();
            if(!String.IsNullOrWhiteSpace(expansion))
                details.Children.Add(new TextBlock{Text=expansion,Foreground=Transcript.Muted,FontSize=14,
                    TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,4,0,0)});
            if(!String.IsNullOrWhiteSpace(ipa))
                details.Children.Add(new TextBlock{FontFamily=UiFonts.Phonetic,Text=language=="en"?Pronunciation.EnglishDisplay(ipa):ipa,
                    Foreground=Transcript.Muted,FontSize=14,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(2,3,0,0)});
            if(source!=null && target!=null){
                bool brief=(before??"").Length+original.Length+(after??"").Length<=230 && translated.Length<=175 &&
                    translated.IndexOfAny(new[]{'\n','\t','|'})<0;
                page.Children.Add(new BilingualExcerpt(source,target,brief));
            }else if(details.Children.Count>0)page.Children.Add(details);
        }

        static DockPanel DialogueRow(int number,bool asking)
        {
            var row=new DockPanel{
                Margin=asking?new Thickness(0,13,0,0):new Thickness(0,8,0,2),
                Background=asking?Transcript.Strip:Brushes.Transparent
            };
            var label=new TextBlock{
                Text=(asking?"Q":"A")+" "+number.ToString("00"),FontFamily=Transcript.Mono,
                FontSize=11,FontWeight=FontWeights.SemiBold,Foreground=asking?Brushes.White:Transcript.Ink,
                VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center
            };
            var tag=new Border{
                Child=label,MinWidth=41,Height=19,VerticalAlignment=VerticalAlignment.Top,
                Background=asking?Transcript.Ink:Brushes.Transparent,
                Margin=new Thickness(9,asking?11:4,9,0)
            };
            row.Children.Add(tag);
            return row;
        }

        Button DialogueCopy(string answer)
        {
            var copy=new Button{
                Content="\uE8C8",Style=(Style)view.FindResource("IconButton"),ToolTip="复制回答",
                VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(5,0,5,0),
                Width=28,Height=28,FontSize=13,Foreground=Transcript.Muted
            };
            AutomationProperties.SetName(copy,"复制回答");
            DockPanel.SetDock(copy,Dock.Right);
            DispatcherTimer reset=null;
            copy.Click+=async delegate{
                var result=await CopyText(answer);
                if(result==CopySelection.WriteResult.Superseded)return;
                bool ok=result==CopySelection.WriteResult.Copied;
                copy.Content=ok?"\uE73E":"\uE7BA";
                copy.Foreground=ok?Transcript.Ink:RhineArt.Ink("#923D1A");
                copy.ToolTip=CopySelection.Message(result,"回答已复制");
                if(reset!=null){reset.Stop();reset.Start();return;}
                reset=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(1400)};
                reset.Tick+=delegate{
                    reset.Stop();
                    reset=null;
                    copy.Content="\uE8C8";
                    copy.Foreground=Transcript.Muted;
                    copy.ToolTip="复制回答";
                };
                reset.Start();
            };
            return copy;
        }

        List<FrameworkElement> RhineDialogue(string prompt,string answer,int number)
        {
            var ask=DialogueRow(number,true);
            var text=Selectable(prompt,14.5);
            text.FontWeight=FontWeights.SemiBold;
            text.Foreground=Transcript.Ink;
            text.MinHeight=25;
            text.Margin=new Thickness(0,8,10,8);
            TextBlock.SetLineHeight(text,24);
            ask.Children.Add(text);
            var reply=DialogueRow(number,false);
            var document=MarkdownDocument.CreateViewer(answer,Transcript.Ink,Transcript.Muted,Transcript.Line);
            Transcript.StyleBlocks(document.Document.Blocks);
            Transcript.Selection(document);
            reply.Children.Add(DialogueCopy(answer));
            reply.Children.Add(document);
            return new List<FrameworkElement>{ask,reply};
        }

        void RevealRhineDialogue(StackPanel body)
        {
            if(!WorkspaceMotion)return;
            int order=0;
            foreach(UIElement part in body.Children){
                var pair=part as BilingualExcerpt;
                if(pair!=null){
                    ExposeRhinePlate(pair.Children[0],6,false,"right");
                    ExposeRhinePlate(pair.Children[1],48,false,"right");
                }else ExposeRhinePlate(part,24+order*41,false,"down");
                if(++order>=6)break;
            }
        }
    }
}
