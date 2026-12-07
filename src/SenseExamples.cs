using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        internal Func<string,string,string,int,CancellationToken,Task<SenseExamples>> GenerateExample;
        internal int ExampleCount=1;
        CancellationTokenSource exampleRequest;
        SenseItem activeSense;
        Border openExampleDrawer;
        Action afterExampleExit;
        AnimationClock exampleExit;
        readonly List<ExampleSpeaker> exampleSpeakers=new List<ExampleSpeaker>();

        sealed class ExampleSpeaker
        {
            internal Button Button;
            internal Path Icon;
            internal Reading Reading;
        }

        sealed class SenseItem
        {
            internal Run Run;
            internal TextRange Range;
            internal string Pos,Meaning;
            internal Border Drawer;
            internal StackPanel Content;
            internal SenseSurface Surface;
        }

        // Keep meanings together when wrapping. Insert the shared example after
        // the entire visual line containing the selected meaning.
        sealed class SenseFlow : Panel
        {
            readonly Border drawer;
            readonly TranslationBubble owner;
            internal readonly TextBlock Part;
            internal double PartWidth;
            internal SenseSurface Selected;
            internal bool RevealDrawer;
            int previousDrawerRow=-1;
            double previousDrawerHeight;
            double arrangeWidth=double.PositiveInfinity;

            internal SenseFlow(TranslationBubble owner,Border drawer,TextBlock part)
            {
                this.owner=owner;
                this.drawer=drawer;
                Part=part;
                Children.Add(drawer);
                Children.Add(part);
            }

            protected override Size MeasureOverride(Size available)
            {
                double width=Math.Min(available.Width,arrangeWidth);
                Part.Measure(new Size(PartWidth,double.PositiveInfinity));
                drawer.Measure(new Size(width,double.PositiveInfinity));
                var limit=new Size(Math.Max(0,width-PartWidth),double.PositiveInfinity);
                for(int i=2;i<Children.Count;i++)Children[i].Measure(limit);
                var measured=LayoutRows(width,false);
                // Match layout rounding so a fractional pixel in ArrangeOverride never triggers an unexpected wrap.
                return new Size(Math.Ceiling(measured.Width)+1,Math.Ceiling(measured.Height));
            }

            protected override Size ArrangeOverride(Size finalSize)
            {
                var arranged=LayoutRows(finalSize.Width,true);
                if(arranged.Height>finalSize.Height+.5 && finalSize.Width>0 && finalSize.Width<arrangeWidth-.5)
                {
                    arrangeWidth=finalSize.Width;
                    InvalidateMeasure();
                }
                else if(arrangeWidth<double.PositiveInfinity && finalSize.Width>arrangeWidth+1)
                {
                    arrangeWidth=double.PositiveInfinity;
                    InvalidateMeasure();
                }
                return finalSize;
            }

            Size LayoutRows(double width,bool arrange)
            {
                double y=0,widest=PartWidth;
                int drawerRow=-1,following=-1;
                if(arrange)Part.Arrange(new Rect(0,0,PartWidth,Part.DesiredSize.Height));
                int i=2;
                while(i<Children.Count)
                {
                    double x=PartWidth,height=0;
                    bool selected=false;
                    int first=i;
                    while(i<Children.Count)
                    {
                        var child=Children[i];
                        var size=child.DesiredSize;
                        if(i>first && x+size.Width>width+.001)break;
                        if(arrange)child.Arrange(new Rect(x,y,size.Width,size.Height));
                        x+=size.Width;
                        height=Math.Max(height,size.Height);
                        selected|=child==Selected;
                        i++;
                    }
                    y+=height;
                    widest=Math.Max(widest,x);
                    if(selected && drawer.Visibility==Visibility.Visible)
                    {
                        drawerRow=first;following=i;
                        y=Math.Max(y,Part.DesiredSize.Height);
                        if(arrange)drawer.Arrange(new Rect(0,y,Math.Min(width,drawer.MaxWidth),drawer.DesiredSize.Height));
                        y+=drawer.DesiredSize.Height;
                        widest=Math.Max(widest,drawer.DesiredSize.Width);
                    }
                }
                if(arrange)
                {
                    var shifts=new RowMotion();
                    bool animate=owner.CanAnimateContent;
                    for(int n=2;n<Children.Count;n++)shifts.Follow((FrameworkElement)Children[n],animate);
                    if(RevealDrawer && animate && drawerRow>=0)RevealGap(drawerRow,following);
                    RevealDrawer=false;
                    previousDrawerRow=drawerRow;
                    previousDrawerHeight=drawerRow<0 ? 0 : drawer.RenderSize.Height;
                }
                return new Size(widest,Math.Max(y,Part.DesiredSize.Height));
            }

            // Uncover the example inside the space actually opening between the moving
            // meanings. Moving the drawer to a later line can open this gap from below.
            void RevealGap(int row,int following)
            {
                double height=drawer.RenderSize.Height;
                if(height<=0)return;
                var anchorShift=Selected.RenderTransform as TranslateTransform;
                double top=anchorShift==null ? 0 : anchorShift.Y;
                double bottom=top+(row==previousDrawerRow ? previousDrawerHeight : 0);
                if(following<Children.Count)
                {
                    var next=Children[following];
                    var shift=next.RenderTransform as TranslateTransform;
                    bottom=VisualTreeHelper.GetOffset(next).Y+(shift==null ? 0 : shift.Y)-VisualTreeHelper.GetOffset(drawer).Y;
                }
                top=Math.Max(0,Math.Min(height,top));
                bottom=Math.Max(top,Math.Min(height,bottom));
                if(top<.25 && height-bottom<.25)return;
                double bleed=BubblePanel.InkBleed;
                var start=new Rect(-bleed,top,drawer.RenderSize.Width+2*bleed,bottom-top);
                var end=new Rect(-bleed,0,start.Width,height);
                var clip=new RectangleGeometry(start);
                var reveal=new RectAnimation(start,end,TimeSpan.FromMilliseconds(RowMotion.Duration)){
                    EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}};
                reveal.Completed+=delegate {if(drawer.Clip==clip)drawer.Clip=null;};
                drawer.Clip=clip;
                clip.BeginAnimation(RectangleGeometry.RectProperty,reveal);
            }
        }

        sealed class SenseSurface : Grid
        {
            internal readonly TextBlock Text;
            readonly Func<bool> available;
            readonly Action<SenseItem> select;
            readonly bool motion;
            readonly List<SenseItem> items=new List<SenseItem>();
            readonly WordSurface.Highlight highlight;
            struct Fragment {internal Rect Bounds;internal SenseItem Item;}
            readonly List<Fragment> fragments=new List<Fragment>();
            bool boundsValid;
            SenseItem shown,pressedItem;
            Point pressedAt,pressedOrigin;

            internal SenseSurface(TextBlock text,bool motion,Func<bool> available,Action<SenseItem> select)
            {
                Text=text;this.motion=motion;this.available=available;this.select=select;
                TextOptions.SetTextRenderingMode(text,TextRenderingMode.Grayscale);
                Margin=text.Margin;text.Margin=new Thickness();
                HorizontalAlignment=text.HorizontalAlignment;
                VerticalAlignment=text.VerticalAlignment;
                highlight=new WordSurface.Highlight(text);
                Children.Add(highlight);Children.Add(text);
                IsVisibleChanged+=delegate { if(!IsVisible)Reset(); };
                Unloaded+=delegate { Reset(); };
            }
            internal void AddItem(SenseItem item) {
                item.Range=new TextRange(item.Run.ContentStart,item.Run.ContentEnd);items.Add(item);boundsValid=false;
            }
            internal static SenseSurface From(DependencyObject node)
            {
                while(node!=null && !(node is SenseSurface))
                    node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
                return node as SenseSurface;
            }
            protected override Size ArrangeOverride(Size size)
            {
                var arranged=base.ArrangeOverride(size);boundsValid=false;
                if(IsMouseOver && IsVisible && Mouse.Captured==null && available())Hover(Hit(Mouse.GetPosition(Text)));
                return arranged;
            }
            SenseItem Hit(Point point)
            {
                if(!Text.IsArrangeValid||!new Rect(Text.RenderSize).Contains(point))return null;
                if(!boundsValid){
                    fragments.Clear();
                    var host=(IContentHost)Text;
                    foreach(var item in items){
                        foreach(var rect in host.GetRectangles(item.Run))fragments.Add(new Fragment{Bounds=rect,Item=item});
                        var separator=item.Run.NextInline as Run;
                        if(separator!=null && separator.Text=="；")
                            foreach(var rect in host.GetRectangles(separator))fragments.Add(new Fragment{Bounds=rect,Item=item});
                    }
                    boundsValid=true;
                }
                foreach(var part in fragments)if(part.Bounds.Contains(point))return part.Item;
                return null;
            }
            void Hover(SenseItem item)
            {
                Cursor=item!=null ? Cursors.Hand : null;
                if(item==shown)return;
                bool wasLit=shown!=null;shown=item;
                highlight.Range=item==null?null:item.Range;
                if(!wasLit || item==null)highlight.Fade(item!=null,item==null || !motion,false);
            }
            internal bool Press(Point point)
            {
                if(!available())return false;
                var hit=Hit(point);
                if(hit==null)return false;
                Hover(hit);
                if(!CaptureMouse())return false;
                pressedAt=Text.PointToScreen(point);
                pressedOrigin=Text.PointToScreen(new Point());
                pressedItem=hit;
                return true;
            }
            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if(!available() || (Mouse.Captured!=null && Mouse.Captured!=this)){Hover(null);return;}
                var hit=Hit(e.GetPosition(Text));
                Hover(hit);
            }
            internal void Finish(Point point,bool over)
            {
                var hit=over&&available()?Hit(point):null;
                var item=pressedItem;pressedItem=null;
                bool movedUnderClick=false;
                if(item!=null && hit!=item && IsVisible && available())
                {
                    var dpi=VisualTreeHelper.GetDpi(Text);
                    double dx=SystemParameters.MinimumHorizontalDragDistance*dpi.DpiScaleX;
                    double dy=SystemParameters.MinimumVerticalDragDistance*dpi.DpiScaleY;
                    var pointer=Text.PointToScreen(point)-pressedAt;
                    var row=Text.PointToScreen(new Point())-pressedOrigin;
                    movedUnderClick=Math.Abs(pointer.X)<dx && Math.Abs(pointer.Y)<dy &&
                        (Math.Abs(row.X)>=dx || Math.Abs(row.Y)>=dy);
                }
                if(IsMouseCaptured)ReleaseMouseCapture();
                Hover(hit);
                if(item!=null && (item==hit || movedUnderClick))select(item);
            }
            protected override void OnLostMouseCapture(MouseEventArgs e)
            {
                base.OnLostMouseCapture(e);
                pressedItem=null;Hover(null);
            }
            protected override void OnMouseEnter(MouseEventArgs e)
            {
                base.OnMouseEnter(e);
                if(available() && Mouse.Captured==null)Hover(Hit(e.GetPosition(Text)));
            }
            protected override void OnMouseLeave(MouseEventArgs e)
            {
                base.OnMouseLeave(e);
                if(!IsMouseCaptured)Hover(null);
            }
            internal void Reset()
            {
                if(IsMouseCaptured)ReleaseMouseCapture();
                pressedItem=null;Hover(null);boundsValid=false;
            }
        }

        static List<string> SplitSenseMeanings(string text)
        {
            var parts=new List<string>();
            if(String.IsNullOrWhiteSpace(text))return parts;
            int depth=0,start=0;
            for(int i=0;i<text.Length;i++)
            {
                char c=text[i];
                if(c=='(' || c=='（')depth++;
                else if((c==')' || c=='）') && depth>0)depth--;
                else if(depth==0 && (c=='；' || c==';'))
                {
                    string seg=text.Substring(start,i-start).Trim();
                    if(seg.Length>0)parts.Add(seg);
                    start=i+1;
                }
            }
            string tail=text.Substring(start).Trim();
            if(tail.Length>0)parts.Add(tail);
            return parts;
        }

        Border CreateExampleDrawer(out StackPanel content)
        {
            content=new StackPanel();
            var bar=new Border {
                Width=2,CornerRadius=new CornerRadius(1),Margin=new Thickness(0,2,8,2),
                Background=phonetic.Foreground,Opacity=SystemParameters.HighContrast ? 1 : .35
            };
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.Children.Add(bar);
            Grid.SetColumn(content,1);grid.Children.Add(content);
            var drawer=new Border {
                Child=grid,Padding=new Thickness(2,5,2,3),MaxWidth=296,Visibility=Visibility.Collapsed
            };
            return drawer;
        }

        void StopExampleSpeech()
        {
            if(speech.Current!=null && exampleSpeakers.Exists(s=>s.Reading==speech.Current))speech.Stop();
        }
        void ClearExampleSpeakers()
        {
            StopExampleSpeech();
            exampleSpeakers.Clear();
        }
        void UpdateExampleSpeakers()
        {
            foreach(var item in exampleSpeakers)
            {
                bool playing=speech.Current==item.Reading;
                item.Icon.Data=playing ? StopShape : SpeakerShape;
                string label=playing ? "停止朗读" : "朗读例句";
                item.Button.ToolTip=label;
                AutomationProperties.SetName(item.Button,label);
                item.Button.IsEnabled=recording==null;
                FadeAction(item.Button,playing);
            }
        }
        void ClearExampleSelection()
        {
            var op=exampleRequest;exampleRequest=null;
            if(op!=null)op.Cancel();
            StopExampleSpeech();
            if(activeSense!=null){activeSense.Run.TextDecorations=null;activeSense=null;}
            afterExampleExit=null;
            if(openExampleDrawer!=null)openExampleDrawer.IsHitTestVisible=false;
        }
        void HideExampleDrawer()
        {
            exampleExit=null;
            ClearExampleSpeakers();
            var drawer=openExampleDrawer;openExampleDrawer=null;
            if(drawer==null)return;
            drawer.Visibility=Visibility.Collapsed;
            drawer.Clip=null;
            drawer.BeginAnimation(OpacityProperty,null);
            drawer.ClearValue(RenderTransformProperty);
            drawer.IsHitTestVisible=true;
        }
        void CancelExample()
        {
            ClearExampleSelection();
            HideExampleDrawer();
        }
        void ChangeExample(Action next)
        {
            var drawer=openExampleDrawer;
            if(drawer==null || !CanAnimateContent)
            {
                afterExampleExit=null;
                HideExampleDrawer();
                if(next!=null)next();
                return;
            }
            afterExampleExit=next;
            if(exampleExit!=null)return; // New clicks and fast responses replace the pending content.
            drawer.IsHitTestVisible=false;
            var slide=drawer.RenderTransform as TranslateTransform;
            if(slide!=null)slide.BeginAnimation(TranslateTransform.YProperty,ContentTween(slide.Y,-3,95,EasingMode.EaseIn));
            var clock=ContentTween(drawer.Opacity,0,95,EasingMode.EaseIn).CreateClock();
            exampleExit=clock;
            clock.Completed+=delegate {
                if(exampleExit!=clock)return;
                var present=afterExampleExit;afterExampleExit=null;
                HideExampleDrawer();
                if(present!=null)present();
            };
            drawer.ApplyAnimationClock(OpacityProperty,clock);
        }
        void PresentExample(SenseItem item,Action populate)
        {
            ChangeExample(delegate {
                var drawer=item.Drawer;
                var flow=(SenseFlow)drawer.Parent;
                flow.Selected=item.Surface;
                flow.RevealDrawer=true;
                populate();
                drawer.Visibility=Visibility.Visible;
                openExampleDrawer=drawer;
                flow.InvalidateMeasure();
                if(!CanAnimateContent)return;
                var slide=new TranslateTransform();
                drawer.RenderTransform=slide;
                slide.BeginAnimation(TranslateTransform.YProperty,ContentTween(-4,0,RowMotion.Duration,EasingMode.EaseOut));
                drawer.BeginAnimation(OpacityProperty,ContentTween(0,1,RowMotion.Duration,EasingMode.EaseOut));
            });
        }
        void PresentExampleNotice(SenseItem item,string message,double size)
        {
            PresentExample(item,delegate {
                item.Content.Children.Clear();
                var notice=Label(size);notice.Text=message;notice.Foreground=phonetic.Foreground;
                item.Content.Children.Add(notice);
            });
        }

        async void ToggleSenseExample(SenseItem item)
        {
            var source=reading;
            if(closing || !expanded || source==null || source.DictionaryWord==null || GenerateExample==null)return;
            bool collapse=activeSense==item;
            ClearExampleSelection();
            if(collapse){ChangeExample(null);return;}
            activeSense=item;
            item.Run.TextDecorations=TextDecorations.Underline;
            string word=source.DictionaryWord;
            int count=ExampleCount==2 ? 2 : 1;
            string key=(item.Pos??"").ToLowerInvariant()+"\t"+item.Meaning+"\t"+count;
            SenseExamples cached=null;
            if(source.SenseExamples!=null)source.SenseExamples.TryGetValue(key,out cached);
            using(var operation=new CancellationTokenSource())
            {
                exampleRequest=operation;
                try
                {
                    var request=GenerateExample(word,item.Pos,item.Meaning,count,operation.Token);
                    if(!request.IsCompleted)
                    {
                        if(CanAnimateContent)await Task.WhenAny(request,Task.Delay(140,operation.Token));
                        if(!request.IsCompleted && !operation.IsCancellationRequested && !closing && expanded && activeSense==item && reading==source)
                            PresentExampleNotice(item,"正在生成例句…",13);
                    }
                    var result=await request;
                    if(operation.IsCancellationRequested || closing || !expanded || activeSense!=item || reading!=source)return;
                    if(result!=null && result.Items!=null && result.Items.Length>0)
                        VocabStore.Local.EnrichExample(word,result.Items[0].Sentence,result.Items[0].Translation);
                    PresentExample(item,()=>RenderSenseExamples(item.Content,result.Items,word));
                    usageLabel=ReferenceEquals(cached,result)
                        ? Gemini.Usage.LocalReuse(result.Tokens==null ? null : result.Tokens.ModelId)
                        : result.Tokens.Label(true);
                    meterNotice=null;RefreshMeter();
                }
                catch(Exception ex)
                {
                    if(operation.IsCancellationRequested || closing || !expanded || activeSense!=item || reading!=source)return;
                    string reason=ex is OperationCanceledException ? "例句请求超时。" :
                        ex is System.Net.Http.HttpRequestException ? "无法连接当前 API。" : ex.Message;
                    PresentExampleNotice(item,reason+" 可再次点击重试。",12.5);
                    item.Run.TextDecorations=null;
                    activeSense=null;
                }
                finally { if(exampleRequest==operation)exampleRequest=null; }
            }
        }

        void RenderSenseExamples(StackPanel hostPanel,DictionaryExample[] items,string word)
        {
            ClearExampleSpeakers();
            hostPanel.Children.Clear();
            var source=reading;
            for(int i=0;i<items.Length;i++)
            {
                var ex=items[i];
                var sentence=Label(13.5);
                sentence.Foreground=line.Foreground;
                sentence.LineHeight=19;
                if(i>0)sentence.Margin=new Thickness(0,6,0,0);
                var textSpan=new Span();
                AddBoldTargetRuns(textSpan.Inlines,ex.Sentence,word);
                sentence.Inlines.Add(textSpan);
                var words=WrapWords(sentence);
                words.SelectableText=textSpan;
                string spoken=StripBoldMarkers(ex.Sentence).Trim();
                if(source!=null && spoken.Length>0)
                {
                    var exReading=new Reading {
                        Selection=spoken,
                        FirstLanguage=source.FirstLanguage,
                        SecondLanguage=source.SecondLanguage,
                        Result=new Translation { direction=source.SecondLanguage+"-"+source.FirstLanguage }
                    };
                    var icon=Glyph("M0,0");icon.Data=SpeakerShape;
                    icon.Stroke=speaker.Stroke;
                    var button=IconButton(icon,"朗读例句",inkOffsetY:-.375);
                    button.Width=22;button.Height=19;
                    button.Opacity=0;button.IsHitTestVisible=false;
                    button.IsKeyboardFocusedChanged+=delegate { UpdateHoverActions(); };
                    button.IsMouseCapturedChanged+=delegate { UpdateHoverActions(); };
                    button.Click+=async delegate {
                        if(recording!=null || closing)return;
                        string error=await speech.Toggle(exReading,this);
                        if(error!=null && reading==source && !closing)ActionNotice(error);
                    };
                    var actions=new InlineActions();
                    InlineActions.Place(button,actions,0);
                    actions.Fit(sentence,spoken);
                    exampleSpeakers.Add(new ExampleSpeaker { Button=button, Icon=icon, Reading=exReading });
                }
                hostPanel.Children.Add(words);
                var trans=Label(12.5);
                trans.Text=ex.Translation;
                trans.Foreground=phonetic.Foreground;
                trans.LineHeight=18;
                trans.Margin=new Thickness(0,1,0,0);
                hostPanel.Children.Add(trans);
            }
            UpdateExampleSpeakers();
        }

        static string StripBoldMarkers(string sentence)
        {
            return Regex.Replace(sentence ?? "",@"\*\*([^*]+)\*\*","$1");
        }

        static void AddBoldTargetRuns(InlineCollection target,string sentence,string word)
        {
            var matches=Regex.Matches(sentence,@"\*\*([^*]+)\*\*");
            if(matches.Count>0)
            {
                int at=0;
                foreach(Match m in matches)
                {
                    if(m.Index>at)target.Add(new Run(sentence.Substring(at,m.Index-at)));
                    target.Add(new Run(m.Groups[1].Value){FontWeight=FontWeights.SemiBold});
                    at=m.Index+m.Length;
                }
                if(at<sentence.Length)target.Add(new Run(sentence.Substring(at)));
                return;
            }
            if(!String.IsNullOrEmpty(word))
            {
                var m=Regex.Match(sentence,@"(?<![\p{L}\p{N}])"+Regex.Escape(word)+@"[\p{L}]*(?![\p{L}\p{N}])",
                    RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
                if(m.Success)
                {
                    if(m.Index>0)target.Add(new Run(sentence.Substring(0,m.Index)));
                    target.Add(new Run(m.Value){FontWeight=FontWeights.SemiBold});
                    if(m.Index+m.Length<sentence.Length)target.Add(new Run(sentence.Substring(m.Index+m.Length)));
                    return;
                }
            }
            target.Add(new Run(sentence));
        }
    }
}
