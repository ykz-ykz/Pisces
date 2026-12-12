using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        internal Func<GrammarInput,CancellationToken,Task<GrammarAnalysis>> GenerateGrammar;
        static readonly string[] GrammarRoles = { "其他", "主语", "谓语", "宾语", "补语", "修饰语", "状语", "连接词",
            "主语补足语", "宾语补足语" };
        internal static readonly string[] GrammarClauses = { "", "主语从句", "宾语从句", "定语从句", "时间从句", "条件从句",
            "原因从句", "让步从句", "目的从句", "结果从句", "比较从句", "表语从句", "同位语从句", "非谓语结构", "从句" };
        // Separate the main roles by hue. Keep unclassified text and internal modifiers quiet.
        static readonly uint[] GrammarLight = { 0, 0x124f87, 0x0d6043, 0x795000, 0x923253, 0, 0x5841a2, 0x7b421f };
        static readonly uint[] GrammarDark = { 0, 0x8ecbff, 0x8fdfb5, 0xf1d37d, 0xf6a9c6, 0, 0xc7b5ff, 0xffb17e };
        Button grammarButton;
        InlineActions grammarControls;
        TextBlock grammarSource;
        System.Windows.Shapes.Path grammarArrow;
        ScrollViewer grammarScroll;
        StackPanel grammarPanel;
        ClauseGuides grammarGuides;
        GrammarInput grammarInput;
        GrammarAnalysis grammarResult;
        CancellationTokenSource grammarOperation;
        SolidColorBrush[] grammarInk;
        bool grammarOpened, grammarShowingResult;
        Visibility grammarPriorPhonetic, grammarPriorExpansion;
        Thickness grammarPriorMeterMargin;
        AnimationClock grammarTransition;

        void BuildGrammar(ControlTemplate template)
        {
            grammarArrow = Glyph("M 1.6,4 L 6,8 L 10.4,4");
            grammarArrow.Stroke = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : mutedInk;
            grammarArrow.RenderTransformOrigin = new Point(.5,.5);
            grammarArrow.RenderTransform = new RotateTransform();
            grammarButton = IconButton(grammarArrow, "展开语法解析", inkOffsetY:-.625);
            grammarButton.Width = grammarButton.Height = 20;
            grammarButton.Visibility = Visibility.Collapsed;
            grammarButton.Click += async delegate { await ToggleGrammar(); };
            grammarPanel = new StackPanel { Margin = new Thickness(BubblePanel.InkBleed,0,BubblePanel.InkBleed,0) };
            grammarScroll = new ScrollViewer { Template = template, Content = grammarPanel, Margin = new Thickness(0,7,0,0),
                MaxHeight = 284, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed,
                HorizontalAlignment = HorizontalAlignment.Left };
            grammarScroll.ScrollChanged += ClipScrollOverflow;
            new ReaderScroll(grammarScroll);
            Grid.SetRow(grammarScroll,2);
            Grid.SetColumnSpan(grammarScroll,2);
            layout.Children.Add(grammarScroll);
            body.AddHandler(Button.ClickEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e) {
                var button=e.Source as Button;
                if(grammarGuides!=null && (button==null || button.Parent!=grammarPanel))grammarGuides.Clear();
            }));
        }

        void OfferGrammar(Reading source)
        {
            grammarInput = GenerateGrammar == null ? null : GrammarInput.From(source);
            grammarButton.Visibility = grammarInput == null ? Visibility.Collapsed : Visibility.Visible;
            string label = grammarInput == null ? "展开语法解析" : grammarInput.IsTranslation ? "解析第二语言译文" : "解析第二语言原句";
            grammarButton.ToolTip = label;
            AutomationProperties.SetName(grammarButton,label);
        }

        void ResetGrammar()
        {
            if (grammarScroll == null) return;
            CancelGrammar();
            grammarInput = null;
            grammarResult = null;
            SetGrammarOpen(false,false);
            grammarPanel.Children.Clear();
            grammarButton.Visibility = Visibility.Collapsed;
        }

        void CancelGrammar()
        {
            var operation = grammarOperation;
            grammarOperation = null;
            if (operation != null) operation.Cancel();
        }

        void SetGrammarOpen(bool open,bool animate)
        {
            if (grammarOpened == open) return;
            grammarOpened = open;
            if (open)
            {
                // Keep the summary's measure width while the extra area opens. The host
                // animates the surrounding bounds without reshaping the existing text.
                if (translationText.ActualWidth > 0)
                {
                    translationText.MaxWidth = translationText.ActualWidth;
                    translationText.HorizontalAlignment = HorizontalAlignment.Left;
                }
                double width = body.Target.Width - layout.Margin.Left - layout.Margin.Right;
                grammarScroll.Width = Math.Max(236, Math.Min(420, width));
                var screen = System.Windows.Forms.Screen.FromPoint(anchor).WorkingArea;
                var dpi = VisualTreeHelper.GetDpi(this);
                grammarScroll.MaxHeight = Math.Max(80,Math.Min(300,screen.Height/dpi.DpiScaleY-body.Target.Height-50));
                grammarScroll.Visibility = Visibility.Visible;
                grammarScroll.ScrollToTop();
            }
            else
            {
                bool returning=grammarShowingResult;
                grammarTransition=null;
                translationText.ApplyAnimationClock(OpacityProperty,null);
                ShowGrammarResult(false);
                if (returning && animate) RevealContent(translationText);
                grammarScroll.Visibility = Visibility.Collapsed;
                grammarGuides=null;
                translationText.ClearValue(MaxWidthProperty);
                translationText.ClearValue(HorizontalAlignmentProperty);
            }
            var turn = (RotateTransform)grammarArrow.RenderTransform;
            double from = turn.Angle, end = open ? 180 : 0;
            turn.Angle = end;
            turn.BeginAnimation(RotateTransform.AngleProperty,animate && CanAnimateContent
                ? ContentTween(from,end,150,EasingMode.EaseOut) : null);
            string name = open ? "收起语法解析" : grammarInput != null && grammarInput.IsTranslation ? "解析第二语言译文" : "展开语法解析";
            grammarButton.ToolTip = name;
            AutomationProperties.SetName(grammarButton,name);
            RefreshMeter();
        }

        async Task ToggleGrammar()
        {
            var input = grammarInput;
            if (closing || input == null || GenerateGrammar == null) return;
            if (grammarOpened)
            {
                SetGrammarOpen(false,true);
                CancelGrammar();
                return;
            }
            SetGrammarOpen(true,true);
            if (grammarResult != null)
            {
                grammarResult=grammarResult.AsCached();
                RefreshMeter();
                RenderGrammar(input,grammarResult);
                ShowGrammarResult(grammarResult.IsSentence);
                RevealContent(grammarPanel);
                return;
            }

            SetGrammarNotice("正在解析…");
            using (var operation = new CancellationTokenSource())
            {
                grammarOperation = operation;
                try
                {
                    var result = await GenerateGrammar(input,operation.Token);
                    if (operation.IsCancellationRequested || closing || grammarInput != input || !grammarOpened) return;
                    grammarResult = result;
                    PresentGrammar(input,result);
                }
                catch (Exception ex)
                {
                    if (operation.IsCancellationRequested || closing || grammarInput != input || !grammarOpened) return;
                    SetGrammarNotice(ex is OperationCanceledException ? "语法解析超时。收起再展开可重试。" : ex.Message);
                }
                finally { if (grammarOperation == operation) grammarOperation = null; }
            }
        }

        void PresentGrammar(GrammarInput input,GrammarAnalysis result)
        {
            Action present=delegate {
                if (!grammarOpened || grammarInput!=input || grammarResult!=result) return;
                RenderGrammar(input,result);
                ShowGrammarResult(result.IsSentence);
                RefreshMeter();
                translationText.ApplyAnimationClock(OpacityProperty,null);
                RevealContent(grammarPanel);
            };
            if (!result.IsSentence || !CanAnimateContent || !translationText.IsVisible)
            {
                present();
                return;
            }
            var fade=ContentTween(translationText.Opacity,0,95,EasingMode.EaseOut);
            fade.FillBehavior=FillBehavior.HoldEnd;
            var transition=grammarTransition=fade.CreateClock();
            transition.Completed+=delegate {
                if (grammarTransition!=transition) return;
                grammarTransition=null;
                present();
            };
            translationText.ApplyAnimationClock(OpacityProperty,transition);
        }

        void ShowGrammarResult(bool visible)
        {
            if (grammarShowingResult == visible) return;
            grammarShowingResult = visible;
            if (visible)
            {
                grammarPriorPhonetic = phonetic.Visibility;
                grammarPriorExpansion = expansionWords.Visibility;
                grammarPriorMeterMargin = meter.Margin;
                translationText.Visibility = Visibility.Collapsed;
                phonetic.Visibility = expansionWords.Visibility = Visibility.Collapsed;
                Grid.SetRow(grammarScroll,0);
                grammarScroll.Margin=new Thickness(0,translationWords.Margin.Top,0,0);
                meter.Margin=new Thickness(0,13,0,0);
            }
            else
            {
                Grid.SetRow(grammarScroll,2);
                grammarScroll.Margin=new Thickness(0,7,0,0);
                phonetic.Visibility = grammarPriorPhonetic;
                expansionWords.Visibility = grammarPriorExpansion;
                meter.Margin=grammarPriorMeterMargin;
                translationText.Visibility = Visibility.Visible;
            }
            PlaceSummaryActions();
        }

        void SetGrammarNotice(string message)
        {
            var notice = Label(12.5);
            notice.Text = message;
            notice.Foreground = line.Foreground;
            notice.Margin = new Thickness(0,5,0,6);
            grammarPanel.Children.Clear();
            grammarPanel.Children.Add(notice);
        }

        static Color GrammarColor(uint rgb)
        {
            return Color.FromRgb((byte)(rgb >> 16),(byte)(rgb >> 8),(byte)rgb);
        }

        void UpdateGrammarInk(double mix)
        {
            if (grammarInk == null) return;
            for (int i=0;i<grammarInk.Length;i++)
            {
                var color=Blend(GrammarColor(GrammarLight[i]),GrammarColor(GrammarDark[i]),mix);
                if (grammarInk[i].Color!=color) grammarInk[i].Color=color;
            }
        }

        static bool HasGrammarColor(int role) { return role!=0 && role!=5; }

        Brush RoleInk(int role)
        {
            if (!HasGrammarColor(role)) return line.Foreground;
            if (SystemParameters.HighContrast) return SystemColors.WindowTextBrush;
            if (grammarInk == null)
            {
                grammarInk = GrammarLight.Select(rgb=>new SolidColorBrush(GrammarColor(rgb))).ToArray();
                UpdateGrammarInk(InkMix(Math.Max(0,inkTone)));
            }
            return grammarInk[role==GrammarAnalysis.SubjectComplement || role==GrammarAnalysis.ObjectComplement ? 4 : role];
        }

        void RenderGrammar(GrammarInput input,GrammarAnalysis result)
        {
            UpdateGrammarInk(InkMix(Math.Max(0,inkTone)));
            if (!result.IsSentence)
            {
                SetGrammarNotice("这段文字太短或不像完整句子，已跳过解析。");
                return;
            }
            grammarPanel.Children.Clear();
            grammarSource = Label(BodySize);
            grammarSource.LineHeight = BodyLineHeight;
            grammarSource.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            grammarSource.Foreground = line.Foreground;
            grammarSource.FlowDirection = input.Language == "ar" || input.Language == "fa" || input.Language == "he" || input.Language == "ur"
                ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            grammarControls = new InlineActions();
            var selectable = new Span();
            grammarSource.Inlines.Add(selectable);
            int[] roles;
            var words = AddGrammarRuns(selectable,input,result,RoleInk,out roles);
            var wordSurface = WrapWords(grammarSource,true);
            wordSurface.SelectableText = selectable;
            var sentence = new Grid { Margin = new Thickness(0,0,summaryActions.DesiredSize.Width,0),
                FlowDirection = grammarSource.FlowDirection };
            var guides = grammarGuides = new ClauseGuides(grammarSource,result.Clauses.Select(clause=>
                new TextRange(words[clause.First-1].ContentStart,words[clause.Last-1].ContentEnd)).ToArray(),RoleInk(7));
            sentence.Children.Add(guides);
            sentence.Children.Add(wordSurface);
            grammarPanel.Children.Add(sentence);
            if (!String.IsNullOrWhiteSpace(input.FirstLanguageText))
            {
                var translation = Label(13);
                translation.Foreground = phonetic.Foreground;
                translation.Margin = new Thickness(0,4,0,0);
                translation.Text = input.FirstLanguageText.Trim();
                grammarPanel.Children.Add(WrapWords(translation));
            }

            var legend = new WrapPanel { Margin = new Thickness(0,9,0,0) };
            foreach (int kind in roles.Where(HasGrammarColor).Distinct().OrderBy(k=>k))
            {
                var item = new StackPanel { Orientation=Orientation.Horizontal, Margin=new Thickness(0,0,10,3) };
                item.Children.Add(new System.Windows.Shapes.Ellipse { Width=6,Height=6,Fill=RoleInk(kind),
                    Margin=new Thickness(0,0,4,0),VerticalAlignment=VerticalAlignment.Center });
                var name = Label(11.5);
                name.Text = GrammarRoles[kind];
                name.Foreground = phonetic.Foreground;
                item.Children.Add(name);
                guides.BindRole(item,kind,roles,words);
                legend.Children.Add(item);
            }
            if(legend.Children.Count>0)grammarPanel.Children.Add(legend);

            for (int i=0;i<result.Clauses.Length;i++)
            {
                int index=i;
                var clause=result.Clauses[i];
                string name=GrammarClauses[clause.Kind];
                if (clause.ConnectorFirst>0)
                    name+=" · "+GrammarSlice(input,clause.ConnectorFirst,clause.ConnectorLast);
                var button=MorphLink(name,"标记"+name,()=>guides.Toggle(index));
                int depth=result.Clauses.Count(c=>c!=clause && c.First<=clause.First && c.Last>=clause.Last);
                button.Margin=new Thickness(Math.Min(depth,3)*10,i==0?5:2,0,0);
                grammarPanel.Children.Add(button);
            }

            for (int i=0;i<result.Phrases.Length;i++)
            {
                var phrase=result.Phrases[i];
                var caption=Label(12.5);
                caption.Foreground=line.Foreground;
                var expression=new Run(phrase.Text);
                caption.Inlines.Add(expression);
                caption.Inlines.Add(new Run("\u2003"+phrase.Gloss){Foreground=phonetic.Foreground});
                var row=WrapWords(caption,lookupPhrase:true);
                row.SelectableText=expression;
                row.Margin=new Thickness(0,i==0?8:3,0,1);
                row.HorizontalAlignment=HorizontalAlignment.Left;
                grammarPanel.Children.Add(row);
            }
        }

        internal static Run[] AddGrammarRuns(Span target,GrammarInput input,GrammarAnalysis result,Func<int,Brush> ink,out int[] roles)
        {
            var words=new Run[input.Tokens.Length];
            roles=new int[words.Length];
            foreach (var group in result.Groups)
                for (int i=group.First-1;i<group.Last;i++)roles[i]=group.Kind;
            foreach (var clause in result.Clauses)
                for (int i=clause.ConnectorFirst-1;i>=0 && i<clause.ConnectorLast;i++)
                    if (roles[i]!=GrammarAnalysis.ObjectComplement && roles[i]!=GrammarAnalysis.SubjectComplement) roles[i]=7;

            var detailRoles=new int[words.Length];
            foreach(var detail in result.ComplementDetails)
                for(int i=detail.First-1;i<detail.Last;i++)detailRoles[i]=detail.Kind;
            var implicitPredicate=result.ImplicitSubject ? result.Groups.FirstOrDefault(group=>group.Kind==2 &&
                !result.Clauses.Any(clause=>clause.First<=group.First && clause.Last>=group.First)) : null;

            int position=0;
            for (int i=0;i<words.Length;i++)
            {
                var token=input.Tokens[i];
                if (position<token.Start)target.Inlines.Add(new Run(input.Text.Substring(position,token.Start-position)));
                if(!token.Word)roles[i]=0;
                int role=roles[i];
                string label=role==0?null:GrammarRoles[role];
                if (role==GrammarAnalysis.ObjectComplement && detailRoles[i]!=0)
                    label+=" · "+(detailRoles[i]==2 ? "核心动词" : "内部"+GrammarRoles[detailRoles[i]]);
                if (implicitPredicate!=null && i+1>=implicitPredicate.First && i+1<=implicitPredicate.Last)
                    label+=" · 祈使句省略主语 you";
                words[i]=new Run(token.Text){ToolTip=label};
                var brush=ink(role);if(brush!=null)words[i].Foreground=brush;
                target.Inlines.Add(words[i]);
                position=token.End;
            }
            if (position<input.Text.Length)target.Inlines.Add(new Run(input.Text.Substring(position)));
            return words;
        }

        internal static string GrammarSlice(GrammarInput input,int first,int last)
        {
            int start=input.Tokens[first-1].Start;
            return input.Text.Substring(start,input.Tokens[last-1].End-start);
        }

        internal sealed class ClauseGuides : FrameworkElement
        {
            readonly TextBlock text;
            readonly TextRange[] ranges;
            readonly Pen pen;
            int selected=-1;
            internal ClauseGuides(TextBlock text,TextRange[] ranges,Brush ink)
            {
                this.text=text;this.ranges=ranges;
                pen=new Pen(ink,1) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round };
                IsHitTestVisible=false;
            }
            int highlighted;
            Run[] activeRuns;
            internal void BindRole(FrameworkElement item,int kind,int[] roles,Run[] runs)
            {
                item.Cursor=System.Windows.Input.Cursors.Hand;
                item.MouseLeftButtonUp+=(sender,e)=>{
                    bool deselect=highlighted==kind;
                    Clear();
                    if(!deselect)
                    {
                        highlighted=kind;
                        activeRuns=runs.Where((run,i)=>roles[i]==kind).ToArray();
                        foreach(var run in activeRuns)run.TextDecorations=TextDecorations.Underline;
                    }
                    e.Handled=true;
                };
            }
            internal void Toggle(int index)
            {
                if(selected==index){Clear();return;}
                Clear();
                selected=index;
                InvalidateVisual();
            }
            internal void Clear()
            {
                if(activeRuns!=null)
                {
                    foreach(var run in activeRuns)run.ClearValue(Inline.TextDecorationsProperty);
                    activeRuns=null;
                    highlighted=0;
                }
                if(selected<0)return;
                selected=-1;
                InvalidateVisual();
            }
            protected override void OnRender(DrawingContext dc)
            {
                if (selected<0 || !text.IsArrangeValid || text.RenderSize.IsEmpty) return;
                WordSurface.EachLine(ranges[selected],box=>{
                    double y=box.Bottom-3;
                    dc.DrawLine(pen,new Point(box.Left,y),new Point(box.Right,y));
                });
            }
        }
    }
}
