using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        sealed class MorphExplorer : StackPanel
        {
            sealed class Segment
            {
                internal MorphPart Part;
                internal Button Button;
                internal Grid Ink;
                internal TextBlock Caption;
                WordSurface.Highlight glow;

                internal void Light(bool on,bool motion)
                {
                    if(on && glow==null)
                    {
                        glow=new WordSurface.Highlight(Caption){Range=new TextRange(Caption.ContentStart,Caption.ContentEnd)};
                        Ink.Children.Insert(0,glow);
                    }
                    if(glow!=null)glow.Fade(on,!motion,false);
                }
            }

            readonly TranslationBubble owner;
            readonly MorphIndex index;
            readonly MorphLesson lesson;
            readonly TextBlock hint=Label(14);
            readonly Button idleAction;
            readonly Grid family=new Grid { Visibility=Visibility.Collapsed };
            readonly Dictionary<MorphPart,Task<FamilyWord[]>> queries=new Dictionary<MorphPart,Task<FamilyWord[]>>();
            Segment hovered,focused,lit,pinned,explained;
            int version;

            internal MorphExplorer(TranslationBubble owner,MorphLesson lesson,MorphIndex index=null,Button idleAction=null)
            {
                this.owner=owner;this.lesson=lesson;this.index=index;this.idleAction=idleAction;
                AddStrip(lesson.Parts.Length==1 ? "词基" : null,lesson.Parts,true);
                bool fullRootSplit=lesson.Parts.Length==0 && lesson.Roots.Length>1 &&
                    String.Concat(lesson.Roots.Select(p=>p.Form.Trim('-')))==lesson.Word;
                if(fullRootSplit)AddStrip(null,lesson.Roots,true);
                else foreach(var group in lesson.Roots.GroupBy(p=>p.Kind))AddStrip(group.Key,group.ToArray(),false);
                var detail=new Grid();
                if(idleAction!=null)
                {
                    detail.Children.Add(idleAction);
                    idleAction.IsKeyboardFocusedChanged+=delegate{UpdatePreview();};
                    hint.LineHeight=20;hint.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
                    detail.Children.Add(new BodyWidthRow(hint){FitBody=true});
                }
                else detail.Children.Add(hint);
                hint.IsHitTestVisible=false;hint.Visibility=idleAction!=null ? Visibility.Hidden : Visibility.Collapsed;
                hint.Margin=new Thickness(1,3,7,3);hint.Foreground=owner.line.Foreground;
                Children.Add(detail);
                family.ColumnDefinitions.Add(new ColumnDefinition());
                family.ColumnDefinitions.Add(new ColumnDefinition());
                Children.Add(family);
            }
            void AddStrip(string title,MorphPart[] parts,bool joined)
            {
                if(parts.Length==0)return;
                var strip=Label(17);
                if(title!=null)
                    strip.Inlines.Add(new Run(title+"\u2002"){FontSize=12,Foreground=owner.phonetic.Foreground});
                for(int i=0;i<parts.Length;i++)
                {
                    var part=parts[i];
                    string text=part.Form;
                    if(joined)
                    {
                        text=text.Trim('-');
                        if(i>0 && !parts[i-1].Form.EndsWith("-",StringComparison.Ordinal))text="-"+text;
                        if(i+1<parts.Length && part.Form.EndsWith("-",StringComparison.Ordinal))text+="-";
                    }
                    var s=new Segment{Part=part,Caption=Label(17),Ink=new Grid()};
                    s.Caption.Text=text;s.Caption.FontWeight=FontWeights.SemiBold;s.Caption.Foreground=owner.line.Foreground;
                    s.Ink.Children.Add(s.Caption);
                    s.Button=new Button {Content=s.Ink,Template=morphButton,Cursor=Cursors.Hand,
                        Padding=new Thickness(0,2,joined ? 0 : 9,2)};
                    AutomationProperties.SetName(s.Button,part.Kind+" "+part.Form+" "+part.Hint);
                    AutomationProperties.SetHelpText(s.Button,"悬停预览，点击固定或收起同类词");
                    if(idleAction!=null)
                    {
                        var fullHint=Label(hint.FontSize);
                        WriteHint(fullHint,part);
                        s.Button.ToolTip=fullHint;
                        s.Button.ToolTipOpening+=delegate(object sender,ToolTipEventArgs e) {
                            fullHint.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                            e.Handled=explained!=s || fullHint.DesiredSize.Width<=hint.ActualWidth;
                        };
                    }
                    // Keep clickable segments on the same text baseline as the smaller Chinese label.
                    s.Caption.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                    TextBlock.SetBaselineOffset(s.Button,s.Caption.BaselineOffset+s.Button.Padding.Top);
                    strip.Inlines.Add(new InlineUIContainer(s.Button){BaselineAlignment=BaselineAlignment.Baseline});
                    s.Button.MouseEnter+=delegate{hovered=s;UpdatePreview();};
                    s.Button.MouseLeave+=delegate{if(hovered==s)hovered=null;UpdatePreview();};
                    s.Button.IsKeyboardFocusedChanged+=delegate{
                        if(s.Button.IsKeyboardFocused)focused=s;
                        else if(focused==s)focused=null;
                        UpdatePreview();
                    };
                    s.Button.Click+=delegate{Pin(s);};
                }
                Children.Add(strip);
            }
            void UpdatePreview()
            {
                var active=hovered ?? (owner.keyboardNavigation ? focused : null);
                if(lit!=hovered)
                {
                    if(lit!=null)lit.Light(false,owner.motion);
                    lit=hovered;
                    if(lit!=null)lit.Light(true,owner.motion);
                }
                bool actionFocused=idleAction!=null && idleAction.IsKeyboardFocused && owner.keyboardNavigation;
                var next=pinned ?? (actionFocused ? null : active);
                if(idleAction!=null)
                {
                    // Keep the action reachable by Tab when keyboard focus is previewing a segment.
                    bool tabPreview=next!=null && pinned==null && owner.keyboardNavigation;
                    idleAction.Visibility=next==null || tabPreview ? Visibility.Visible : Visibility.Hidden;
                    idleAction.Opacity=tabPreview ? 0 : 1;
                    idleAction.IsHitTestVisible=next==null;
                }
                if(next==explained)return;
                explained=next;
                hint.Visibility=next!=null ? Visibility.Visible : idleAction!=null ? Visibility.Hidden : Visibility.Collapsed;
                if(next==null)return;
                WriteHint(hint,next.Part);
                if(owner.motion && !SystemParameters.HighContrast)
                    hint.BeginAnimation(OpacityProperty,new DoubleAnimation(.55,1,TimeSpan.FromMilliseconds(100)){
                        FillBehavior=FillBehavior.Stop,EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
            }
            static void WriteHint(TextBlock label,MorphPart part)
            {
                label.Inlines.Clear();
                label.Inlines.Add(new Run(part.Form){FontWeight=FontWeights.SemiBold});
                label.Inlines.Add(new Run("  "+(part.Hint ?? part.Kind)));
            }
            async void Pin(Segment next)
            {
                int request=++version;
                if(pinned!=null)pinned.Caption.TextDecorations=null;
                pinned=pinned==next ? null : next;
                UpdatePreview();
                family.IsHitTestVisible=false;
                if(pinned==null)
                {
                    if(!family.IsVisible || !owner.CanAnimateContent){family.Visibility=Visibility.Collapsed;return;}
                    var fade=ContentTween(family.Opacity,0,95,EasingMode.EaseIn);
                    fade.Completed+=delegate {
                        if(version==request)family.Visibility=Visibility.Collapsed;
                    };
                    family.BeginAnimation(OpacityProperty,fade);
                    return;
                }
                pinned.Caption.TextDecorations=TextDecorations.Underline;
                // Keep the previous footprint during a switch, but retire its click targets immediately.
                if(family.IsVisible)family.Visibility=Visibility.Hidden;
                var items=next.Part.GeneratedFamily;
                if(items==null)
                {
                    Task<FamilyWord[]> lookup;
                    if(!queries.TryGetValue(next.Part,out lookup))
                        queries.Add(next.Part,lookup=Task.Run(()=>Morphology.English.Related(index,lesson.Word,next.Part)));
                    items=await lookup;
                }
                if(request!=version || !IsLoaded || owner.closing)return;
                family.Children.Clear();family.RowDefinitions.Clear();
                if(items.Length==0)
                {
                    var empty=Label(12);empty.Text="暂无常用相关词";empty.Foreground=owner.phonetic.Foreground;
                    Grid.SetColumnSpan(empty,2);family.Children.Add(empty);
                }
                for(int i=0;i<items.Length;i++)
                {
                    var word=items[i];
                    var link=owner.MorphLink(word.Word,"打开 "+word.Word+" 的词典",()=>{
                        var open=owner.FamilyRequested;if(open!=null)open(word);
                    },word.Gloss);
                    if(i%2==0)family.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                    Grid.SetRow(link,i/2);Grid.SetColumn(link,i%2);family.Children.Add(link);
                }
                family.IsHitTestVisible=true;
                family.Visibility=Visibility.Visible;
                owner.RevealContent(family);
            }
        }
    }
}
