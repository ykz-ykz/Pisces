using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Pisces
{
    // Only neutral strands move underneath the ink. The clock belongs only to the active plate.
    internal sealed class RhineFilaments : FrameworkElement
    {
        internal bool Running { get; private set; }
        static readonly DependencyProperty TimeProperty = DependencyProperty.Register("Time", typeof(double),
            typeof(RhineFilaments),new PropertyMetadata(0d,delegate(DependencyObject owner,DependencyPropertyChangedEventArgs e){
                ((RhineFilaments)owner).Trace((double)e.NewValue*Math.PI/18);
            }));
        static readonly Pen thread=ThreadPen("#34EBEEE0",.65),filament=ThreadPen("#57F0F2EC",.72);
        static Pen ThreadPen(string ink,double width)
        {
            var pen=new Pen(RhineArt.Ink(ink),width);pen.Freeze();return pen;
        }
        readonly StreamGeometry fine=new StreamGeometry(),main=new StreamGeometry();
        public RhineFilaments(){Width=245;Height=157;IsHitTestVisible=false;Trace(0);}
        public void Run(bool play)
        {
            if(Running==play)return;
            Running=play;
            if(!play){BeginAnimation(TimeProperty,null);return;}
            var time=new DoubleAnimation(0,36,TimeSpan.FromSeconds(36)){RepeatBehavior=RepeatBehavior.Forever};
            Timeline.SetDesiredFrameRate(time,24);
            BeginAnimation(TimeProperty,time);
        }

        // Retain the two drawing commands. Only the paths change as the fibres move.
        void Trace(double phase)
        {
            using(var a=fine.Open())
            using(var b=main.Open()){
                for(int i=0;i<25;i++){
                    double y=138+Math.Sin(i*3.51+phase*5)*10;
                    double end=29+Math.Cos(i*.93+phase*3)*55;
                    double bend=12*Math.Sin(phase*6+i*2.26);
                    var pen=i%6==0?b:a;
                    pen.BeginFigure(new Point(-6,y),false,false);
                    pen.BezierTo(new Point(83,y-5+bend),new Point(188+bend,end+102),new Point(264,end),true,false);
                }
            }
        }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawGeometry(null,thread,fine);
            dc.DrawGeometry(null,filament,main);
        }
    }

    internal sealed partial class LensWindow
    {
        sealed class RailSheet
        {
            internal readonly Canvas Film=new Canvas{Width=412,Height=339};
            internal Vector Drift;
            readonly MatrixTransform placement=new MatrixTransform();
            readonly TranslateTransform Pull=new TranslateTransform(),Shine=new TranslateTransform();
            readonly RotateTransform Turn=new RotateTransform();
            readonly int depth;
            readonly double shineEnd;
            readonly Image glass=new Image{UseLayoutRounding=false,SnapsToDevicePixels=false};
            // Source pixels including soft shadows and a transparent sampling margin.
            // The untrimmed 824 x 678 layers mostly contain transparent padding.
            static readonly Int32Rect[] regions={
                new Int32Rect(0,72,296,304),new Int32Rect(48,184,368,272),
                new Int32Rect(120,256,408,304),new Int32Rect(200,360,440,318),new Int32Rect(288,480,464,198)};
            readonly string asset;
            internal bool Animated;
            internal RailSheet(int depth,string resource)
            {
                this.depth=depth;asset=resource;
                // Project the highlight onto the original skewed glass edge in the same
                // coordinate system as the padded transparent raster, including its shadow.
                double f=(depth+2)/7d,rot=(36*f-12)*Math.PI/180;
                double scale=.76+f*.46,cx=1-100+335*f+64,cy=39+5+315*f*f+48;
                Turn.CenterX=cx;Turn.CenterY=cy;
                var group=new TransformGroup();
                group.Children.Add(placement);group.Children.Add(Turn);group.Children.Add(Pull);
                Film.RenderTransform=group;
                var area=regions[depth];
                glass.Width=area.Width/2d;glass.Height=area.Height/2d;
                At(Film,glass,area.X/2d,area.Y/2d);
                double dx=(-64-48*Math.Tan((-9-f*3)*Math.PI/180))*scale,dy=-48*scale;
                var edge=new Canvas{Width=128*scale,Height=4,ClipToBounds=true,RenderTransform=new RotateTransform(rot*180/Math.PI)};
                shineEnd=edge.Width+2;
                At(Film,edge,cx+dx*Math.Cos(rot)-dy*Math.Sin(rot),cy+dx*Math.Sin(rot)+dy*Math.Cos(rot)-1);
                var shine=new LinearGradientBrush();
                shine.StartPoint=new Point(0,0);shine.EndPoint=new Point(1,0);
                shine.GradientStops.Add(new GradientStop(Colors.Transparent,0));
                shine.GradientStops.Add(new GradientStop(RhineArt.Ink("#FFFDF4").Color,.48));
                shine.GradientStops.Add(new GradientStop(Colors.Transparent,1));
                shine.Freeze();
                At(edge,new Rectangle{Fill=shine,Height=3,Width=48,RenderTransform=Shine},0,0);
                Shine.X=-48;
            }
            internal void Load()
            {
                if(glass.Source!=null)return;
                using(var stream=typeof(LensWindow).Assembly.GetManifestResourceStream("Pisces.Rhine"+asset+".png")){
                    var image=new BitmapImage();
                    image.BeginInit();image.CacheOption=BitmapCacheOption.OnLoad;
                    image.StreamSource=stream;image.SourceRect=regions[depth];
                    image.EndInit();image.Freeze();glass.Source=image;
                }
            }
            static double Cycle(double t,double seconds){return .5-.5*Math.Cos(Math.PI*t/seconds);}
            internal void Advance(double seconds)
            {
                int i=depth;
                double angle=(i%2==0?1:-1)*(1.6+.53*i)*Cycle(seconds,2.3+.43*i);
                Drift.X=(-6.8+i*3.6)*Cycle(seconds,3.55-i*.29);
                Drift.Y=(-4-i*2.45)*Cycle(seconds,2.3+i*.36);
                var matrix=Matrix.Identity;
                matrix.RotateAt(angle,Turn.CenterX,Turn.CenterY);
                matrix.Translate(Drift.X,Drift.Y);
                placement.Matrix=matrix;
                double phase=Math.Max(0,seconds-.15*i)/(3.8+i*.31);
                double x=Math.Min(shineEnd,-53+379*(phase%1));
                if(x!=Shine.X)Shine.X=x;
            }
            internal void Stop()
            {
                Animated=false;
                Shine.X=-48;
                Pull.BeginAnimation(TranslateTransform.XProperty,null);Pull.BeginAnimation(TranslateTransform.YProperty,null);
                Turn.BeginAnimation(RotateTransform.AngleProperty,null);
            }
            static DoubleAnimationUsingKeyFrames DrawOut(double start,double outwards,int delay)
            {
                var a=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                a.KeyFrames.Add(new LinearDoubleKeyFrame(start,TimeSpan.Zero));
                a.KeyFrames.Add(new LinearDoubleKeyFrame(start,TimeSpan.FromMilliseconds(delay)));
                a.KeyFrames.Add(new SplineDoubleKeyFrame(outwards,TimeSpan.FromMilliseconds(delay+215),new KeySpline(.24,.50,.22,1)));
                a.KeyFrames.Add(new SplineDoubleKeyFrame(0,TimeSpan.FromMilliseconds(delay+634),new KeySpline(.32,0,.18,1)));
                return a;
            }
            internal void Deploy(int i,int direction)
            {
                int delay=direction>=0?i*62:(4-i)*62;
                Pull.BeginAnimation(TranslateTransform.XProperty,DrawOut(Pull.X,(direction>=0?1:-1)*(12+i*5),delay));
                Pull.BeginAnimation(TranslateTransform.YProperty,DrawOut(Pull.Y,-10-i*5,delay));
                Turn.BeginAnimation(RotateTransform.AngleProperty,DrawOut(Turn.Angle,(direction>=0?1:-1)*(i-2.7)*2.8,delay));
            }
        }
        RailSheet[] railGlass;
        // A single frame clock drives five independent sine tracks and highlights.
        // Pausing the stopwatch preserves the position across minimize and restore.
        readonly System.Diagnostics.Stopwatch glassTime=new System.Diagnostics.Stopwatch();
        static readonly DependencyProperty GlassFrameProperty=DependencyProperty.Register("GlassFrame",typeof(double),
            typeof(LensWindow),new PropertyMetadata(0d,delegate(DependencyObject owner,DependencyPropertyChangedEventArgs e){
                var w=(LensWindow)owner;
                if(!w.glassTime.IsRunning)return;
                double seconds=w.glassTime.Elapsed.TotalSeconds;
                foreach(var sheet in w.railGlass)sheet.Advance(seconds);
            }));
        void SetGlassFlow(bool running)
        {
            if(glassTime.IsRunning==running)return;
            if(!running){
                glassTime.Stop();
                BeginAnimation(GlassFrameProperty,null);
                foreach(var sheet in railGlass)sheet.Stop();
                return;
            }
            foreach(var sheet in railGlass)sheet.Animated=true;
            glassTime.Start();
            var clock=new DoubleAnimation(0,1,TimeSpan.FromSeconds(1)){RepeatBehavior=RepeatBehavior.Forever};
            Timeline.SetDesiredFrameRate(clock,24);
            BeginAnimation(GlassFrameProperty,clock);
        }
        void MountRailFilm()
        {
            var stack=R<Grid>("RailSlides");
            var film=new Canvas{Width=327,Height=270};
            stack.Children.Add(new Viewbox{Child=film,Stretch=Stretch.Uniform});
            string[] names={"Slides","SlideMiddle","SlideNear","SlideFront","SlideTip"};
            railGlass=new RailSheet[names.Length];
            for(int i=0;i<names.Length;i++){
                railGlass[i]=new RailSheet(i,names[i]);
                At(film,railGlass[i].Film,-41,-38);
            }
            stack.IsVisibleChanged+=RailVisibility;
            rhineRail.IsVisibleChanged+=RailVisibility;
            StateChanged+=RailWindowChange;
            rhineRail.Loaded+=RailLoaded;
            rhineRail.Unloaded+=RailUnloaded;
        }
        void RailLoaded(object sender,RoutedEventArgs e)
        {
            SystemParameters.StaticPropertyChanged-=RailSystemChange;
            SystemParameters.StaticPropertyChanged+=RailSystemChange;
            RefreshRailFlow();
        }
        void RailUnloaded(object sender,RoutedEventArgs e)
        {
            SystemParameters.StaticPropertyChanged-=RailSystemChange;
            RefreshRailFlow();
        }
        void UnmountRailFilm()
        {
            SystemParameters.StaticPropertyChanged-=RailSystemChange;
            rhineRail.Loaded-=RailLoaded;
            rhineRail.Unloaded-=RailUnloaded;
            StateChanged-=RailWindowChange;
            rhineRail.IsVisibleChanged-=RailVisibility;
            R<Grid>("RailSlides").IsVisibleChanged-=RailVisibility;
            RefreshRailFlow();
            railGlass=null;
        }
        void RailSystemChange(object sender,System.ComponentModel.PropertyChangedEventArgs e)
        {
            if(e.PropertyName=="ClientAreaAnimation" || e.PropertyName=="HighContrast")RefreshRailFlow();
        }
        void RailWindowChange(object sender,EventArgs e){RefreshRailFlow();}
        void RailVisibility(object sender,DependencyPropertyChangedEventArgs e){RefreshRailFlow();}
        void RefreshRailFlow()
        {
            if(railGlass==null)return;
            bool visible=RhineActive && IsVisible && rhineRail.IsVisible && rhineRail.IsLoaded && WindowState!=WindowState.Minimized && !StudyFocusLayout;
            bool glass=visible && R<Grid>("RailSlides").IsVisible;
            if(glass)foreach(var sheet in railGlass)sheet.Load();
            bool run=visible && WorkspaceMotion;
            SetGlassFlow(glass && run);
            int selected=Math.Max(0,Array.IndexOf(navigationOrder,navCurrent));
            bool wide=run && R<Border>("RailMarker").Visibility==Visibility.Visible;
            for(int i=0;i<rhineTabs.Length;i++)rhineTabs[i].Fibres.Run(wide && selected==i);
        }
        void DriftSlides(int direction)
        {
            if(railGlass==null || !glassTime.IsRunning)return;
            for(int i=0;i<railGlass.Length;i++)railGlass[i].Deploy(i,direction);
        }
        // Mask by printed character cells. Text stays at its final hinting size even during travel.
        void PrintRail(LabTab tab,int glyphs)
        {
            RhineScope.Exposure(tab.Caption,0,0,75,0,110,1,137,.50,179,1);
            RhineScope.Exposure(tab.Legend,0,0,222,0,269,.9,289,.71,386,1);
            var order=RhineOrder(glyphs);
            var slots=new GeometryGroup{FillRule=FillRule.Nonzero};
            for(int i=0;i<glyphs;i++){
                double x=214d*i/glyphs,w=214d/glyphs+.2;
                var cell=new RectangleGeometry(new Rect(x,0,w,80));
                slots.Children.Add(cell);
                var roll=new RectAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                var entry=new Rect(x,rhineRandom.Next(2)==0?0:80,w,0);
                roll.KeyFrames.Add(new LinearRectKeyFrame(entry,TimeSpan.Zero));
                roll.KeyFrames.Add(new LinearRectKeyFrame(entry,TimeSpan.FromMilliseconds(80+order[i]*37)));
                roll.KeyFrames.Add(new SplineRectKeyFrame(cell.Rect,TimeSpan.FromMilliseconds(252+order[i]*37),new KeySpline(.17,.75,.18,1)));
                cell.BeginAnimation(RectangleGeometry.RectProperty,roll);
            }
            tab.Code.Clip=slots;
        }
    }
}
