using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        RhinePlan rhinePlan;

        void RevealRhinePlan()
        {
            if(rhinePlan!=null)rhinePlan.Reveal();
        }

        // The plate stays fixed against the lower right of the file. Its reticle,
        // membrane, moving tissue and orbit all use one centre in specimen space.
        sealed class RhinePlan
        {
            readonly LensWindow owner;
            readonly ScrollViewer scroll;
            readonly Grid layers;
            readonly StackPanel front;
            readonly Grid gauge;
            readonly Viewbox lens;
            RhineTissue tissue;
            readonly RotateTransform ring=new RotateTransform(),index=new RotateTransform();
            readonly Ellipse progress,signal;
            readonly Canvas marks;
            readonly Border bar;
            readonly TextBlock[] readings;
            readonly string[] previous;
            bool liveLens,liveGauge,pending,entering,disposed,seen,dirty=true;
            double ratio,coverage;

            static Ellipse Circle(double d,double thickness,string color)
            {
                return new Ellipse{Width=d,Height=d,Stroke=RhineArt.Ink(color),StrokeThickness=thickness};
            }

            internal RhinePlan(LensWindow window,Grid host,StackPanel labels,Grid dial)
            {
                owner=window;scroll=owner.Part<ScrollViewer>("StudyDashScroll");
                layers=host;front=labels;gauge=dial;
                bar=window.Part<Border>("StudyBookBar");
                readings=new[]{
                    window.Part<TextBlock>("StudyTodayText"),window.Part<TextBlock>("StudyGoalText"),
                    window.Part<TextBlock>("StudyPercentText"),window.Part<TextBlock>("StudyQueueText"),
                    window.Part<TextBlock>("StudyActivePlanTitle"),window.Part<TextBlock>("StudyActivePlanProgress"),
                    window.Part<TextBlock>("StudyStreakText")};
                previous=new string[readings.Length];
                ratio=window.studyTodayRatio;
                coverage=window.studyPlanRatio;

                var sample=new Canvas{Width=384,Height=384,UseLayoutRounding=false,SnapsToDevicePixels=false};
                var cell=new Image{Width=375,Height=375,Source=RhineArt.Picture("Matrix")};
                RenderOptions.SetBitmapScalingMode(cell,BitmapScalingMode.HighQuality);
                At(sample,cell,4.5,4.5);
                At(sample,Circle(356,2.5,"#F5FFFFFF"),14,14);
                At(sample,new Path{Stroke=RhineArt.Ink("#80564C40"),StrokeThickness=1.65,
                    Data=Geometry.Parse("M169,192H215 M192,169V215 M26,79H50 M38,67V91")},0,0);
                // The travelling endpoint and its short amber trace share the same transform.
                var carrier=new Canvas{Width=384,Height=384,RenderTransform=index,RenderTransformOrigin=new Point(.5,.5)};
                At(carrier,new Path{Stroke=RhineArt.Ink("#9FEB882C"),StrokeThickness=2,
                    Data=Geometry.Parse("M15.25,192 A176.75,176.75 0 0 1 18.63,157.51")},0,0);
                signal=new Ellipse{Width=11,Height=11,Fill=RhineArt.Ink("#F08019")};
                At(carrier,signal,13.13,152.01);
                At(sample,carrier,0,0);
                lens=new Viewbox{Child=sample,IsHitTestVisible=false,UseLayoutRounding=false,SnapsToDevicePixels=false,
                    HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom};
                FitSpecimen(300);
                layers.Children.Add(lens);
                layers.Children.Add(new Border{Background=RhineArt.Wash("#FFF1EFE9","#00F1EFE9",34),IsHitTestVisible=false});
                layers.Children.Add(front);

                // Clockwise from twelve, exactly 45 DIP across the centreline.
                progress=Circle(47,2,"#141813");
                progress.StrokeDashCap=PenLineCap.Round;
                progress.StrokeDashArray=new DoubleCollection{Math.PI*22.5,Math.PI*22.5};
                progress.RenderTransformOrigin=new Point(.5,.5);
                progress.RenderTransform=new RotateTransform(-90);
                progress.Visibility=Visibility.Hidden;
                marks=new Canvas{Width=51,Height=51,IsHitTestVisible=false,
                    RenderTransformOrigin=new Point(.5,.5),RenderTransform=ring};
                var track=Circle(35.75,.75,"#827F78");
                track.StrokeDashArray=new DoubleCollection{Math.PI*17.5/.75,Math.PI*17.5/.75};
                At(marks,track,7.625,7.625);
                foreach(double angle in new[]{0d,Math.PI})
                    At(marks,new Ellipse{Width=3.9,Height=3.9,Fill=RhineArt.Ink("#EF8018")},
                        23.55+17.5*Math.Cos(angle),23.55+17.5*Math.Sin(angle));
                dial.Children.Add(progress);dial.Children.Add(marks);
                index.Angle=20;ring.Angle=36;
                layers.Loaded+=OnLoad;layers.Unloaded+=OnUnload;
                layers.SizeChanged+=OnResize;
                lens.SizeChanged+=OnLensResize;
                layers.IsVisibleChanged+=OnVisibility;
                gauge.IsVisibleChanged+=OnVisibility;
                scroll.ScrollChanged+=OnScroll;
                window.StateChanged+=OnWindowState;
            }

            void FitSpecimen(double width,double height=154)
            {
                // The cropped disc occupies 65.5% of its diameter vertically.
                // Keep its upper rim below the plan link, even on a wide short desk.
                double maxDiameter=Math.Min(240,(Math.Max(154,height)-46)/.655);
                double d=Math.Min(maxDiameter,Math.Max(96,(width-144)/.82));
                if(Math.Abs(lens.Width-d)<.25)return;
                lens.Width=lens.Height=d;
                lens.Margin=new Thickness(0,0,-d*.145,-d*.345);
            }
            void OnLoad(object sender,RoutedEventArgs e)
            {
                // The desktop can reparent a loaded subtree without an intervening Unloaded.
                SystemParameters.StaticPropertyChanged-=OnSystem;
                SystemParameters.StaticPropertyChanged+=OnSystem;
                RefreshFlow();
                if(dirty)Queue(!seen);
            }
            void OnUnload(object sender,RoutedEventArgs e)
            {
                SystemParameters.StaticPropertyChanged-=OnSystem;
                RefreshFlow();
            }
            void OnResize(object sender,SizeChangedEventArgs e){FitSpecimen(e.NewSize.Width,e.NewSize.Height);RefreshFlow();}
            void OnLensResize(object sender,SizeChangedEventArgs e){RefreshFlow();}
            void OnVisibility(object sender,DependencyPropertyChangedEventArgs e)
            {
                RefreshFlow();
                if((bool)e.NewValue && dirty)Queue(false);
            }
            void OnScroll(object sender,ScrollChangedEventArgs e){if(e.OriginalSource==scroll)RefreshFlow();}
            void OnWindowState(object sender,EventArgs e)
            {
                RefreshFlow();
                if(dirty)Queue(false);
            }
            void OnSystem(object sender,PropertyChangedEventArgs e)
            {
                if(e.PropertyName=="HighContrast" || e.PropertyName=="ClientAreaAnimation")RefreshFlow();
            }

            bool Visible(UIElement target)
            {
                if(!target.IsVisible || !scroll.IsAncestorOf(target))return false;
                var r=target.TransformToAncestor(scroll).TransformBounds(new Rect(target.RenderSize));
                return r.Width>0 && r.Height>0 && r.IntersectsWith(new Rect(scroll.RenderSize));
            }
            static void Spin(RotateTransform turn,bool enabled,bool full)
            {
                double from=turn.Angle%360;
                turn.BeginAnimation(RotateTransform.AngleProperty,null);
                turn.Angle=from;
                if(!enabled)return;
                var spin=new DoubleAnimation(from,full?from+360:from<29?51:6,TimeSpan.FromSeconds(full?27:6.8)){
                    AutoReverse=!full,RepeatBehavior=RepeatBehavior.Forever};
                if(!full)spin.EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut};
                Timeline.SetDesiredFrameRate(spin,30);
                turn.BeginAnimation(RotateTransform.AngleProperty,spin);
            }
            internal void RefreshFlow()
            {
                bool on=!disposed && layers.IsLoaded && layers.IsVisible && owner.RhineActive &&
                    owner.WindowState!=WindowState.Minimized && WorkspaceMotion;
                bool sample=on && Visible(layers) && Visible(lens);
                bool dial=on && Visible(gauge);
                if(sample && tissue==null){
                    // Allocate the dynamic sheet only when its first frame can be seen.
                    tissue=new RhineTissue();
                    Canvas.SetLeft(tissue,192-tissue.Width/2);
                    Canvas.SetTop(tissue,192-tissue.Height/2);
                    ((Canvas)lens.Child).Children.Insert(1,tissue);
                }
                if(sample!=liveLens){
                    liveLens=sample;tissue.SetFlow(sample);Spin(index,sample,false);
                    if(!sample){
                        lens.BeginAnimation(OpacityProperty,null);
                        signal.BeginAnimation(OpacityProperty,null);
                        if(!bar.RenderTransform.IsFrozen)bar.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                    }
                }
                if(dial!=liveGauge){
                    liveGauge=dial;Spin(ring,dial,true);
                    if(!dial){
                        progress.BeginAnimation(OpacityProperty,null);
                        progress.BeginAnimation(Shape.StrokeDashOffsetProperty,null);
                    }
                }
            }
            internal void Update(double today,double book)
            {
                dirty|=Math.Abs(today-ratio)>.000001 || Math.Abs(book-coverage)>.000001;
                for(int i=0;!dirty && i<readings.Length;i++)dirty=previous[i]!=readings[i].Text;
                ratio=today;coverage=Math.Max(0,Math.Min(1,book));
                if(dirty)Queue(false);
            }
            internal void Reveal(){Queue(true);}
            void Queue(bool opening)
            {
                entering|=opening;
                // Store only the latest data while hidden, without posting layout work.
                if(pending || !layers.IsVisible || owner.WindowState==WindowState.Minimized)return;
                pending=true;
                owner.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                    if(disposed)return;
                    pending=false;
                    if(!layers.IsVisible || owner.WindowState==WindowState.Minimized)return;
                    RefreshFlow();
                    Draw(entering||!seen);
                    entering=false;seen=true;dirty=false;
                }));
            }


            static DoubleAnimationUsingKeyFrames Plot(double from,double to,int delay,int duration)
            {
                var frames=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                frames.KeyFrames.Add(new LinearDoubleKeyFrame(from,TimeSpan.Zero));
                frames.KeyFrames.Add(new LinearDoubleKeyFrame(from,TimeSpan.FromMilliseconds(delay)));
                frames.KeyFrames.Add(new SplineDoubleKeyFrame(to,TimeSpan.FromMilliseconds(delay+duration),new KeySpline(.19,.62,.28,1)));
                return frames;
            }
            void Draw(bool open)
            {
                // Give each newly printed value a local reveal. An update to a goal
                // should leave all unchanged text, and the plan title, undisturbed.
                var slots=WorkspaceMotion?owner.RhineOrder(readings.Length):null;
                for(int i=0;i<readings.Length;i++){
                    var text=readings[i];
                    if(slots!=null && (open || previous[i]!=text.Text) && Visible(text))
                        owner.ExposeRhinePlate(text,open?80+slots[i]*28:12+slots[i]*10);
                    previous[i]=text.Text;
                }
                if(open && liveLens)lens.BeginAnimation(OpacityProperty,Plot(.1,1,185,310));
                const double turn=Math.PI*22.5;
                double to=turn*(1-ratio),from=open?turn:progress.StrokeDashOffset;
                bool trace=liveGauge && Math.Abs(from-to)>.001;
                progress.StrokeDashOffset=to;
                progress.Visibility=ratio>0 || trace?Visibility.Visible:Visibility.Hidden;
                progress.Opacity=ratio>0?1:0;
                progress.BeginAnimation(OpacityProperty,trace && ratio<=0?Plot(1,0,290,100):null);
                progress.BeginAnimation(Shape.StrokeDashOffsetProperty,trace?
                    Plot(from,to,open?84:0,open?610:390):null);
                var scale=(ScaleTransform)bar.RenderTransform;
                if(scale.IsFrozen)bar.RenderTransform=scale=scale.Clone();
                double current=open?0:scale.ScaleX;
                scale.ScaleX=coverage;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,liveLens && Math.Abs(current-coverage)>.00001?
                    Plot(current,coverage,open?239:0,495):null);
                if(liveLens){
                    tissue.Illuminate();
                    RhineScope.Exposure(signal,0,1,154,1,226,.25,273,.99,322,.52,442,1);
                }
            }
            internal void Detach()
            {
                disposed=true;
                RefreshFlow();
                layers.Loaded-=OnLoad;layers.Unloaded-=OnUnload;
                layers.SizeChanged-=OnResize;
                lens.SizeChanged-=OnLensResize;
                layers.IsVisibleChanged-=OnVisibility;
                gauge.IsVisibleChanged-=OnVisibility;
                scroll.ScrollChanged-=OnScroll;
                owner.StateChanged-=OnWindowState;
                SystemParameters.StaticPropertyChanged-=OnSystem;
                gauge.Children.Remove(progress);
                gauge.Children.Remove(marks);
                if(!bar.RenderTransform.IsFrozen)bar.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                layers.Children.Remove(front);
            }
        }
    }
}
