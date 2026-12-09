using System;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Pisces
{
    // The TextBlock owns layout and hit testing. Two layers beneath it crossfade exact
    // glyph ranges without changing the text, its weight or its wrapping.
    internal sealed class WordSurface : Grid
    {
        internal readonly TextBlock Text;
        // The summary can end in inline buttons. Only the translation belongs to the selection.
        internal Inline SelectableText { get; set; }
        readonly Func<bool> available;
        readonly Action<Reading> open;
        readonly bool matchRunInk,lookupPhrase;
        readonly DispatcherTimer scrollTimer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(35) };
        internal const int HoverMilliseconds=200;
        static readonly TimeSpan hoverDelay=TimeSpan.FromMilliseconds(HoverMilliseconds);
        readonly DispatcherTimer hoverTimer=new DispatcherTimer(DispatcherPriority.Input);
        ScrollViewer scroller;
        Highlight current, previous;
        TextRange candidate, shown, pinned, pressedChar, clickTarget;
        Point down;
        bool selecting;
        long since;
        internal static bool HoverReady(long started)
        {
            return started!=0 && Stopwatch.GetTimestamp()-started>=Stopwatch.Frequency*HoverMilliseconds/1000;
        }

        internal WordSurface(TextBlock text,Func<bool> available,Action<Reading> open,bool matchRunInk=false,bool lookupPhrase=false)
        {
            Text=text;this.available=available;this.open=open;this.matchRunInk=matchRunInk;
            this.lookupPhrase=lookupPhrase;
            TextOptions.SetTextRenderingMode(text,TextRenderingMode.Grayscale);
            Margin=text.Margin;text.Margin=new Thickness();
            HorizontalAlignment=text.HorizontalAlignment;
            VerticalAlignment=text.VerticalAlignment;
            current=new Highlight(text);previous=new Highlight(text);
            Children.Add(previous);Children.Add(current);Children.Add(text);
            scrollTimer.Tick+=delegate { ScrollSelection(); };
            hoverTimer.Tick+=delegate { CompleteHover(); };
            IsVisibleChanged+=delegate { if(!IsVisible)Reset(); };
            Unloaded+=delegate { Reset(); };
        }
        internal static WordSurface From(DependencyObject node)
        {
            while(node!=null && !(node is WordSurface))
                node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
            return node as WordSurface;
        }
        static bool Same(TextRange a,TextRange b)
        {
            return a==b || a!=null && b!=null && a.Start.CompareTo(b.Start)==0 && a.End.CompareTo(b.End)==0;
        }
        static bool Contains(TextRange outer,TextRange inner)
        {
            return outer!=null && inner!=null && outer.Start.CompareTo(inner.Start)<=0 && outer.End.CompareTo(inner.End)>=0;
        }
        static TextRange Cell(TextPointer start,TextPointer end,Point point)
        {
            if(start==null || end==null || start.CompareTo(end)>=0)return null;
            Rect a=start.GetCharacterRect(LogicalDirection.Forward), b=end.GetCharacterRect(LogicalDirection.Backward);
            if(a.IsEmpty || b.IsEmpty || Math.Abs(a.Y-b.Y)>Math.Min(a.Height,b.Height)*.6)return null;
            a.Union(b);
            return a.Width>.1 && a.Contains(point) ? new TextRange(start,end) : null;
        }
        TextRange Hit(Point point)
        {
            if(SelectableText is Span)
            {
                var node=Text.InputHitTest(point) as DependencyObject;
                while(node!=null && node!=Text)
                {
                    var word=node as PracticeWord;
                    if(word!=null)return new TextRange(word.Slot.ContentStart,word.Slot.ContentEnd);
                    node=node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node);
                }
            }
            var p=Text.GetPositionFromPoint(point,false);
            if(p==null)return null;
            var hit=Cell(p,p.GetNextInsertionPosition(LogicalDirection.Forward),point) ??
                Cell(p.GetNextInsertionPosition(LogicalDirection.Backward),p,point);
            if(hit==null || SelectableText==null)return hit;
            if(hit.Start.CompareTo(SelectableText.ContentStart)>=0 && hit.End.CompareTo(SelectableText.ContentEnd)<=0)return hit;
            var start=TextBoundary(hit.Start);var end=TextBoundary(hit.End);
            return start.CompareTo(end)<0 ? new TextRange(start,end) : null;
        }
        TextPointer TextBoundary(TextPointer at)
        {
            if(SelectableText==null)return at;
            if(at.CompareTo(SelectableText.ContentStart)<0)return SelectableText.ContentStart;
            return at.CompareTo(SelectableText.ContentEnd)>0 ? SelectableText.ContentEnd : at;
        }
        string PlainText(TextRange range)
        {
            if(!(SelectableText is Span))return range.Text;
            // Inline notes are visual only. Copy and follow-up translations use the original sentence.
            var result=new StringBuilder();
            for(var p=range.Start;p!=null && p.CompareTo(range.End)<0;p=p.GetNextContextPosition(LogicalDirection.Forward))
            {
                var kind=p.GetPointerContext(LogicalDirection.Forward);
                if(kind==TextPointerContext.Text)
                {
                    string run=p.GetTextInRun(LogicalDirection.Forward);
                    result.Append(run,0,Math.Min(run.Length,p.GetOffsetToPosition(range.End)));
                }
                else if(kind==TextPointerContext.EmbeddedElement)
                {
                    var word=p.GetAdjacentElement(LogicalDirection.Forward) as PracticeWord;
                    if(word!=null)result.Append(word.Spelling);
                }
            }
            return result.ToString();
        }
        Reading Context(TextRange range)
        {
            if(lookupPhrase && IsCompletePhrase(range))
                return new Reading { Before="", Selection=PlainText(range), After="", PhraseLookup=true };
            var left=range.Start.GetPositionAtOffset(-SelectionCapture.MaxContext) ?? Text.ContentStart;
            var right=range.End.GetPositionAtOffset(SelectionCapture.MaxContext) ?? Text.ContentEnd;
            return new Reading { Before=PlainText(new TextRange(TextBoundary(left),range.Start)), Selection=PlainText(range),
                After=PlainText(new TextRange(range.End,TextBoundary(right))) };
        }
        bool IsCompletePhrase(TextRange range)
        {
            return range.Start.CompareTo(SelectableText.ContentStart)==0 && range.End.CompareTo(SelectableText.ContentEnd)==0;
        }
        TextRange Word(TextRange cell)
        {
            if(cell==null)return null;
            if(lookupPhrase)return new TextRange(SelectableText.ContentStart,SelectableText.ContentEnd);
            // WPF normalizes a range around an inline UI element to adjacent run boundaries.
            if(SelectableText is Span && cell.Text!=PlainText(cell))return cell;
            if(cell.Text=="'" || cell.Text=="’")
            {
                // Entering a contraction directly over its apostrophe should hit the same word.
                var left=cell.Start.GetNextInsertionPosition(LogicalDirection.Backward);
                if(left==null)return null;
                var adjacent=WordFromLetter(new TextRange(left,cell.Start));
                return Contains(adjacent,cell) ? adjacent : null;
            }
            return WordFromLetter(cell);
        }
        TextRange WordFromLetter(TextRange cell)
        {
            if(!System.Text.RegularExpressions.Regex.IsMatch(cell.Text,@"[\p{L}\p{M}\p{N}]"))return null;
            var reading=Context(cell);
            int before=reading.Before.Length,after=reading.After.Length;
            WordBoundaries.Complete(null,reading);
            var start=WordEdge(cell.Start,before-reading.Before.Length,LogicalDirection.Backward);
            var end=WordEdge(cell.End,after-reading.After.Length,LogicalDirection.Forward);
            if(start==null || end==null)return cell;
            var word=new TextRange(start,end);
            return word.Text==reading.Selection ? word : cell;
        }
        static TextPointer WordEdge(TextPointer at,int remaining,LogicalDirection direction)
        {
            // Segmenter offsets count UTF-16 characters. WPF symbol offsets also count Run boundaries.
            while(at!=null && remaining>0)
            {
                int step=Math.Min(remaining,at.GetTextRunLength(direction));
                if(step==0)at=at.GetNextContextPosition(direction);
                else
                {
                    at=at.GetPositionAtOffset(direction==LogicalDirection.Forward ? step : -step,direction);
                    remaining-=step;
                }
            }
            return at;
        }
        internal Reading ActiveSelection()
        {
            if(!IsVisible || !available())return null;
            var range=pinned ?? (shown!=null && IsMouseOver ? shown : null);
            if(range==null || range.IsEmpty)return null;
            var next=Context(range);
            if(String.IsNullOrWhiteSpace(next.Selection))return null;
            next.Anchor=System.Windows.Forms.Cursor.Position;
            SentenceContext.Trim(next);
            return next;
        }
        internal string SelectedText()
        {
            if(!IsVisible || !available())return null;
            var range=pinned ?? (shown!=null && IsMouseOver ? shown : null);
            return range==null || range.IsEmpty ? null : PlainText(range);
        }
        void Show(TextRange range,bool immediate)
        {
            if(Same(range,shown))return;
            shown=range;
            if(!selecting)Cursor=range!=null ? Cursors.Hand : null;
            var outgoing=current;current=previous;previous=outgoing;
            previous.Fade(false,immediate);current.Range=range;
            if(matchRunInk && range!=null)
            {
                var firstCharacterEnd=range.Start.GetNextInsertionPosition(LogicalDirection.Forward);
                var inkRange=firstCharacterEnd!=null && firstCharacterEnd.CompareTo(range.End)<0
                    ? new TextRange(range.Start,firstCharacterEnd) : range;
                current.SetInk(inkRange.GetPropertyValue(TextElement.ForegroundProperty) as SolidColorBrush);
            }
            current.Fade(range!=null,immediate);
        }
        void Hover(TextRange hit)
        {
            var target=lookupPhrase ? Word(hit) : Contains(pinned,hit) ? pinned : Contains(candidate,hit) ? candidate : Word(hit);
            if(!selecting)Cursor=target!=null && Same(target,shown) ? Cursors.Hand : null;
            if(Same(candidate,target))return;
            CancelHover();
            if(lookupPhrase)
            {
                candidate=target;
                Show(target,target!=null);
                return;
            }
            Show(null,false);
            if(target==null)return;
            // Re-entering a fading word starts a fresh dwell without reviving the old glow.
            if(Same(target,previous.Range))previous.Fade(false,true);
            candidate=target;since=Stopwatch.GetTimestamp();
            hoverTimer.Interval=hoverDelay;
            hoverTimer.Start();
        }
        void CancelHover()
        {
            hoverTimer.Stop();candidate=null;since=0;
        }
        void CompleteHover()
        {
            hoverTimer.Stop();
            if(candidate==null || !IsVisible || !IsMouseOver || !available() || Mouse.Captured!=null || Mouse.LeftButton==MouseButtonState.Pressed)
            {
                CancelHover();return;
            }
            // The text can move under a stationary pointer when it wraps or scrolls.
            Hover(Hit(Mouse.GetPosition(Text)));
            if(candidate==null || hoverTimer.IsEnabled)return;
            if(HoverReady(since)){Show(candidate,false);return;}
            double elapsed=(Stopwatch.GetTimestamp()-since)*1000.0/Stopwatch.Frequency;
            hoverTimer.Interval=TimeSpan.FromMilliseconds(Math.Max(1,Math.Ceiling(HoverMilliseconds-elapsed)));
            hoverTimer.Start();
        }
        internal enum PressResult { Background, DragWindow, SelectText }

        internal PressResult Press(Point point)
        {
            var hit=Hit(point);
            Hover(hit);
            if(hit==null)return PressResult.Background;
            if(!Contains(candidate,hit) || (!lookupPhrase && !HoverReady(since)))
            {
                CancelHover();
                return PressResult.DragWindow;
            }
            var target=candidate;
            hoverTimer.Stop();Show(target,false);
            if(!CaptureMouse())return PressResult.DragWindow;
            clickTarget=target;
            pressedChar=hit;down=point;selecting=false;
            if(!Contains(pinned,hit)){pinned=null;InvalidateVisual();}
            return PressResult.SelectText;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if(!available() || (Mouse.Captured!=null && Mouse.Captured!=this))return;
            var point=e.GetPosition(Text);
            if(pressedChar==null){Hover(Hit(point));return;}
            if(!selecting && Math.Abs(point.X-down.X)<SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(point.Y-down.Y)<SystemParameters.MinimumVerticalDragDistance)return;
            selecting=true;Cursor=Cursors.IBeam;
            SelectTo(point);
            if(!scrollTimer.IsEnabled)
            {
                DependencyObject node=this;
                while(node!=null && !(node is ScrollViewer))node=VisualTreeHelper.GetParent(node);
                scroller=node as ScrollViewer;
                if(scroller!=null && scroller.ScrollableHeight>0)scrollTimer.Start();
            }
            e.Handled=true;
        }
        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            if(lookupPhrase && available() && Mouse.Captured==null)Hover(Hit(e.GetPosition(Text)));
        }
        void SelectTo(Point point)
        {
            var hit=Hit(point);
            var stop=hit==null ? Text.GetPositionFromPoint(point,true) :
                hit.Start.CompareTo(pressedChar.Start)<0 ? hit.Start : hit.End;
            if(stop==null)return;
            stop=TextBoundary(stop);
            var range=stop.CompareTo(pressedChar.Start)<0 ? new TextRange(stop,pressedChar.End) :
                new TextRange(pressedChar.Start,stop);
            if(range.Text.Length>SelectionCapture.MaxSelection)return;
            pinned=range;InvalidateVisual();Show(range,true);
        }
        void ScrollSelection()
        {
            if(!IsMouseCaptured || !selecting || scroller==null){scrollTimer.Stop();return;}
            double y=Mouse.GetPosition(scroller).Y;
            double delta=y<8 ? -14 : y>scroller.ActualHeight-8 ? 14 : 0;
            if(delta==0)return;
            scroller.ScrollToVerticalOffset(scroller.VerticalOffset+delta);
            SelectTo(Mouse.GetPosition(Text));
        }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            if(pressedChar==null)return;
            e.Handled=true;
            Finish(e.GetPosition(Text));
        }
        void Finish(Point point)
        {
            var hit=Hit(point);
            var target=!selecting && Contains(clickTarget,hit) ? clickTarget : null;
            if(selecting){candidate=pinned;since=Stopwatch.GetTimestamp();Cursor=Contains(pinned,hit) ? Cursors.Hand : null;}
            ReleaseMouseCapture();
            if(target==null || !available())return;
            var next=Context(target);
            if(String.IsNullOrWhiteSpace(next.Selection))return;
            next.Anchor=System.Windows.Forms.Cursor.Position;
            SentenceContext.Trim(next);open(next);
        }
        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            pressedChar=clickTarget=null;selecting=false;scrollTimer.Stop();scroller=null;
        }
        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if(!IsMouseCaptured){CancelHover();Show(null,false);Cursor=null;}
        }
        internal void Reset()
        {
            if(IsMouseCaptured)ReleaseMouseCapture();
            CancelHover();scrollTimer.Stop();scroller=null;pinned=pressedChar=shown=clickTarget=null;Cursor=null;
            current.Range=previous.Range=null;
            current.Fade(false,true);previous.Fade(false,true);
            InvalidateVisual();
        }
        // A fine baseline marks the exact drag selection, including spaces between words.
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if(!Text.IsArrangeValid)return;
            if(pinned==null)return;
            var pen=new Pen(Text.Foreground,1) { StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round };
            dc.PushOpacity(SystemParameters.HighContrast ? 1 : .48);
            EachLine(pinned,delegate(Rect box) {
                double y=box.Bottom-1;
                dc.DrawLine(pen,new Point(box.Left,y),new Point(box.Right,y));
            });
            dc.Pop();
        }
        internal static void EachLine(TextRange range,Action<Rect> draw)
        {
            TextPointer start=range.Start;
            while(start.CompareTo(range.End)<0)
            {
                var next=start.GetLineStartPosition(1);
                var end=next!=null && next.CompareTo(start)>0 && next.CompareTo(range.End)<0 ? next : range.End;
                Rect a=start.GetCharacterRect(LogicalDirection.Forward),b=end.GetCharacterRect(LogicalDirection.Backward);
                if(!a.IsEmpty && !b.IsEmpty && Math.Abs(b.X-a.X)>.1)
                    draw(new Rect(new Point(Math.Min(a.X,b.X),Math.Min(a.Top,b.Top)),
                        new Point(Math.Max(a.X,b.X),Math.Max(a.Bottom,b.Bottom))));
                start=end;
            }
        }
        internal sealed class Highlight : Decorator
        {
            readonly GlyphBloom bloom;
            readonly TextBlock text;
            readonly DropShadowEffect glow;
            SolidColorBrush overrideInk;
            internal TextRange Range
            {
                get { return bloom.Range; }
                set { bloom.Range=value;bloom.InvalidateVisual(); }
            }
            internal Highlight(TextBlock text, SolidColorBrush ink = null)
            {
                this.text=text;
                IsHitTestVisible=false;Opacity=0;
                Child=bloom=new GlyphBloom(text);
                if(!SystemParameters.HighContrast)
                {
                    glow=new DropShadowEffect { ShadowDepth=0,BlurRadius=Math.Max(12,Math.Min(23,text.FontSize*.98)),Opacity=1 };
                    BindInk(ink);
                    Effect=glow;
                }
            }
            internal void SetInk(SolidColorBrush ink)
            {
                if(glow!=null && overrideInk!=ink)BindInk(ink);
            }
            void BindInk(SolidColorBrush ink)
            {
                overrideInk=ink;
                BindingOperations.SetBinding(glow,DropShadowEffect.ColorProperty,ink==null
                    ? new Binding("Foreground.Color"){Source=text} : new Binding("Color"){Source=ink});
            }
            internal void Fade(bool visible,bool immediate,bool dwelt=true)
            {
                double from=Opacity,to=visible ? 1 : 0;
                BeginAnimation(OpacityProperty,null);Opacity=to;
                if(immediate || !SystemParameters.ClientAreaAnimation || from==to)return;
                // Once dwell completes, make the first painted frame legible on busy glass.
                if(visible && dwelt)from=Math.Max(.55,from);
                BeginAnimation(OpacityProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(visible ? 85 : 110))
                    {EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
            }
        }
        // Widen a copy of the shaped ink and soften its edge; the untouched TextBlock
        // draws the sharp letterforms on top, in exactly the same foreground colour.
        sealed class GlyphBloom : FrameworkElement
        {
            static readonly DependencyProperty InkColorProperty=DependencyProperty.Register("InkColor",typeof(Color),typeof(GlyphBloom),
                new PropertyMetadata(Colors.Black,delegate(DependencyObject sender,DependencyPropertyChangedEventArgs e) {
                    var ink=(Color)e.NewValue;
                    double brightness=(.2126*ink.R+.7152*ink.G+.0722*ink.B)/255;
                    ((GlyphBloom)sender).Opacity=.31+.10*brightness;
                }));
            readonly TextBlock text;
            readonly VisualBrush glyphs;
            readonly Transform[] spread=new Transform[8];
            internal TextRange Range;
            internal GlyphBloom(TextBlock text)
            {
                this.text=text;
                glyphs=new VisualBrush(text){AutoLayoutContent=false,ViewboxUnits=BrushMappingMode.Absolute};
                bool contrast=SystemParameters.HighContrast;
                double radius=contrast ? .55 : Math.Max(.65,Math.Min(1.05,text.FontSize*.046));
                for(int i=0;i<spread.Length;i++)
                {
                    double angle=i*Math.PI/4;
                    var offset=new TranslateTransform(radius*Math.Cos(angle),radius*Math.Sin(angle));
                    offset.Freeze();spread[i]=offset;
                }
                if(contrast)return;
                var softness=new BlurEffect { Radius=Math.Max(1.8,Math.Min(3.1,text.FontSize*.135)),KernelType=KernelType.Gaussian };
                softness.Freeze();Effect=softness;
                Opacity=.31;
                SetBinding(InkColorProperty,new Binding("Foreground.Color"){Source=text,Mode=BindingMode.OneWay});
            }
            protected override void OnRender(DrawingContext dc)
            {
                if(Range==null || !text.IsArrangeValid || Range.IsEmpty || text.RenderSize.IsEmpty)return;
                var bounds=new Rect(text.RenderSize);
                if(glyphs.Viewbox!=bounds)glyphs.Viewbox=bounds;
                var rangeClip=new GeometryGroup();
                EachLine(Range,delegate(Rect box) {
                    rangeClip.Children.Add(new RectangleGeometry(box));
                });
                rangeClip.Freeze();
                var ink=new DrawingGroup { ClipGeometry=rangeClip };
                using(var drawing=ink.Open())drawing.DrawRectangle(glyphs,null,bounds);
                foreach(var offset in spread)
                {
                    dc.PushTransform(offset);
                    dc.DrawDrawing(ink);
                    dc.Pop();
                }
            }
        }
    }
}
