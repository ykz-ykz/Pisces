using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Windows.Shapes;

namespace Pisces
{
    // Flat-top hexagons. Integer coordinates count half-edges and apothems.
    // Adjacent cells use the very same vertex and stroke, including at the rim.
    internal sealed class RhineLattice : Canvas
    {
        static readonly int[] dx={2,1,-1,-2,-1,1},dy={0,1,1,0,-1,-1};
        static readonly Pen grid=new Pen(RhineArt.Ink("#C9FFFFFF"),1.18){
            StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round};
        static readonly Brush junction=RhineArt.Ink("#E8FFFFFF");
        readonly Image[] plates=new Image[7];
        readonly DispatcherTimer timer=new DispatcherTimer(DispatcherPriority.Background);
        readonly Pulse[] pulses;
        int pass;
        internal bool Flowing {get{return timer.IsEnabled;}}
        static Point Position(int key)
        {
            return new Point(12+(key%32)*17,14+(key/32)*17*Math.Sqrt(3));
        }
        static int Corner(int col,int row,int i)
        {
            return 2+3*col+dx[i]+32*(1+2*row+col%2+dy[i]);
        }
        sealed class Pulse
        {
            readonly Point[] track;
            readonly Path trace;
            readonly Ellipse spark;
            readonly TranslateTransform position=new TranslateTransform();

