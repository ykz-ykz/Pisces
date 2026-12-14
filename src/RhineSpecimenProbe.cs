using System;
using System.Windows;
using System.Windows.Media;

namespace Pisces
{
    // All coordinates are in the live tissue's local space. Input updates a
    // target only. Filtering, refraction and the lens use the same frame time.
    internal sealed class RhineSpecimenProbe
    {
        const double Reach=73;
        static readonly Drawing Optics=MakeOptics();
        readonly MatrixTransform transform=new MatrixTransform();
        double targetX,targetY,targetWeight,dx,dy,time;
        internal double Weight {get;private set;}
        internal double X {get;private set;}
        internal double Y {get;private set;}
        internal bool Active {get{return Weight>0 || targetWeight>0;}}

        internal void Aim(Point cursor,double center)
        {
            double x=cursor.X-center,y=cursor.Y-center;
            double radius=Math.Sqrt(x*x+y*y);
            if(!(radius<194)){Leave();return;}
            double amount=Math.Min(1,(194-radius)/31);
            targetWeight=amount*amount*(3-2*amount);
            // Keep the complete optical trace on the tissue at the rim.
            double scale=radius>137 ? 137/radius : 1;
            targetX=center+x*scale;
            targetY=center+y*scale;
            if(Weight==0){X=targetX;Y=targetY;}
        }
        internal void Leave(){targetWeight=0;}
        internal void Reset(){targetWeight=Weight=dx=dy=0;}

        internal void Step(double dt)
        {
            double blend=1-Math.Exp(-dt*20);
            double response=1-Math.Exp(-dt*(targetWeight>Weight?13:8));
            Weight+=(targetWeight-Weight)*response;
            if(Weight<.001 && targetWeight==0){Reset();return;}
            X+=(targetX-X)*blend;
            Y+=(targetY-Y)*blend;
            dx=Math.Max(-4,Math.Min(4,(targetX-X)*.12));
            dy=Math.Max(-4,Math.Min(4,(targetY-Y)*.12));
            time+=dt;
        }

        // A smooth compact field displaces each shared joint just once. At
        // the boundary both the force and its first derivative vanish.
        internal void Refract(ref double x,ref double y,double flexibility)
        {
            double ax=x-X,ay=y-Y;
            double k=1-(ax*ax+ay*ay)/(Reach*Reach);
            if(k<=0)return;
            double strength=Weight*flexibility*k*k;
            x+=strength*(.204*ax-.074*ay+dx);
            y+=strength*(.204*ay+.074*ax+dy);
        }

        internal void Draw(DrawingContext c)
        {
            if(Weight<=0)return;
            double radius=1+(1-Weight)*.17+.027*Math.Sin(time*2.9);
            double turn=time*.36+dx*.048;
            double a=radius*Math.Cos(turn),b=radius*Math.Sin(turn);
            transform.Matrix=new Matrix(a,b,-b,a,X,Y);
            c.PushOpacity(Weight);
            c.PushTransform(transform);
            c.DrawDrawing(Optics);
            c.Pop();
            c.Pop();
        }

        static Drawing MakeOptics()
        {
            var shape=new DrawingGroup();
            var amber=RhineArt.Ink("#EBEB7A15");
            var dark=RhineArt.Ink("#B0483626");
            var white=RhineArt.Ink("#F9FFFFF7");
            var halo=new RadialGradientBrush();
            halo.GradientStops.Add(new GradientStop(RhineArt.Ink("#B4FFF7CB").Color,0));
            halo.GradientStops.Add(new GradientStop(RhineArt.Ink("#52FFA733").Color,.32));
            halo.GradientStops.Add(new GradientStop(RhineArt.Ink("#00FF9623").Color,1));
            using(var c=shape.Open()){
                c.DrawEllipse(halo,null,new Point(),24,24);
                c.DrawGeometry(null,new Pen(white,2),Geometry.Parse("M-18,0 A18,18 0 0 1 0,-18 M18,0 A18,18 0 0 1 0,18"));
                c.DrawGeometry(null,new Pen(dark,.95),Geometry.Parse("M-18,0 A18,18 0 0 1 0,-18 M0,14 A14,14 0 0 1 -14,0"));
                c.DrawGeometry(null,new Pen(amber,1.65),Geometry.Parse("M18,0 A18,18 0 0 1 0,18"));
                c.DrawGeometry(null,new Pen(dark,.8),Geometry.Parse("M8,-14 L11,-19 M14,-8 L19,-11 M-8,14 L-11,19 M-14,8 L-19,11"));
                c.DrawEllipse(halo,null,new Point(18,0),6,6);
                c.DrawEllipse(amber,null,new Point(18,0),2.5,2.5);
                c.DrawEllipse(white,null,new Point(18,0),.95,.95);
                c.DrawEllipse(dark,null,new Point(-18,0),1.7,1.7);
            }
            shape.Freeze();
            return shape;
        }
    }
}
