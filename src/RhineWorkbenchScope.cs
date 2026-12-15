using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    // Static optics and live tissue occupy separate visuals; the two graduated
    // scales can continue their own short calibrations independently.
    internal sealed class RhineScope : Grid
    {
        readonly RotateTransform outer=new RotateTransform(),inner=new RotateTransform();
        readonly ScaleTransform nucleus=new ScaleTransform();
        readonly Image pulse,iris,sites,probe,reticle;
        readonly RhineTissue tissue=new RhineTissue{Name="Tissue"};
        readonly RhineLattice lattice=new RhineLattice{Name="Lattice"};
        readonly LensWindow owner;
        readonly ScrollViewer viewport;
        FrameworkElement folio;
        bool observing;
        internal bool IsFlowing {get{return tissue.Flowing;}}
        internal long FlowFrames {get{return tissue.Frames;}}
        readonly RotateTransform refraction=new RotateTransform();
        static readonly Brush graphite=RhineArt.Ink("#82332E26"),orange=RhineArt.Ink("#EE8829");
        static readonly Brush ink=RhineArt.Ink("#B8191C19");
        const double X=260,Y=252;
        static Point Polar(double r,double a)
        {
            a*=Math.PI/180;
            return new Point(X+r*Math.Cos(a),Y+r*Math.Sin(a));
        }
        static void Curve(DrawingContext c,double r,double from,double to,Brush pen,double w,double dot)
        {
            var fig=new StreamGeometry();
            using(var p=fig.Open()){
                p.BeginFigure(Polar(r,from),false,false);
                p.ArcTo(Polar(r,to),new Size(r,r),0,to-from>180,SweepDirection.Clockwise,true,false);
            }
            c.DrawGeometry(null,new Pen(pen,w),fig);
            if(dot>0)c.DrawEllipse(pen,null,Polar(r,to),dot,dot);
        }
        static Image Plate(Canvas root,Action<DrawingContext> draw,bool cache=true)
        {
            var group=new DrawingGroup();
            using(var c=group.Open())draw(c);
            group.Freeze();
            // Keep the pivot in specimen space, but blend only the ink. In
            // particular the expanding pulse used to scale a full transparent plate.
            var bounds=group.Bounds;
            var layer=new Image {Source=new DrawingImage(group),Width=bounds.Width,Height=bounds.Height,
                RenderTransformOrigin=new Point((X-bounds.X)/bounds.Width,(Y-bounds.Y)/bounds.Height),
                Stretch=Stretch.Fill};
            if(cache)layer.CacheMode=new BitmapCache();
            Canvas.SetLeft(layer,bounds.X);Canvas.SetTop(layer,bounds.Y);
            root.Children.Add(layer);return layer;
        }
        static void Flare(DrawingContext c,Point at,double size)
        {
            var warmth=new RadialGradientBrush();
            warmth.GradientStops.Add(new GradientStop(RhineArt.Ink("#F8FFFFF3").Color,0));
            warmth.GradientStops.Add(new GradientStop(RhineArt.Ink("#FBEFA039").Color,.11));
            warmth.GradientStops.Add(new GradientStop(RhineArt.Ink("#84FFAE4B").Color,.4));
            warmth.GradientStops.Add(new GradientStop(RhineArt.Ink("#00F78809").Color,1));
            c.DrawEllipse(warmth,null,at,size,size);
            c.DrawEllipse(Brushes.White,null,at,size*.075,size*.075);
        }
        public RhineScope(LensWindow window,ScrollViewer scroll)
        {
            owner=window;viewport=scroll;
            Loaded+=delegate {
                if(observing)return;
                observing=true;
                folio=FindName("Folio") as FrameworkElement;
                viewport.ScrollChanged+=CheckViewport;
                viewport.PreviewMouseMove+=PointSpecimen;
                viewport.MouseLeave+=ReleaseSpecimen;
                viewport.PreviewMouseDown+=ReleaseSpecimen;
                owner.Deactivated+=ReleaseSpecimen;
                SystemParameters.StaticPropertyChanged+=CheckAnimationSettings;
                RefreshFlow();
            };
            Unloaded+=delegate {
                if(!observing)return;
                observing=false;
                folio=null;
                viewport.ScrollChanged-=CheckViewport;
                viewport.PreviewMouseMove-=PointSpecimen;
                viewport.MouseLeave-=ReleaseSpecimen;
                viewport.PreviewMouseDown-=ReleaseSpecimen;
                owner.Deactivated-=ReleaseSpecimen;
                SystemParameters.StaticPropertyChanged-=CheckAnimationSettings;
                tissue.SetFlow(false);
                lattice.SetFlow(false);
            };
            SizeChanged+=delegate{RefreshFlow();};
            IsVisibleChanged+=delegate{RefreshFlow();};
            var box=new Viewbox {Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center};
            var canvas=new Canvas {Width=520,Height=540,SnapsToDevicePixels=false,UseLayoutRounding=false};
            Children.Add(box);box.Child=canvas;
            Plate(canvas,c=>{
                var tint=RhineArt.Ink("#2D5D574A");
                for(int i=0;i<11;i++)for(int j=0;j<15;j++)
                    c.DrawEllipse(tint,null,new Point(5+16*i,9+16*j),.83,.83);
            });
            Canvas.SetLeft(lattice,178);Canvas.SetTop(lattice,6);
            canvas.Children.Add(lattice);
            // Preserve the artwork's 6.5% transparent optical bleed on both sides.
            var cell=new Image{Source=RhineArt.Picture("Matrix"),Width=375,Height=375,CacheMode=new BitmapCache()};
            RenderOptions.SetBitmapScalingMode(cell,BitmapScalingMode.HighQuality);
            Canvas.SetLeft(cell,X-187.5);Canvas.SetTop(cell,Y-187.5);canvas.Children.Add(cell);
            Canvas.SetLeft(tissue,X-tissue.Width/2);Canvas.SetTop(tissue,Y-tissue.Height/2);
            canvas.Children.Add(tissue);
            iris=Plate(canvas,c=>{
                Flare(c,new Point(X,Y),97);
                Curve(c,58,103,216,Brushes.White,1.15,1.5);
                Curve(c,58,268,335,Brushes.White,1.15,1.5);
            });
            sites=Plate(canvas,c=>{
                for(int i=0;i<9;i++)Flare(c,Polar(143+(i%3)*8,i*40+14),9+i%4*3);
            });
            probe=Plate(canvas,c=>{
                Curve(c,159,222,302,RhineArt.Ink("#51FFFFFF"),7,0);
                Curve(c,161,250,304,Brushes.White,2.4,0);
                Curve(c,181,48,90,Brushes.White,1,0);
                Flare(c,Polar(163,304),24);
            });
            probe.RenderTransform=refraction;
            iris.Opacity=sites.Opacity=probe.Opacity=0;
            Plate(canvas,c=>{
                Curve(c,197,-22,213,graphite,1.1,3.2);
                Curve(c,197,221,326,Brushes.White,2.6,3.4);
                Curve(c,184,79,345,RhineArt.Ink("#BFFFFFFF"),1,0);
                Curve(c,179,272,318,graphite,1,2.7);
                Curve(c,179,328,390,orange,1.75,3.9);
                for(int i=0;i<105;i++){
                    double a=6+i*2;
                    c.DrawLine(new Pen(i%5==0?ink:graphite,1),Polar(186,a),Polar(i%5==0?195:190,a));
                }
                c.DrawEllipse(orange,null,Polar(197,0),4,4);
            }).RenderTransform=outer;
            reticle=Plate(canvas,c=>{
                var p=new Pen(Brushes.White,1.1);
                c.DrawLine(p,new Point(1,Y),new Point(X-55,Y));
                c.DrawLine(p,new Point(X+55,Y),new Point(519,Y));
                c.DrawLine(p,new Point(X,1),new Point(X,Y-55));
                c.DrawLine(p,new Point(X,Y+55),new Point(X,535));
                c.DrawRectangle(ink,null,new Rect(8,240,25,4));
                p=new Pen(ink,1);
                c.DrawLine(p,new Point(301,175),new Point(341,137));
                c.DrawLine(p,new Point(341,137),new Point(380,137));
                c.DrawEllipse(ink,null,new Point(301,175),3.8,3.8);
                for(int i=0;i<7;i++)c.DrawLine(new Pen(orange,2),new Point(385+6*i,148),new Point(398+6*i,127));
                c.DrawEllipse(ink,null,new Point(137,285),3.5,3.5);
                c.DrawLine(p,new Point(137,285),new Point(58,355));c.DrawLine(p,new Point(58,355),new Point(58,427));
                c.DrawLine(p,new Point(58,371),new Point(83,371));c.DrawRectangle(ink,null,new Rect(55,368,6,6));
                c.DrawLine(p,new Point(465,335),new Point(479,335));c.DrawLine(p,new Point(472,328),new Point(472,342));
            });
            Plate(canvas,c=>{
                Curve(c,39,18,226,Brushes.White,1.8,1.5);
                Curve(c,24,-40,269,ink,1.2,2.8);
                c.DrawEllipse(orange,null,new Point(X,Y),3.8,3.8);
            }).RenderTransform=inner;
            pulse=Plate(canvas,c=>{
                c.DrawEllipse(null,new Pen(orange,1.6),new Point(X,Y),45,45);
            },false); // The expanding ring needs vector edges at 3.3x.
            pulse.RenderTransform=nucleus;pulse.Opacity=0;
        }
        void CheckAnimationSettings(object sender,System.ComponentModel.PropertyChangedEventArgs e)
        {
            if(e.PropertyName=="HighContrast" || e.PropertyName=="ClientAreaAnimation")RefreshFlow();
        }
        void CheckViewport(object sender,ScrollChangedEventArgs e)
        {
            if(e.OriginalSource!=viewport)return;
            tissue.LeavePointer();
            RefreshFlow();
        }
        // The instrument is intentionally transparent to hit testing. Observe
        // the viewport, without handling events or taking mouse capture.
        void ReleaseSpecimen(object sender,EventArgs e){tissue.LeavePointer();}
        void PointSpecimen(object sender,MouseEventArgs e)
        {
            if(!tissue.Flowing)return;
            if((folio!=null && folio.IsMouseOver) || Mouse.Captured!=null || e.LeftButton!=MouseButtonState.Released ||
                e.MiddleButton!=MouseButtonState.Released || e.RightButton!=MouseButtonState.Released){
                tissue.LeavePointer();
                return;
            }
            tissue.PointAt(e.GetPosition(tissue));
        }
        internal void RefreshFlow()
        {
            bool active=IsVisible && IsLoaded && owner.RhineActive && LensWindow.WorkspaceMotion &&
                owner.WindowState!=WindowState.Minimized && viewport.IsAncestorOf(this);
            tissue.SetFlow(active && WithinView(tissue));
            lattice.SetFlow(active && WithinView(lattice));
        }
        bool WithinView(UIElement layer)
        {
            var bounds=layer.TransformToAncestor(viewport).TransformBounds(new Rect(layer.RenderSize));
            return bounds.Width>0 && bounds.Height>0 && bounds.IntersectsWith(new Rect(viewport.RenderSize));
        }
        internal static void Exposure(UIElement target,params double[] pairs)
        {
            var signal=new DoubleAnimationUsingKeyFrames { FillBehavior=FillBehavior.Stop };
            for(int i=0;i<pairs.Length;i+=2)
                signal.KeyFrames.Add(new LinearDoubleKeyFrame(pairs[i+1],TimeSpan.FromMilliseconds(pairs[i])));
            target.BeginAnimation(OpacityProperty,signal);
        }
        static void Spin(RotateTransform turn,double target,int duration,bool running,bool entering,bool visible)
        {
            double origin=turn.Angle%360;
            turn.Angle=0;
            if(!visible || !running && origin==0 && !entering){turn.BeginAnimation(RotateTransform.AngleProperty,null);return;}
            // Only a fresh page can start at a designed angle. An arriving reply
            // settles from the live frame, including a long request already at rest.
            if(!running)origin=origin==0 && entering?target:Math.IEEERemainder(origin,360);
            var movement=new DoubleAnimation(origin,running?target:0,
                TimeSpan.FromMilliseconds(duration)){
                FillBehavior=FillBehavior.Stop,
                EasingFunction=running?(IEasingFunction)new SineEase{EasingMode=EasingMode.EaseInOut}:new CubicEase{EasingMode=EasingMode.EaseOut}};
            turn.BeginAnimation(RotateTransform.AngleProperty,movement);
        }
        public void Sweep(bool running,bool reveal,bool entering,bool visible)
        {
            Spin(outer,running?360:-75,running?2840:entering?935:527,running,entering,visible);
            Spin(inner,running?-720:120,running?2910:entering?780:472,running,entering,visible);
            Spin(refraction,running?-360:90,running?1930:entering?930:525,running,entering,visible);
            if(!running && !reveal){
                foreach(var layer in new[]{iris,sites,probe,pulse}){
                    if(visible && layer.Opacity>0)Exposure(layer,0,layer.Opacity,175,0);
                    else layer.BeginAnimation(OpacityProperty,null);
                }
                reticle.BeginAnimation(OpacityProperty,null);
                if(!visible){
                    nucleus.BeginAnimation(ScaleTransform.ScaleXProperty,null);
                    nucleus.BeginAnimation(ScaleTransform.ScaleYProperty,null);
                }
                return;
            }
            if(entering)Exposure(reticle,0,.22,60,.88,100,.45,210,1);
            Exposure(probe,0,probe.Opacity,120,.93,270,.68,390,.86,running?1740:790,0);
            if(running)Exposure(iris,0,iris.Opacity,230,.74,740,.33,1360,.66,2270,0);
            else FocusPoint();
        }
        public void FocusPoint(bool selection=false)
        {
            tissue.Illuminate();
            // If a second selection lands during a pulse, let that wave pass
            // instead of snapping the bright ring back to its smallest radius.
            if(selection && pulse.Opacity>.26)return;
            Exposure(iris,0,iris.Opacity,90,.82,174,.53,222,.69,610,0);
            lattice.Dispatch(true);
            Exposure(sites,0,sites.Opacity,210,0,286,.92,361,.52,454,.76,728,0);
            var radius=new DoubleAnimation(.4,3.3,TimeSpan.FromMilliseconds(680)){FillBehavior=FillBehavior.Stop,
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}};
            nucleus.BeginAnimation(ScaleTransform.ScaleXProperty,radius);
            nucleus.BeginAnimation(ScaleTransform.ScaleYProperty,radius);
            pulse.BeginAnimation(OpacityProperty,new DoubleAnimation(.94,0,TimeSpan.FromMilliseconds(675)){FillBehavior=FillBehavior.Stop});
        }
    }
}