            // Route along existing edges, never taking a shortcut through a cell.
            public Pulse(Canvas layer,Dictionary<int,List<int>> links,int start,int end)
            {
                var prev=new Dictionary<int,int>();
                var queue=new Queue<int>();
                prev.Add(start,-1);queue.Enqueue(start);
                while(!prev.ContainsKey(end)){
                    int key=queue.Dequeue();
                    foreach(int next in links[key]){
                        if(prev.ContainsKey(next))continue;
                        prev.Add(next,key);queue.Enqueue(next);
                    }
                }
                var path=new List<Point>();
                for(int v=end;v>=0;v=prev[v])path.Add(Position(v));
                path.Reverse();track=path.ToArray();
                var geometry=new StreamGeometry();
                using(var p=geometry.Open()){
                    p.BeginFigure(track[0],false,false);
                    for(int j=1;j<track.Length;j++)p.LineTo(track[j],true,false);
                }
                geometry.Freeze();
                trace=new Path{Data=geometry,Stroke=RhineArt.Ink("#D6E79036"),StrokeLineJoin=PenLineJoin.Round,
                    StrokeThickness=1.45,Opacity=0};
                var light=new RadialGradientBrush();
                light.GradientStops.Add(new GradientStop(Colors.White,0));
                light.GradientStops.Add(new GradientStop(RhineArt.Ink("#FFFFFCDE").Color,.15));
                light.GradientStops.Add(new GradientStop(RhineArt.Ink("#F2EE8A13").Color,.23));
                light.GradientStops.Add(new GradientStop(RhineArt.Ink("#69FFAD40").Color,.5));
                light.GradientStops.Add(new GradientStop(RhineArt.Ink("#00FFAA2A").Color,1));
                light.Freeze();
                spark=new Ellipse{Fill=light,Width=24,Height=24,Opacity=0,RenderTransform=position};
                SetLeft(spark,-12);SetTop(spark,-12);
                layer.Children.Add(trace);layer.Children.Add(spark);
            }
            internal void Play(int delay,bool fast)
            {
                int hop=fast?95:181;
                int end=delay+hop*(track.Length-1);
                var x=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                var y=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                for(int j=0;j<track.Length;j++){
                    var at=TimeSpan.FromMilliseconds(delay+hop*j);
                    x.KeyFrames.Add(new LinearDoubleKeyFrame(track[j].X,at));
                    y.KeyFrames.Add(new LinearDoubleKeyFrame(track[j].Y,at));
                }
                position.BeginAnimation(TranslateTransform.XProperty,x);
                position.BeginAnimation(TranslateTransform.YProperty,y);
                double core=fast?1:.78;
                RhineScope.Exposure(trace,0,0,delay,0,delay+85,core*.57,delay+158,core*.18,delay+213,core*.36,end,0);
                RhineScope.Exposure(spark,0,0,delay,0,delay+99,core,end-142,core,end,0);
            }
            internal void Stop()
            {
                position.BeginAnimation(TranslateTransform.XProperty,null);
                position.BeginAnimation(TranslateTransform.YProperty,null);
                trace.BeginAnimation(OpacityProperty,null);spark.BeginAnimation(OpacityProperty,null);
            }
        }
        public RhineLattice()
        {
            Width=338;Height=540;IsHitTestVisible=false;UseLayoutRounding=false;SnapsToDevicePixels=false;
            var links=new Dictionary<int,List<int>>();
            var strokes=new List<KeyValuePair<int,int>>[plates.Length];
            for(int i=0;i<strokes.Length;i++)strokes[i]=new List<KeyValuePair<int,int>>();
            for(int col=0;col<6;col++)for(int row=0;row<8;row++)for(int i=0;i<6;i++){
                int a=Corner(col,row,i),b=Corner(col,row,(i+1)%6);
                if(!links.ContainsKey(a))links.Add(a,new List<int>(3));
                if(!links.ContainsKey(b))links.Add(b,new List<int>(3));
                if(links[a].Contains(b))continue;
                links[a].Add(b);links[b].Add(a);
                var delta=Position(a)-new Point(96,218);
                int group=Math.Min(plates.Length-1,(int)(delta.Length/54));
                strokes[group].Add(new KeyValuePair<int,int>(a,b));
            }
            var joined=new HashSet<int>();
            for(int i=0;i<plates.Length;i++){
                var art=new DrawingGroup();
                using(var c=art.Open()){
                    foreach(var edge in strokes[i]){
                        var a=Position(edge.Key);var b=Position(edge.Value);
                        c.DrawLine(grid,a,b);
                        if(links[edge.Key].Count==3 && joined.Add(edge.Key))c.DrawEllipse(junction,null,a,1.76,1.76);
                        if(links[edge.Value].Count==3 && joined.Add(edge.Value))c.DrawEllipse(junction,null,b,1.76,1.76);
                    }
                }
                art.Freeze();
                var bounds=art.Bounds;
                plates[i]=new Image{Source=new DrawingImage(art),Width=bounds.Width,Height=bounds.Height,
                    Stretch=Stretch.Fill,CacheMode=new BitmapCache()};
                SetLeft(plates[i],bounds.X);SetTop(plates[i],bounds.Y);
                Children.Add(plates[i]);
            }
            pulses=new[]{
                new Pulse(this,links,Corner(3,2,4),Corner(5,0,5)),
                new Pulse(this,links,Corner(5,3,0),Corner(3,0,4)),
                new Pulse(this,links,Corner(4,0,5),Corner(5,4,1)),
                new Pulse(this,links,Corner(5,4,0),Corner(4,1,3))
            };
            timer.Tick+=delegate{Dispatch(false);};
        }
        internal void Dispatch(bool focus)
        {
            if(!Flowing)return;
            timer.Stop();
            timer.Interval=TimeSpan.FromMilliseconds(focus?3640:3900+pass%3*570);
            timer.Start();
            int i=pass++%pulses.Length;
            pulses[i].Play(focus?115:20,focus);
            if(focus)pulses[(i+2)%pulses.Length].Play(339,true);
        }
        internal void SetFlow(bool active)
        {
            if(active==Flowing)return;
            if(!active){
                timer.Stop();
                foreach(var layer in plates)layer.BeginAnimation(OpacityProperty,null);
                foreach(var pulse in pulses)pulse.Stop();
                return;
            }
            for(int i=0;i<plates.Length;i++){
                int at=156+i*46;
                RhineScope.Exposure(plates[i],0,.06,at,.06,at+130,1,at+185,.75,at+275,1);
                // Delay each frozen plate by its distance from the nucleus. The
                // compositor changes only the light level, never the geometry.
                var breath=new DoubleAnimation(1,.39+.04*(i%3),TimeSpan.FromMilliseconds(2410)){
                    BeginTime=TimeSpan.FromMilliseconds(at+290+i*263),
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},
                    AutoReverse=true,RepeatBehavior=RepeatBehavior.Forever};
                Timeline.SetDesiredFrameRate(breath,15);
                plates[i].BeginAnimation(OpacityProperty,breath,HandoffBehavior.Compose);
            }
            timer.Interval=TimeSpan.FromSeconds(4);timer.Start();
            pulses[0].Play(298,true);
        }
    }
}
