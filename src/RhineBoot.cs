using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace Pisces
{
    internal sealed partial class RhineBoot
    {
        readonly ImageSource symbol;
        readonly Brush ink=RhineArt.Ink("#101310"), amber=RhineArt.Ink("#F28019");
        readonly Brush grain=RhineArt.Texture();
        readonly Brush paper=Shade(52,"#FFF3F1ED","#FFE9E6E0","#FFE6E2DC");
        readonly Brush mica=Shade(0,"#A3F8F6ED","#FAFFFAF4","#8FD3BCA3","#BCFFFFFF");
        readonly Brush edge=Shade(88,"#E9FFFFFF","#C9FFF4E2","#7FB8A895");
        readonly Brush rim=Shade(90,"#FFFFFFFF","#F8F9F4EE","#A7C3AC94");
        readonly Brush shade=Shade(89,"#247D5A39","#6D8C775F","#07885C38");
        readonly Brush shadow=Glow("#4688745A","#1788745A","#00856843");
        readonly Brush gild=Shade(0,"#1BFFD8AC","#FAFFEDD2","#DBF6A153","#EDFFF4DF");
        readonly Brush halo=Glow("#FFFFF9E2","#86FFAE55","#00FF9E38");
        readonly Brush fog=Glow("#FFF1EEE8","#D0F1EEE9","#00F4F0EC");
        readonly Brush frost=RhineArt.Ink("#86534736");
        readonly Brush flare=Glow("#FFFFFFFF","#A7FFFFF6","#00FFFBDD");
        readonly Brush reflection=Shade(0,"#00FFFFFF","#22FFFFFF","#A9FFFCF4","#15E0D3B9","#00EFEAE2");
        readonly Pen carbon,white,hair,measure,light,glassLine;
        readonly Geometry bridge,wordmark;
        readonly Geometry ticks;
        readonly FormattedText lab,division,tag,os,version,system,letters,legend;
        readonly FormattedText[] codes;
        readonly Geometry registration;
        static readonly Typeface Bold=new Typeface(new FontFamily("Arial"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal);
        static readonly Typeface Mono=new Typeface("Consolas");
        readonly double pixelDensity;
        FormattedText Text(string value,double size,Brush brush,Typeface face)
        {
            return new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,face,size,brush,pixelDensity);
        }
        static Pen Stroke(Brush brush,double width)
        {
            var pen=new Pen(brush,width);
            pen.Freeze();return pen;
        }
        static T Stops<T>(T b,string[] colors) where T:GradientBrush
        {
            for(int i=0;i<colors.Length;i++)b.GradientStops.Add(new GradientStop(RhineArt.Ink(colors[i]).Color,(double)i/(colors.Length-1)));
            b.Freeze();return b;
        }
        static Brush Shade(double deg,params string[] colors)
        {
            var b=new LinearGradientBrush(Colors.White,Colors.White,deg);
            b.GradientStops.Clear();return Stops(b,colors);
        }
        static Brush Glow(params string[] colors){return Stops(new RadialGradientBrush(),colors);}
        static double Unit(double f){return f<0?0:f>1?1:f;}
        static double Phase(double ms,double from,double span){return Unit((ms-from)/span);}
        static double Ease(double x){return x*x*(3-2*x);}
        static double Fall(double x){return x*x*x*x;}
        static Point At(double degrees,double radius)
        {
            double a=degrees*Math.PI/180;
            return new Point(radius*Math.Cos(a),radius*Math.Sin(a));
        }
        internal RhineBoot(ImageSource symbol,double pixelsPerDip)
        {
            this.symbol=symbol;pixelDensity=pixelsPerDip;
            IsHitTestVisible=true;ClipToBounds=true;
            SnapsToDevicePixels=false;UseLayoutRounding=false;
            TextOptions.SetTextFormattingMode(this,TextFormattingMode.Ideal);
            carbon=Stroke(ink,1.52);white=Stroke(Brushes.White,2.7);
            hair=Stroke(ink,.95);
            glassLine=Stroke(RhineArt.Ink("#52827861"),.62);
            bridge=Geometry.Parse("M-36 3C-18 -11 17 5 36 -3C18 11 -17 -5 -36 3Z");
            bridge.Freeze();
            measure=Stroke(RhineArt.Ink("#6E353631"),.76);
            light=Stroke(Brushes.White,.95);
            lab=Text("RHINE LAB",21.5,ink,Bold);
            division=Text("LINGUISTIC ANALYSIS",8.3,ink,Bold);
            os=Text("PISCES  OS",16,ink,Bold);
            wordmark=Text("PISCES",64,ink,Bold).BuildGeometry(new Point());
            wordmark.Freeze();
            tag=Text("R H I N E   L A B",14,Brushes.White,Bold);
            var rev=typeof(RhineBoot).Assembly.GetName().Version;
            version=Text("REV  "+rev.ToString(3),12,ink,Mono);
            system=Text("POWERED BY  PISCES",10,ink,Bold);
            letters=Text("LANGUAGE SYSTEM",10.1,ink,Bold);
            legend=Text("SYSTEM ONLINE",15.5,ink,Mono);
            codes=new[]{Text("01  /  INIT",12,ink,Mono),Text("02  /  SYNC",12,ink,Mono),Text("03  /  READY",12,ink,Mono)};
            ticks=Dial();
            registration=Geometry.Parse("M-4,0 H4 M0,-4 V4");
            registration.Freeze();
        }
        static Geometry Dial()
        {
            var geometry=new StreamGeometry();
            using(var g=geometry.Open()){
                for(int i=0;i<120;i++){
                    if(i%30>8 && i%30<22)continue;
                    g.BeginFigure(At(i*3,188),false,false);
                    g.LineTo(At(i*3,i%10==0?198:i%5==0?194:191),true,false);
                }
            }
            geometry.Freeze();return geometry;
        }
        static void Arc(DrawingContext c,Pen pen,double radius,double start,double sweep,Brush bead=null,double size=0)
        {
            var p=At(start,radius);
            var end=At(start+sweep,radius);
            var arc=new StreamGeometry();
            using(var g=arc.Open()){
                g.BeginFigure(p,false,false);
                g.ArcTo(end,new Size(radius,radius),0,Math.Abs(sweep)>180,
                    sweep>0?SweepDirection.Clockwise:SweepDirection.Counterclockwise,true,false);
            }
            arc.Freeze();
            c.DrawGeometry(null,pen,arc);
            if(bead!=null)c.DrawEllipse(bead,null,end,size,size);
        }

        // The small lenses form the mark. At lock, each inner 120-degree arc
        // becomes one stroke of the original Pisces silhouette (100 unit grid).
        void Iris(DrawingContext c,double ms)
        {
            double arrive=Phase(ms,0,780),spin=1-Fall(1-arrive);
            double lockOn=Ease(Phase(ms,675,280)),collapse=Ease(Phase(ms,922,280));
            double outer=(178+312*(1-spin))*(1-.77*collapse);
            double inner=(162+184*(1-spin))*(1-.74*collapse);
            double phase=spin*227+ms*.068;
            double fade=1-Ease(Phase(ms,989,191));
            if(fade<=0)return;
            c.PushOpacity(fade);
            if(ms<1010){
                c.PushOpacity(Ease(Phase(ms,193,326))*(1-Ease(Phase(ms,813,197))));
                c.PushTransform(new RotateTransform(phase*.42-30));
                c.DrawGeometry(null,measure,ticks);
                c.Pop();c.Pop();
            }
            c.PushOpacity(Ease(Phase(ms,60,133)));
            Arc(c,carbon,outer,phase+48+collapse*90,251+76*spin,ink,(4+5*(1-spin))*(1-collapse));
            c.Pop();
            Arc(c,white,inner,264-phase-collapse*115,-(219+107*arrive),Brushes.White,(5+3*(1-spin))*(1-collapse));
            for(int k=0;k<2;k++){
                double a=180*k;
                if(ms<980){
                    c.PushOpacity(1-Ease(Phase(ms,790,190)));
                    Arc(c,hair,80-14*lockOn,a+65+phase*.51+lockOn*23,111-34*lockOn);
                    c.Pop();
                }
                var point=At(a+phase*.81+56+collapse*67,(126+19*(1-spin))*(1-.93*collapse));
                c.DrawEllipse(amber,null,point,4,4);
            }
            if(ms<790){
                double start=-legend.Width*.5;
                c.PushOpacity(1-Ease(Phase(ms,622,168)));
                double scan=Phase(ms,73,318);
                c.PushClip(new RectangleGeometry(new Rect(start-1,-18,(legend.Width+2)*scan,36)));
                c.DrawText(legend,new Point(start,-legend.Height*.5));c.Pop();
                for(int k=0;k<14;k++){
                    double t=Phase(ms,43+22*k,95);
                    if(t>0 && t<1){
                        double size=13*(1-Ease(t));
                        c.DrawRectangle(ink,null,new Rect(start+legend.Width*k/14,-size*.5,legend.Width/14-.8,size));
                    }
                }
                c.Pop();
            }
            if(ms>678){
                double focus=Ease(Phase(ms,678,144))*(1-Ease(Phase(ms,959,170)));
                c.DrawEllipse(ink,null,new Point(),9*focus,9*focus);
                for(int k=0;k<4;k++)
                    c.DrawEllipse(ink,null,At(45+90*k+90*lockOn,31*focus),1.85*focus,1.85*focus);
            }
            c.Pop();
        }

        static Geometry Crescent(double fold)
        {
            double start=-80.5+47.5*fold;
            double length=26.85+13.15*fold;
            double right=-59+61*fold,inside=-60.45+51.45*fold;
            double y=15+14*fold,back=14.6+7.4*fold;
            var shape=new StreamGeometry();
            using(var g=shape.Open()){
                g.BeginFigure(new Point(start,-length),true,true);
                g.BezierTo(new Point(right,-y),new Point(right,y),new Point(start,length),true,false);
                g.BezierTo(new Point(inside,back),new Point(inside,-back),new Point(start,-length),true,false);
            }
            shape.Freeze();return shape;
        }

        void Assemble(DrawingContext c,double ms,double center)
        {
            double align=Ease(Phase(ms,697,230)),fold=Ease(Phase(ms,937,273));
            double scale=1+.175*fold;
            c.PushTransform(new MatrixTransform(scale,0,0,scale,center,0));
            if(fold>=1){
                c.DrawImage(symbol,new Rect(-36,-40,72,80));
            }else{
                var curve=Crescent(fold);
                double wrap=Ease(Phase(ms,712,207))*(1-Ease(Phase(ms,927,143)));
                c.PushOpacity(Ease(Phase(ms,697,112)));
                for(int i=0;i<2;i++){
                    c.PushTransform(new RotateTransform(i*180));
                    c.PushTransform(new TranslateTransform(-21*(1-align),0));
                    if(wrap>.002){
                        c.PushTransform(new TranslateTransform(-96+47.5*fold,0));
                        // Wind up from opposite sides. The trailing edge retracts
                        // first, leaving the inner edge of each lens in place.
                        double sweep=237*wrap;
                        Arc(c,hair,31,180-sweep*.5,sweep);
                        c.Pop();
                    }
                    c.DrawGeometry(ink,null,curve);
                    c.Pop();c.Pop();
                }
                c.Pop();
                double reach=36*Ease(Phase(ms,1040,166));
                if(reach>0){
                    c.PushClip(new RectangleGeometry(new Rect(-reach,-8,reach*2,16)));
                    c.DrawGeometry(ink,null,bridge);c.Pop();
                }
            }
            c.Pop();
        }

        void Mark(DrawingContext c,double ms)
        {
            double travel=Ease(Phase(ms,1140,295));
            double line=wordmark.Bounds.Width;
            double left=-(line+108)*.5;
            Assemble(c,ms,(left+42)*travel);
            if(ms<=1370)return;

            // Develop the same outline from negative to positive. Each frame
            // uses the ink bounds, not the font advance or an estimated offset.
            left+=108;
            c.PushTransform(new TranslateTransform(left-wordmark.Bounds.Left,-42-wordmark.Bounds.Top));
            double front=Ease(Phase(ms,1370,216));
            double back=Ease(Phase(ms,1454,203));
            var rect=wordmark.Bounds;
            if(back>0){
                c.PushClip(new RectangleGeometry(new Rect(rect.X-1,rect.Y-2,(line+2)*back,rect.Height+4)));
                c.DrawGeometry(ink,null,wordmark);
                c.Pop();
            }
            if(front>back){
                var reverse=new Rect(rect.X-1+(line+2)*back,rect.Y-3,(line+2)*(front-back),rect.Height+6);
                c.DrawRectangle(ink,null,reverse);
                c.PushClip(new RectangleGeometry(reverse));
                c.DrawGeometry(Brushes.White,null,wordmark);
                c.Pop();
            }
            c.Pop();

            double width=line*Ease(Phase(ms,1430,246));
            if(width<=0)return;
            c.DrawRectangle(ink,null,new Rect(left,21,width,25));
            double develop=Ease(Phase(ms,1510,214));
            c.PushClip(new RectangleGeometry(new Rect(left,21,width*develop,25)));
            c.DrawText(tag,new Point(left+(line-tag.Width)*.5,33-tag.Height*.5));
            c.Pop();
            if(develop<1)c.DrawRectangle(amber,null,new Rect(left+width,21,3*(1-develop),25));
        }
        // Project each glass slide from three edges. The facets have separate
        // transmission, specular edges and a soft footprint on the paper below.
        static void Facet(DrawingContext c,Brush brush,Point root,Vector a,Vector b)
        {
            var transform=new MatrixTransform(a.X,a.Y,b.X,b.Y,root.X,root.Y);
            transform.Freeze();
            c.PushTransform(transform);
            c.DrawRectangle(brush,null,new Rect(0,0,1,1));
            c.Pop();
        }
        // The glass files rise in two waves around the clear central field.
        // The glint and the cast light share the same travelling focal plane.
        void Archive(DrawingContext c,double ms,double w,double visibleLeft)
        {
            double t=Phase(ms,976,1680);
            int limit=(int)Math.Ceiling(w/39)+10;
            double pan=66*Ease(t),front=-.65*w+1.28*w*Phase(ms,1140,1320);
            for(int i=limit;i>=-limit;i--){
                double x=i*19.5-pan;
                if(x<visibleLeft-59 || x>w*.5+143)continue;
                double f=Math.Min(1,2*Math.Abs(x)/w);
                double lift=Ease(Phase(ms,976+311*(1-f)+Math.Abs(i%4)*9,542));
                if(lift<.001)continue;
                double phi=x*.0054-t*1.32;
                double y=-Math.Sin(x*.0042)*155+34*Math.Cos(phi)+75*(1-lift);
                double turn=Math.Sin(phi+.68)*.42+.26*(1-lift);
                Vector run=new Vector(11.6,-1.6*Math.Cos(phi));
                Vector spine=new Vector(-53+98*Math.Sin(turn),91+43*Math.Cos(phi));
                double pass=Ease(Unit(1-Math.Abs(x-front)/100));
                double tip=Ease(Unit(1-Math.Abs(x-front)/32));
                bool amberGlass=i==16 || i==-13;
                Vector height=new Vector(.3,-(46+26*Math.Cos(phi*.86)+pass*21+(amberGlass?19:0))*lift);
                var foot=new Point(x,y)-spine*.5;
                double clear=Ease(Unit((Math.Abs(x)-62)/232));
                double alpha=(.07+.93*clear)*lift;
                var top=foot+height;
                var nose=top+spine;
                if(alpha<1)c.PushOpacity(alpha);
                Facet(c,shadow,foot-new Vector(46,24),new Vector(80,0),spine+new Vector(-9,77));
                Facet(c,shade,foot,spine,height);
                Facet(c,amberGlass?gild:edge,foot+spine,run,height);
                Facet(c,amberGlass?gild:mica,top,run,spine);
                Facet(c,rim,top,run,new Vector(0,2));
                c.DrawLine(light,top,nose);
                c.DrawLine(light,nose,nose+run);
                c.DrawLine(glassLine,nose+run,nose+run-height);
                // A short etched index, viewed through the end of each file.
                Point pin=nose+run*.5+new Vector(0,5);
                c.DrawEllipse(amberGlass?ink:frost,null,pin,1.18,1.18);
                if(i%5==0){
                    for(int j=0;j<3;j++){
                        var tick=pin-height*.18+new Vector(-2,3*j);
                        c.DrawLine(measure,tick,tick+run*(j==0?.36:.19));
                    }
                }
                if(pass>0 || amberGlass){
                    double d=6+11*pass+(amberGlass?5:0);
                    c.DrawEllipse(halo,null,nose,d,d);
                    c.DrawEllipse(Brushes.White,null,nose,1+tip,1+tip);
                    if(tip>0)c.DrawEllipse(flare,null,nose,46*tip,1.3);
                }
                if(alpha<1)c.Pop();
            }
            c.DrawEllipse(fog,null,new Point(),308,142);
        }

        void Margins(DrawingContext c,double ms,double w,double h)
        {
            double x=34-w*.5,y=36-h*.5;
            double bottom=h*.5-37,right=w*.5-37;
            c.DrawText(lab,new Point(x,y));
            c.DrawText(division,new Point(x+1,y+24));
            c.DrawText(os,new Point(x,y+33));
            c.DrawRectangle(ink,null,new Rect(right-19,bottom-6,19,3));
            c.DrawText(system,new Point(right-system.Width-26,bottom-system.Height));
            c.DrawText(codes[ms<690?0:ms<1560?1:2],new Point(x,bottom-12));
            for(int i=0;i<26;i++){
                double height=3+(i%5==0?5:1);
                c.DrawRectangle(i*78<ms?ink:Brushes.White,null,new Rect(x+4*i,bottom-21-height,2,height));
            }
            c.DrawRectangle(amber,null,new Rect(x+Math.Min(ms/78,25)*4,bottom-32,3,11));
            if(w>1040){
                c.DrawText(version,new Point(x+128,bottom-12));
                c.DrawText(letters,new Point(1-letters.Width*.5,bottom-12));
            }
            for(int side=-1;side<=1;side+=2){
                c.PushTransform(new TranslateTransform((w*.5-42)*side,0));
                c.DrawGeometry(null,measure,registration);
                c.Pop();
            }
        }
        // A single sloping sheet of ground glass clears the real workspace.
        // Hit testing uses the same plane, so partly hidden actions cannot fire.
        const double Tilt=.17, Feather=156;
        double Scale {get{return Math.Min(ActualWidth/830,ActualHeight/676);}}
        static double Front(double ms,double w,double h)
        {
            double p=Phase(ms,SweepAt,FinishAt-SweepAt);
            return (.56*p+.44*Ease(p)-.5)*(w+h*Tilt+2*Feather);
        }
        bool ClearAt(Point p)
        {
            if(!Opening || Scale<=0)return false;
            double plane=Front((double)GetValue(TimeProperty),ActualWidth/Scale,ActualHeight/Scale);
            return (p.X-ActualWidth*.5+(p.Y-ActualHeight*.5)*Tilt)/Scale < plane-Feather*.61;
        }
        static Brush Exposure(double ridge)
        {
            // Absolute coordinates keep the sheet anchored to the viewport
            // even when artwork extends beyond its edges or the window resizes.
            double dx=2*Feather/(1+Tilt*Tilt);
            var mask=new LinearGradientBrush {
                MappingMode=BrushMappingMode.Absolute,
                StartPoint=new Point(ridge-Feather,0),
                EndPoint=new Point(ridge-Feather+dx,Tilt*dx)
            };
            mask.GradientStops.Add(new GradientStop(Colors.Transparent,0));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(28,0,0,0),.29));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(173,0,0,0),.52));
            mask.GradientStops.Add(new GradientStop(Color.FromArgb(247,0,0,0),.74));
            mask.GradientStops.Add(new GradientStop(Colors.Black,1));
            mask.Freeze();return mask;
        }
        void GlancingLight(DrawingContext c,double ridge,double h)
        {
            c.PushTransform(new MatrixTransform(1,0,-Tilt,1,ridge,0));
            c.DrawRectangle(reflection,null,new Rect(-80,-h*.5,166,h));
            c.DrawRectangle(light.Brush,null,new Rect(-5,-h*.5,1.3,h));
            c.DrawRectangle(frost,null,new Rect(9,-h*.5,.6,h));
            c.DrawRectangle(rim,null,new Rect(-27,-h*.5,.7,h));
            c.Pop();
        }
        protected override void OnRender(DrawingContext c)
        {
            if(ActualWidth<1 || ActualHeight<1)return;
            double ms=(double)GetValue(TimeProperty);
            double scale=Scale;
            double w=ActualWidth/scale,h=ActualHeight/scale;
            c.PushTransform(new MatrixTransform(scale,0,0,scale,ActualWidth*.5,ActualHeight*.5));
            double ridge=Front(ms,w,h);
            bool clearing=ms>SweepAt;
            // Keep the offscreen surface bounded during the handoff. In
            // particular, do not composite the invisible files behind the rail.
            double visibleLeft=Math.Max(-w*.5-1,ridge-Feather-Tilt*h*.5);
            if(clearing){
                c.PushClip(new RectangleGeometry(new Rect(visibleLeft,-h*.5-1,w*.5+1-visibleLeft,h+2)));
                c.PushOpacityMask(Exposure(ridge));
            }
            var rect=new Rect(-w*.5-1,-h*.5-1,w+2,h+2);
            c.DrawRectangle(paper,null,rect);
            c.DrawRectangle(grain,null,rect);
            c.DrawEllipse(fog,null,new Point(),w*.6,h*.7);
            if(ms<1420){
                c.PushOpacity(.029*(1-Ease(Phase(ms,838,582))));
                for(int i=-1;i<=1;i+=2){
                    double x=i*(w*.48-38+43*Phase(ms,0,1420));
                    c.DrawImage(symbol,new Rect(x-239,-265,478,530));
                }
                c.Pop();
            }
            if(ms>976)Archive(c,ms,w,visibleLeft);
            if(ms<1180)Iris(c,ms);
            if(ms>697 && ms<2220){
                c.PushOpacity(1-Ease(Phase(ms,2010,210)));
                Mark(c,ms);
                c.Pop();
            }
            double annotations=Ease(Phase(ms,102,185))*(1-Ease(Phase(ms,SweepAt-109,167)));
            if(annotations>0){
                c.PushOpacity(annotations);
                Margins(c,ms,w,h);
                c.Pop();
            }
            if(clearing){c.Pop();c.Pop();GlancingLight(c,ridge,h);}
            c.Pop();
        }
    }
}
