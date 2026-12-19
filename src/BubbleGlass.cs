using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Pisces
{
    // Both popup faces use this stack. The host supplies desktop frames and arranges the content above it.
    internal sealed class BubbleGlass : Grid
    {
        internal static readonly Thickness FrameMargin=new Thickness(13,11,13,16);
        readonly GlassFace underGlow;
        readonly Grid shadows=new Grid();
        internal readonly GlassFace Surface;
        readonly LinearGradientBrush glint;
        readonly RotateTransform orbit=new RotateTransform(0,.5,.5),tilt=new RotateTransform(0,.5,.5);
        readonly bool transparency,motion;
        double tiltTarget;
        const double SmallScale=.90;
        // WPF keeps a fading Popup HWND alive for 150 ms after releasing mouse capture.
        static readonly TimeSpan ExitDuration=TimeSpan.FromMilliseconds(150);

        public BubbleGlass(bool transparency,bool motion)
        {
            this.transparency=transparency;this.motion=motion;
            IsHitTestVisible=false;
            var spill=new LinearGradientBrush(Colors.Transparent,Color.FromArgb(128,205,232,250),90);
            spill.GradientStops.Insert(1,new GradientStop(Colors.Transparent,.78));
            underGlow=new GlassFace(spill) {Margin=new Thickness(6,0,6,0),
                RenderTransform=new TranslateTransform(0,3),Effect=new BlurEffect {Radius=7}};
            shadows.Children.Add(underGlow);
            // With software WPF a live blur is otherwise recomputed for every
            // desktop change. The shadow pixels are independent of the glass.
            if(GlassQuality.RenderTier==0)shadows.CacheMode=new BitmapCache();
            Children.Add(shadows);
            var direction=new TransformGroup();
            direction.Children.Add(tilt);direction.Children.Add(orbit);
            glint=new LinearGradientBrush {StartPoint=new Point(0,0),EndPoint=new Point(1,1),RelativeTransform=direction};
            glint.GradientStops.Add(new GradientStop(Color.FromArgb(182,250,253,255),.09));
            glint.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255),.38));
            glint.GradientStops.Add(new GradientStop(Color.FromArgb(0,255,255,255),.63));
            glint.GradientStops.Add(new GradientStop(Color.FromArgb(144,234,247,251),.91));
            if(!SystemParameters.HighContrast)
            {
                // Cache the soft shadow independently of the live desktop texture.
                shadows.Children.Add(new GlassFace(Brush(47,63,80,48)) {
                    Effect=new BlurEffect {Radius=19},RenderTransform=new TranslateTransform(0,5),CacheMode=new BitmapCache()});
            }
            var edge=transparency ? new Pen(glint,.9) : SystemParameters.HighContrast ? new Pen(SystemColors.WindowTextBrush,1) : null;
            Surface=new GlassFace(null,edge);
            Children.Add(Surface);
        }
        static SolidColorBrush Brush(byte r,byte g,byte b,byte a)
        {
            var brush=new SolidColorBrush(Color.FromArgb(a,r,g,b));brush.Freeze();return brush;
        }
        internal void SetOpaqueMaterial(double tone)
        {
            shadows.Clip=null;
            underGlow.Visibility=Visibility.Collapsed;
            Surface.Material=SystemParameters.HighContrast ? SystemColors.WindowBrush :
                tone>=.5 ? Brush(28,34,42,255) : Brush(246,248,251,255);
            SetTone(tone);
        }
        internal void Present(WriteableBitmap image,int width,int height,double tone)
        {
            shadows.Clip=null;
            if(underGlow.Visibility!=Visibility.Visible)underGlow.Visibility=Visibility.Visible;
            var brush=Surface.Material as ImageBrush;
            if(brush==null || brush.ImageSource!=image)
            {
                brush=new ImageBrush(image){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute};
                Surface.Material=brush;
            }
            var viewport=new Rect(0,0,width,height);
            if(brush.Viewbox!=viewport)brush.Viewbox=viewport;
            SetTone(tone);
        }
        internal void PresentDirect(double tone)
        {
            // With the plate behind WPF, its shadow must not darken the interior.
            if(shadows.Clip==null)CutShadow(RenderSize);
            Surface.Material=null;
            underGlow.Visibility=Visibility.Visible;
            SetTone(tone);
        }
        void CutShadow(Size size)
        {
            var r=LiquidLens.Radius(size.Width,size.Height);
            shadows.Clip=new CombinedGeometry(GeometryCombineMode.Exclude,
                new RectangleGeometry(new Rect(-32,-32,size.Width+64,size.Height+64)),
                new RectangleGeometry(new Rect(size),r,r));
        }
        protected override Size ArrangeOverride(Size size)
        {
            if(shadows.Clip!=null && RenderSize!=size)CutShadow(size);
            return base.ArrangeOverride(size);
        }
        void SetTone(double tone)
        {
            double edge=.80-.47*tone,glow=.71-.43*tone;
            if(glint.Opacity!=edge)glint.Opacity=edge;
            if(underGlow.Opacity!=glow)underGlow.Opacity=glow;
        }
        internal void TrackPointer(double relativeX)
        {
            if(!motion || !transparency)return;
            double target=Math.Max(-32,Math.Min(32,64*(relativeX-.5)));
            if(Math.Abs(target-tiltTarget)<=2)return;
            tiltTarget=target;
            tilt.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(tilt.Angle,target,TimeSpan.FromMilliseconds(120))
                {EasingFunction=new QuadraticEase {EasingMode=EasingMode.EaseOut}});
        }
        internal void StartGlint()
        {
            if(!motion || !transparency)return;
            orbit.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(-24,0,TimeSpan.FromMilliseconds(520))
                {EasingFunction=new SineEase {EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
        }
        internal void StopGlint()
        {
            orbit.BeginAnimation(RotateTransform.AngleProperty,null);
            tilt.BeginAnimation(RotateTransform.AngleProperty,null);
            tiltTarget=0;
        }
        internal static AnimationClock AnimateIn(UIElement body,ScaleTransform scale,EventHandler completed)
        {
            scale.ScaleX=scale.ScaleY=SmallScale;
            var grow=new DoubleAnimation(SmallScale,1,TimeSpan.FromMilliseconds(210)) {
                EasingFunction=new QuadraticEase {EasingMode=EasingMode.EaseOut}};
            var clock=grow.CreateClock();
            clock.Completed+=completed;
            scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,clock);
            scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,clock);
            body.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(140)) {
                EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut}});
            return clock;
        }
        internal static void AnimateOut(UIElement body,ScaleTransform scale,EventHandler completed,bool popupFades=false)
        {
            // A click can reverse the entrance before its first full-size frame.
            var shrink=new DoubleAnimation(scale.ScaleX,SmallScale,ExitDuration) {
                EasingFunction=new QuadraticEase {EasingMode=EasingMode.EaseOut}};
            var clock=shrink.CreateClock();
            if(completed!=null)clock.Completed+=completed;
            scale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,clock);
            scale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,clock);
            double opacity=body.Opacity;
            if(popupFades)
            {
                body.Opacity=opacity;
                body.BeginAnimation(OpacityProperty,null);
            }
            else body.BeginAnimation(OpacityProperty,new DoubleAnimation(opacity,0,ExitDuration));
        }
    }
}
