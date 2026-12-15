using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace Pisces
{
    // Only this small region changes while the workbench is idle.
    // The optics and text live in separate retained visuals.
    internal sealed class RhineTissue : FrameworkElement
    {
        const int Bands=13;
        const double Center=167, Tau=Math.PI*2;
        struct Node
        {
            public Point Rest;
            public Vector Normal;
            public double Flexibility,SweepSin,SweepCos,RippleSin,RippleCos;
            public int Band;
        }
        struct Fiber
        {
            public int Joint,Start,Length;
        }
        sealed class Bundle
        {
            public readonly uint RedBlue,AlphaGreen;
            public readonly double Density;
            public readonly List<Fiber> Paths=new List<Fiber>();
            public Bundle(string tint,double thickness)
            {
                Color ink=RhineArt.Ink(tint).Color;
                RedBlue=(uint)ink.R<<16 | ink.B;
                AlphaGreen=0x01000000u | ink.G;
                Density=thickness*ink.A;
            }
        }
        double scale;
        int size;
        Int32Rect bounds;
        int[] pixels;
        WriteableBitmap sheet;
        RhineSpecimenProbe pointer;
        readonly Bundle[] strands={
            new Bundle("#4C87410E",.66),new Bundle("#52673B21",.58),
            new Bundle("#73B86217",.77),new Bundle("#65EB922C",.64),
            new Bundle("#45825227",.49),new Bundle("#5AA64B0D",.43),
            new Bundle("#4743372F",.46),new Bundle("#BAFFFFF4",.59)
        };
        readonly List<Fiber> conduits=new List<Fiber>();
        readonly List<int> buds=new List<int>();
        readonly Node[] nodes;
        readonly Point[] points;
        readonly double[] sine=new double[Bands],cosine=new double[Bands];
        readonly DrawingVisual beads=new DrawingVisual();
        static readonly Brush seed=RhineArt.Ink("#9C8D481B"),gilt=RhineArt.Ink("#D4D26908");
        static readonly Brush light=MakeGlow();
        static readonly Pen signal=new Pen(RhineArt.Ink("#DBEE9225"),1.04);
        static Brush MakeGlow()
        {
            var glow=new RadialGradientBrush();
            glow.GradientStops.Add(new GradientStop(RhineArt.Ink("#FCFFFADE").Color,0));
            glow.GradientStops.Add(new GradientStop(RhineArt.Ink("#DAFFAA38").Color,.18));
            glow.GradientStops.Add(new GradientStop(RhineArt.Ink("#46F7921E").Color,.54));
            glow.GradientStops.Add(new GradientStop(RhineArt.Ink("#00E88B16").Color,1));
            glow.Freeze();
            return glow;
        }

        // A branch reuses its parent's node index. Fine fibers may move at different
        // rates, but neither their attachment nor the cell membrane can tear.
        static int AddNode(List<Node> tree,Point p,int band,double phase)
        {
            double r=Math.Max(1,Math.Sqrt(p.X*p.X+p.Y*p.Y));
            double falloff=Math.Sin(Math.PI*Math.Min(1,r/166));
            double sweep=phase-.029*r+.006*p.Y;
            double ripple=.054*p.X+.028*p.Y-.036*r+phase*2;
            tree.Add(new Node{
                Rest=new Point(Center+p.X,Center+p.Y),Band=band,Flexibility=falloff,
                Normal=new Vector(-p.Y/r,p.X/r),
                SweepSin=falloff*11.7*Math.Cos(sweep),SweepCos=falloff*11.7*Math.Sin(sweep),
                RippleSin=falloff*4.1*Math.Cos(ripple),RippleCos=falloff*4.1*Math.Sin(ripple)
            });
            return tree.Count-1;
        }
        Fiber Grow(List<Node> tree,Random rng,int joint,int band,double phase,double heading,double span,int ink)
        {
            var start=tree[joint].Rest-new Vector(Center,Center);
            int count=Math.Max(4,(int)(span/4.6));
            int first=tree.Count;
            double bend=(rng.NextDouble()-.5)*1.38,veer=(rng.NextDouble()-.5)*.65;
            for(int j=0;j<count;j++){
                double t=(j+1.0)/count;
                double angle=heading+bend*(t-.5)+veer*Math.Sin(Tau*t)+(rng.NextDouble()-.5)*.84;
                start+=new Vector(Math.Cos(angle),Math.Sin(angle))*(span/count*(.65+rng.NextDouble()*.7));
                if(start.X*start.X+start.Y*start.Y>162*162)break;
                AddNode(tree,start,band,phase);
            }
            var f=new Fiber{Joint=joint,Start=first,Length=tree.Count-first};
            if(f.Length>0)strands[ink].Paths.Add(f);
            return f;
        }
        public RhineTissue()
        {
            Width=Height=2*Center;
            IsHitTestVisible=false;
            // Average subpixel coverage on compact displays so thin branches never strobe.
            RenderOptions.SetBitmapScalingMode(this,BitmapScalingMode.HighQuality);
            Clip=new EllipseGeometry(new Point(Center,Center),163,163);
            var tree=new List<Node>();
            var rng=new Random(50952);
            for(int i=0;i<46;i++){
                double angle=Tau*(i+rng.NextDouble())/46;
                int band=i%9;
                double phase=angle*3.7+rng.NextDouble()*2.6;
                int joint=AddNode(tree,new Point(rng.NextDouble()*16-8,rng.NextDouble()*16-8),band,phase);
                double span=i%3==0 ? 142+36*rng.NextDouble() : 35+rng.NextDouble()*110;
                var trunk=Grow(tree,rng,joint,band,phase,angle,span,i%4);
                if(i%3==0 && trunk.Length>15)conduits.Add(trunk);
                for(int j=0;j<trunk.Length;j++){
                    if(rng.NextDouble()>.17)continue;
                    double a=angle+(rng.NextDouble()-.5)*2.9;
                    var twig=Grow(tree,rng,trunk.Start+j,band,phase,a,11+rng.NextDouble()*43,4+rng.Next(4));
                    if(twig.Length>4 && rng.NextDouble()<.53)
                        Grow(tree,rng,twig.Start+twig.Length/2,band,phase,a-1.1,6+rng.NextDouble()*16,5);
                }
            }
            // Small peripheral clusters move with the same field as the longer fibers.
            for(int i=0;i<23;i++){
                double a=Tau*(i+rng.NextDouble())/23,r=63+84*rng.NextDouble();
                int hub=AddNode(tree,new Point(r*Math.Cos(a),r*Math.Sin(a)),i%9,a);
                buds.Add(hub);
                for(int j=0;j<7;j++)Grow(tree,rng,hub,i%9,a,Tau*rng.NextDouble(),7+25*rng.NextDouble(),4+rng.Next(3));
            }
            nodes=tree.ToArray();points=new Point[nodes.Length];
            Loaded+=delegate{SetFlow(Flowing);};
            AddVisualChild(beads);
            SetResolution(1);
            DrawTissue(0);
        }
        protected override int VisualChildrenCount{get{return 1;}}
        protected override Visual GetVisualChild(int index)
        {
            if(index!=0)throw new ArgumentOutOfRangeException("index");
            return beads;
        }

        internal void PointAt(Point cursor)
        {
            if(!Flowing)return;
            if(pointer==null){
                double x=cursor.X-Center,y=cursor.Y-Center;
                if(x*x+y*y>=194*194)return;
                pointer=new RhineSpecimenProbe();
            }
            pointer.Aim(cursor,Center);
        }
        internal void LeavePointer(){if(pointer!=null)pointer.Leave();}

        void SetResolution(double sample)
        {
            scale=sample;
            size=(int)(Center*2*scale);
            bounds=new Int32Rect(0,0,size,size);
            pixels=new int[size*size];
            sheet=new WriteableBitmap(size,size,96,96,PixelFormats.Pbgra32,null);
        }
        // Keep all fibers. Adapt only the coverage buffer, targeting ~2 samples
        // per physical pixel. Hysteresis avoids thrashing during window resizing.
        bool FitResolution()
        {
            if(!IsLoaded || !IsVisible)return false;
            var source=PresentationSource.FromVisual(this);
            var root=source==null?null:source.RootVisual as Visual;
            if(root==null || source.CompositionTarget==null || !root.IsAncestorOf(this))return false;
            var rect=TransformToAncestor(root).TransformBounds(new Rect(RenderSize));
            double width=rect.Width*source.CompositionTarget.TransformToDevice.M11;
            if(width<=0)return false;
            double sample=width<(scale==1?174:158)?1:width<(scale==2?240:260)?1.5:2;
            if(sample==scale)return false;
            SetResolution(sample);
            return true;
        }

        // Integrate each hairline over the pixels along its major axis, distributing
        // the coverage between adjacent rows. The fractional end caps keep the
        // brightness constant while a joint moves across a pixel boundary.
        void Strand(Point a,Point b,Bundle dye)
        {
            bool steep=Math.Abs(b.Y-a.Y)>Math.Abs(b.X-a.X);
            double x0=scale*(steep?a.Y:a.X),y0=scale*(steep?a.X:a.Y)-.5;
            double x1=scale*(steep?b.Y:b.X),y1=scale*(steep?b.X:b.Y)-.5;
            if(x0>x1){double tmp=x0;x0=x1;x1=tmp;tmp=y0;y0=y1;y1=tmp;}
            if(x1-x0<.001)return;
            double slope=(y1-y0)/(x1-x0),alpha=dye.Density*scale*Math.Sqrt(1+slope*slope);
            int major=steep?size:1,minor=steep?1:size;
            for(int x=(int)x0;x<x1;x++){
                double left=Math.Max(x,x0),right=Math.Min(x+1,x1);
                double y=y0+slope*((left+right)*.5-x0);
                int iy=(int)y,index=x*major+iy*minor;
                double amount=(right-left)*alpha;
                Mix(index,dye,(int)(amount*(1-(y-iy))+.5));
                Mix(index+minor,dye,(int)(amount*(y-iy)+.5));
            }
        }
        // Blend premultiplied components in independent 16-bit lanes. Stop
        // the brightest diagonal highlights from overflowing into adjacent lanes.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        void Mix(int index,Bundle ink,int a)
        {
            if(a<=0 || (uint)index>=pixels.Length)return;
            const uint pairs=0x00FF00FFu;
            uint old=(uint)pixels[index],alpha=(uint)Math.Min(a,255),keep=256-alpha;
            uint rb=(((old & pairs)*keep+ink.RedBlue*alpha+0x00800080u)>>8)&pairs;
            uint ag=(((old>>8)&pairs)*keep+ink.AlphaGreen*alpha+0x80u)&0xFF00FF00u;
            pixels[index]=(int)(rb|ag);
        }
        // The fibers share one reusable, supersampled transparent surface.
        // Moving them does not invalidate layout or rasterize the optics.
        void DrawTissue(double time)
        {
            for(int i=0;i<Bands;i++){
                double phase=time*(i<9?.46+.071*i:1.17+.17*(i-9));
                sine[i]=Math.Sin(phase);cosine[i]=Math.Cos(phase);
            }
            bool probing=pointer!=null && pointer.Weight>0;
            for(int i=0;i<nodes.Length;i++){
                var n=nodes[i];
                int b=n.Band,k=9+b%4;
                double wave=n.SweepSin*sine[b]+n.SweepCos*cosine[b];
                double ripple=n.RippleSin*sine[k]+n.RippleCos*cosine[k];
                double x=n.Rest.X+n.Normal.X*(wave+ripple)+n.Normal.Y*ripple*.62;
                double y=n.Rest.Y+n.Normal.Y*(wave+ripple)-n.Normal.X*ripple*.62;
                if(probing)pointer.Refract(ref x,ref y,n.Flexibility);
                points[i]=new Point(x,y);
            }
            Array.Clear(pixels,0,pixels.Length);
            foreach(var band in strands){
                foreach(var f in band.Paths){
                    Point a=points[f.Joint];
                    for(int j=f.Start;j<f.Start+f.Length;j++){
                        Strand(a,points[j],band);
                        a=points[j];
                    }
                }
            }
            sheet.WritePixels(bounds,pixels,size*4,0);
            DrawBeads(time);
        }
        Point Along(Fiber f,double distance)
        {
            double index=distance*f.Length;
            int segment=Math.Min((int)index,f.Length-1);
            Point a=points[segment==0?f.Joint:f.Start+segment-1];
            return a+(points[f.Start+segment]-a)*(index-segment);
        }
        void DrawBeads(double time)
        {
            using(var c=beads.RenderOpen()){
                for(int i=0;i<buds.Count;i++){
                    double r=.72+.28*(i%4);
                    c.DrawEllipse(seed,null,points[buds[i]],r,r);
                }
                for(int i=0;i<conduits.Count;i++){
                    double t=(time/(6.1+i%6*.9)+i*.61803399)%1;
                    if(t<.43)TraceLight(c,conduits[i],t/.43);
                    if(excitation>0)TraceLight(c,conduits[i],1-excitation);
                }
                if(pointer!=null)pointer.Draw(c);
            }
        }
        void TraceLight(DrawingContext c,Fiber f,double u)
        {
            double envelope=Math.Sin(Math.PI*u);
            double radius=1+5.1*envelope;
            Point p=Along(f,u);
            c.PushOpacity(envelope);
            c.DrawLine(signal,Along(f,Math.Max(0,u-.038)),p);
            c.DrawEllipse(light,null,p,radius,radius);
            c.DrawEllipse(gilt,null,p,.94,.94);
            c.DrawEllipse(Brushes.White,null,p,.46,.46);
            c.Pop();
        }
        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawImage(sheet,new Rect(0,0,Center*2,Center*2));
        }
        // Let the compositor request frames only for this leaf, capped independently
        // of desktop refresh rate. Removing the clock also releases its render work.
        static readonly DependencyProperty TickProperty=DependencyProperty.Register("Tick",typeof(double),typeof(RhineTissue),
            new PropertyMetadata(0d,delegate(DependencyObject owner,DependencyPropertyChangedEventArgs e){((RhineTissue)owner).Advance();}));
        double elapsed,excitation;
        long last;
        internal long Frames {get;private set;}
        internal bool Flowing {get;private set;}
        internal void Illuminate(){if(Flowing)excitation=1;}
        internal void SetFlow(bool enabled)
        {
            bool resized=FitResolution();
            bool reset=!enabled && pointer!=null && pointer.Active;
            if(reset)pointer.Reset();
            if(resized || reset)DrawTissue(elapsed);
            if(resized)InvalidateVisual();
            if(Flowing==enabled)return;
            Flowing=enabled;
            if(!enabled){
                BeginAnimation(TickProperty,null);
                excitation=0;
                return;
            }
            last=Stopwatch.GetTimestamp();
            var clock=new DoubleAnimation(0,1,TimeSpan.FromSeconds(1)){RepeatBehavior=RepeatBehavior.Forever};
            Timeline.SetDesiredFrameRate(clock,30);
            BeginAnimation(TickProperty,clock);
        }
        void Advance()
        {
            if(!Flowing)return;
            long now=Stopwatch.GetTimestamp();
            double step=Math.Min(.085,(double)(now-last)/Stopwatch.Frequency);
            last=now;
            elapsed+=step*(1+excitation*.68);
            excitation=Math.Max(0,excitation-step/.68);
            if(pointer!=null && pointer.Active)pointer.Step(step);
            // Never wait for a previous GPU upload on the window dispatcher.
            // Keep the last complete sheet and its beads together until writable.
            if(!sheet.TryLock(new Duration(TimeSpan.Zero)))return;
            try {DrawTissue(elapsed);Frames++;}
            finally {sheet.Unlock();}
        }
    }
}
