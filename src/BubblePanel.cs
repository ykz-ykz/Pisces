using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    // Measure the text at its destination width. Only the glass viewport changes on each animation frame.
    internal sealed class BubblePanel : Panel
    {
        static readonly DependencyProperty ViewSizeProperty=DependencyProperty.Register("ViewSize",typeof(Size),
            typeof(BubblePanel),new FrameworkPropertyMetadata(new Size(),FrameworkPropertyMetadataOptions.AffectsArrange));
        readonly FrameworkElement content;
        readonly FrameworkElement summary,actions;
        readonly TranslateTransform actionOffset=new TranslateTransform();
        readonly RectangleGeometry viewport=new RectangleGeometry();
        readonly RectangleGeometry summaryClip=new RectangleGeometry();
        readonly Func<Size,Size,Point> offset;
        Size envelope;
        long transition;
        internal Size Target { get; private set; }
        internal Rect VisibleBounds { get; private set; }
        // Keep one nearby backing surface through expansion, contraction and reversal.
        // Only unusually tall content needs space beyond the normal dictionary viewport.
        internal const double ReservedHeight=448;
        internal const double InkBleed=8;

        public BubblePanel(FrameworkElement content, FrameworkElement summary, FrameworkElement actions, Func<Size,Size,Point> offset)
        {
            this.content=content;
            this.summary=summary;
            this.actions=actions;
            this.offset=offset;
            content.Clip=viewport;
            actions.RenderTransform=actionOffset;
            IsVisibleChanged+=delegate { if (!IsVisible) SnapToTarget(); };
        }
        void SnapToTarget()
        {
            transition++;
            SetValue(ViewSizeProperty,Target);
            BeginAnimation(ViewSizeProperty,null);
            var settled=new Size(Math.Max(MaxWidth,Target.Width),Math.Max(ReservedHeight,Target.Height));
            if(envelope!=settled){envelope=settled;InvalidateMeasure();}
        }
        protected override Size MeasureOverride(Size available)
        {
            content.Measure(new Size(MaxWidth,Double.PositiveInfinity));
            var next=new Size(Math.Max(MinWidth,Math.Ceiling(content.DesiredSize.Width)),Math.Ceiling(content.DesiredSize.Height));
            if(next!=Target)
            {
                var from=VisibleBounds.Size;
                bool animate=IsVisible && IsLoaded && ActualHeight>0 && from.Height>0 && SystemParameters.ClientAreaAnimation;
                Target=next;
                if(animate)
                {
                    // Until the new clock's first tick WPF can render the base value once.
                    SetValue(ViewSizeProperty,from);
                    // Reserve the larger transparent backing window once; the glass animates inside it.
                    envelope=new Size(Math.Max(from.Width,next.Width),Math.Max(from.Height,next.Height));
                    double distance=Math.Max(Math.Abs(next.Width-from.Width),Math.Abs(next.Height-from.Height));
                    var duration=TimeSpan.FromMilliseconds(Math.Min(340,170+distance*.55));
                    var animation=new SizeAnimation(from,next,duration) { EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut } };
                    // Reversing twice can produce the same destination on three different
                    // clocks. Only the latest clock owns the final layout.
                    long current=++transition;
                    animation.Completed+=delegate { if(transition==current) SnapToTarget(); };
                    BeginAnimation(ViewSizeProperty,animation);
                }
                else SnapToTarget();
            }
            envelope=new Size(Math.Max(envelope.Width,MaxWidth),Math.Max(envelope.Height,ReservedHeight));
            foreach(UIElement layer in Children) if(layer!=content) layer.Measure(envelope);
            return envelope;
        }
        protected override Size ArrangeOverride(Size backing)
        {
            var shown=(Size)GetValue(ViewSizeProperty);
            var origin=offset(backing,shown);
            VisibleBounds=new Rect(origin,shown);
            foreach(UIElement layer in Children) if(layer!=content) layer.Arrange(VisibleBounds);
            // Keep the controls against the moving right edge and reveal the new text without stretching its glyphs.
            content.Arrange(new Rect(origin,Target));
            var padding=content.Margin;
            double width=Math.Max(0,shown.Width-padding.Left-padding.Right);
            double height=Math.Max(0,shown.Height-padding.Top-padding.Bottom);
            double left=Math.Min(InkBleed,padding.Left),top=Math.Min(InkBleed,padding.Top);
            double right=Math.Min(InkBleed,padding.Right),bottom=Math.Min(InkBleed,padding.Bottom);
            viewport.Rect=new Rect(-left,-top,width+left+right,height+top+bottom);
            actionOffset.X=shown.Width-Target.Width;
            if(shown.Width<Target.Width)
            {
                summaryClip.Rect=new Rect(-left,-top,Math.Max(0,width-actions.DesiredSize.Width)+left,summary.ActualHeight+top+bottom);
                summary.Clip=summaryClip;
            }
            else summary.Clip=null;
            return backing;
        }
    }
}
