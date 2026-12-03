using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;

namespace Pisces
{
    // Color and refraction are sampled independently of the WPF text layer.
    internal sealed class LiquidLens
    {
        const int Tile = 6;
        internal const double TintOpacity = .16;
        const int TintWeight = (int)(256*TintOpacity+.5);
        struct Tap
        {
            public int index;
            public byte fx, fy;
            public Tap(double x,double y,int stride)
            {
                index=(int)y*stride+(int)x;
                fx=(byte)((x-(int)x)*256); fy=(byte)((y-(int)y)*256);
            }
        }
        struct Ray
        {
            public Tap field,red,green,blue;
            public byte clear,medium,reflection,occlusion;
        }
        int width,height,stride,columns,rows;
        Ray[] rays;
        int[] output,sharp,tiles,frost,mid;
        readonly bool animate;
        int[] sourceX,weightX;
        int sourceWidth,sourceLeft,tileWidth;
        bool first=true;
        double startTone;
        long started;
        public int[] Pixels { get { return output; } }
        public bool Dark { get; private set; }
        public double Tone { get; private set; }
        internal static double Radius(double w,double h)
        {
            double r=Math.Min(w,h)*.48;
            return r<=29 ? r : 29+15*(1-Math.Exp(-(r-29)/15));
        }
        public LiquidLens(int w,int h,bool animate,LiquidLens previous)
        {
            this.animate=animate;
            Tone=previous==null ? double.NaN : previous.Tone;
            if(previous!=null){Dark=previous.Dark; startTone=previous.startTone; started=previous.started;}
            Resize(w,h);
        }
        static void Reserve<T>(ref T[] data,int count)
        {
            if(data==null || data.Length<count)
                data=new T[Math.Max(count,data==null ? 0 : data.Length+data.Length/2)];
        }
        // On a straight side only its normal coordinate refracts. Reuse that cross-section
        // along the entire edge, then apply the position-dependent glint.
        struct Edge
        {
            public Ray ray;
            public double reflection,occlusion;
            public Ray Lit(double envelope)
            {
                var lit=ray;
                lit.reflection=Byte(reflection*envelope);
                lit.occlusion=Byte(occlusion*envelope);
                return lit;
            }
        }
        Edge[] xEdges;
        Tap[] fieldX;
        Bevel[] corners;
        double cornerRadius=-1;
        int centerInset,centerWidth;
        int[] flatTop,flatBottom;
        double[] topLight,bottomLight,sideLight;

        public void Resize(int w,int h)
        {
            if(width==w && height==h)return;
            width=w;height=h;stride=w+1;sourceWidth=0;first=true;
            columns=(w+Tile-1)/Tile+1;rows=(h+Tile-1)/Tile+1;
            Reserve(ref output,w*h);Reserve(ref sharp,stride*(h+1));
            Reserve(ref tiles,columns*rows);Reserve(ref frost,columns*rows);Reserve(ref mid,columns*rows);
            Reserve(ref xEdges,w);Reserve(ref fieldX,w);
            Reserve(ref topLight,w);Reserve(ref bottomLight,w);Reserve(ref sideLight,w);
            double radius=Radius(w,h);
            // The four rounded corners have identical depth and bend magnitude; only
            // the signs of their normals and their lighting change across the face.
            int span=(int)Math.Ceiling(radius-.5);
            if(radius!=cornerRadius)
            {
                Reserve(ref corners,span*span);
                for(int iy=0;iy<span;iy++)
                for(int ix=0;ix<span;ix++)
                {
                    double ox=radius-(ix+.5),oy=radius-(iy+.5);
                    double norm=Math.Sqrt(ox*ox+oy*oy);
                    corners[iy*span+ix]=new Bevel(radius,radius-norm,ox/norm,oy/norm);
                }
                cornerRadius=radius;
            }
            // Even the most oblique bevel has no influence beyond 32 DIPs.
            const int reach=32;
            centerInset=Math.Max(span,reach);
            centerWidth=Math.Max(0,w-2*centerInset);
            int centerHeight=Math.Max(0,h-2*centerInset);
            Reserve(ref rays,w*h-centerWidth*centerHeight);
            if(centerWidth>0 && centerHeight>0){Reserve(ref flatTop,w);Reserve(ref flatBottom,w);}
            int rayIndex=0;
            for(int x=0;x<w;x++)
            {
                double dx=x+.5-w*.5;
                fieldX[x]=new Tap(Math.Max(0,(x+.5)/Tile-.5),0,columns);
                topLight[x]=Light(dx,w,-1);bottomLight[x]=Light(dx,w,1);sideLight[x]=Light(dx,w,0);
                int inset=Math.Min(x,w-1-x);
                if(inset<reach)
                {
                    int direction=Math.Sign(dx);
                    xEdges[x]=Trace(x,0,new Bevel(radius,inset+.5,direction,0),direction,0);
                }
            }
            for(int y=0;y<h;y++)
            {
                double dy=y+.5-h*.5;
                int iy=Math.Min(y,h-1-y);
                var rowEdge=iy<reach ? Trace(0,y,new Bevel(radius,iy+.5,0,1),0,Math.Sign(dy)) : default(Edge);
                var rowField=new Tap(0,Math.Max(0,(y+.5)/Tile-.5),columns);
                double[] faceLight=dy==0 ? sideLight : dy<0 ? topLight : bottomLight;
                int sharpRow=y*stride;
                for(int x=0;x<w;x++)
                {
                    // The center only reads the regular frost grid. Store rays for the
                    // surrounding band; no per-pixel optics record is needed inside.
                    if(x==centerInset && y>=centerInset && y<h-centerInset)x+=centerWidth;
                    int ix=Math.Min(x,w-1-x);
                    Ray ray;
                    if(ix<span && iy<span)
                    {
                        double dx=x+.5-w*.5;
                        var bevel=corners[iy*span+ix];
                        double nx=bevel.nx*Math.Sign(dx),ny=bevel.ny*Math.Sign(dy);
                        var corner=Trace(x,y,bevel,nx,ny);
                        ray=corner.Lit(Light(dx,w,ny));
                    }
                    else if(ix>=reach && iy>=reach)
                    {
                        var field=fieldX[x];
                        field.index+=rowField.index;field.fy=rowField.fy;
                        ray=new Ray{field=field};
                    }
                    else if(iy<=ix)
                    {
                        ray=rowEdge.Lit(faceLight[x]);
                        ray.field.index+=fieldX[x].index;ray.field.fx=fieldX[x].fx;
                        ray.red.index+=x;ray.green.index+=x;ray.blue.index+=x;
                    }
                    else
                    {
                        ray=xEdges[x].Lit(sideLight[x]);
                        ray.field.index+=rowField.index;ray.field.fy=rowField.fy;
                        ray.red.index+=sharpRow;ray.green.index+=sharpRow;ray.blue.index+=sharpRow;
                    }
                    rays[rayIndex++]=ray;
                }
            }
        }
        static double Light(double dx,int w,double ny){return .78+.22*Math.Cos(dx*4/w+ny*.7);}
        struct Bevel
        {
            public double nx,ny,corner,side,bend,split,edgeLine,roll,lip;
            public byte clear,medium;
            public Bevel(double radius,double depth,double nx,double ny)
            {
                this.nx=nx;this.ny=ny;
                corner=4*nx*nx*ny*ny;
                side=nx*nx;
                double wall=Math.Min(radius*.22,2.5+3.1*side+1.3*corner);
                double bevel=Math.Min(radius*.59,10+6*side+6*corner);
                double edge=Smooth(1-depth/bevel);
                bend=bevel*(.81+.14*corner)*edge*Smooth((depth+.8)/(wall*.75));
                split=(.82+.67*corner)*edge*edge;
                clear=Byte(.94*edge);
                medium=Byte(.94*Smooth(1-depth/(bevel+10)));
                edgeLine=roll=lip=0;
                if(depth>=-.5 && depth<bevel+4)
                {
                    edgeLine=Bell(depth,.85,.78);
                    roll=Bell(depth,wall*.65,wall*.63);
                    lip=Bell(depth,wall*1.35,wall*1.45);
                }
            }
        }
        Edge Trace(int x,int y,Bevel bevel,double nx,double ny)
        {
            double sx=x-nx*bevel.bend,sy=y-ny*bevel.bend;
            var result=new Edge();
            if(bevel.lip!=0)
            {
                double bottom=Unit(.5+.48*ny-.12*nx),top=1-bottom;
                result.occlusion=.34*top*bevel.edgeLine+(.14*top+.035*bevel.side)*bevel.roll;
                result.reflection=.57*bottom*bevel.edgeLine+(.055+.08*bottom+.09*top+.05*bevel.corner)*bevel.lip;
            }
            result.ray.field=new Tap(Math.Max(0,(sx+.5)/Tile-.5),Math.Max(0,(sy+.5)/Tile-.5),columns);
            result.ray.clear=bevel.clear;
            result.ray.medium=bevel.medium;
            if(bevel.clear!=0)
            {
                result.ray.red=SharpTap(sx-nx*bevel.split,sy-ny*bevel.split);
                result.ray.green=SharpTap(sx,sy);
                result.ray.blue=SharpTap(sx+nx*bevel.split,sy+ny*bevel.split);
            }
            return result;
        }

        static double Unit(double x){return Math.Max(0,Math.Min(1,x));}
        static double Smooth(double x){x=Unit(x);return x*x*(3-2*x);}
        static double Bell(double x,double center,double width){double t=(x-center)/width;return Math.Exp(-t*t);}
        static byte Byte(double x){return (byte)Math.Round(255*x);}
        Tap SharpTap(double x,double y)
        {
            return new Tap(Math.Max(0,Math.Min(width-1,x)),Math.Max(0,Math.Min(height-1,y)),stride);
        }
        // Interpolate RGB in parallel with eight fractional bits per channel.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static int Mix(int a,int b,int t)
        {
            unchecked {
                int s=256-t;
                return ((((a&0xff00ff)*s+(b&0xff00ff)*t)>>8)&0xff00ff) |
                       ((((a&0xff00)*s+(b&0xff00)*t)>>8)&0xff00);
            }
        }
        static int Sample(int[] colors,int pitch,Tap p)
        {
            int i=p.index;
            return Mix(Mix(colors[i],colors[i+1],p.fx),Mix(colors[i+pitch],colors[i+pitch+1],p.fx),p.fy);
        }
        static int Diffuse(int farLeft,int left,int center,int right,int farRight)
        {
            // Symmetric five-tap binomial filter (1,4,6,4,1) on the coarse color field.
            return Mix(Mix(left,right,128),Mix(center,Mix(farLeft,farRight,128),64),128);
        }
        static int Component(int[] colors,int pitch,Tap p,int shift)
        {
            int i=p.index;
            int a=(colors[i]>>shift)&255,b=(colors[i+1]>>shift)&255;
            int c=(colors[i+pitch]>>shift)&255,d=(colors[i+pitch+1]>>shift)&255;
            int top=(a<<8)+(b-a)*p.fx, bottom=(c<<8)+(d-c)*p.fx;
            return ((top<<8)+(bottom-top)*p.fy)>>16;
        }
        static void Axis(int dest,int count,int source,int origin,int available,out int index,out int fraction)
        {
            double at=Math.Max(0,Math.Min(source-1,(dest+.5)*source/count-.5));
            at=Math.Max(0,Math.Min(available-1,origin+at));
            index=(int)at;fraction=(int)((at-index)*256);
        }
        bool ReadBackdrop(int[] source,Rectangle crop,Size tile)
        {
            if(crop.Width==width && crop.Height==height && crop.X>=0 && crop.Y>=0 &&
                crop.Right<=tile.Width && crop.Bottom<=tile.Height)
            {
                // Native-size frames need no coordinate mapping or interpolation.
                bool different=first;
                for(int y=0;y<height;y++)
                {
                    int src=(crop.Y+y)*tile.Width+crop.X,dest=y*stride;
                    for(int x=0;x<width;x++)
                    {
                        int rgb=source[src+x]&0xffffff;
                        if(sharp[dest+x]!=rgb){different=true;sharp[dest+x]=rgb;}
                    }
                    sharp[dest+width]=sharp[dest+width-1];
                }
                if(different)Array.Copy(sharp,(height-1)*stride,sharp,height*stride,stride);
                return different;
            }
            if(sourceWidth!=crop.Width || sourceLeft!=crop.X || tileWidth!=tile.Width)
            {
                sourceWidth=crop.Width;sourceLeft=crop.X;tileWidth=tile.Width;
                Reserve(ref sourceX,width);Reserve(ref weightX,width);
                for(int x=0;x<width;x++) Axis(x,width,crop.Width,crop.X,tile.Width,out sourceX[x],out weightX[x]);
            }
            bool changed=first;
            for(int y=0;y<height;y++)
            {
                int sy,fy;Axis(y,height,crop.Height,crop.Y,tile.Height,out sy,out fy);
                int row=sy*tile.Width,next=Math.Min(sy+1,tile.Height-1)*tile.Width,dest=y*stride;
                for(int x=0;x<width;x++)
                {
                    int ix=sourceX[x],fx=weightX[x], color=source[row+ix]&0xffffff;
                    if(fx!=0 || fy!=0)
                    {
                        int right=Math.Min(ix+1,tile.Width-1);
                        color=Mix(Mix(color,source[row+right],fx),Mix(source[next+ix],source[next+right],fx),fy);
                    }
                    if(sharp[dest+x]!=color){sharp[dest+x]=color;changed=true;}
                }
                sharp[dest+width]=sharp[dest+width-1];
            }
            if(changed) Array.Copy(sharp,(height-1)*stride,sharp,height*stride,stride);
            return changed;
        }
        double BuildTiles()
        {
            long sum=0;
            for(int gy=0;gy<rows-1;gy++)
            {
                for(int gx=0;gx<columns-1;gx++)
                {
                    int r=0,g=0,b=0, x0=gx*Tile,y0=gy*Tile;
                    int x1=Math.Min(width,x0+Tile), y1=Math.Min(height,y0+Tile);
                    for(int y=y0;y<y1;y++)
                    for(int i=y*stride+x0;i<y*stride+x1;i++)
                    {
                        int c=sharp[i];r+=c>>16;g+=(c>>8)&255;b+=c&255;
                    }
                    int count=(x1-x0)*(y1-y0);
                    tiles[gy*columns+gx]=((r/count)<<16)|((g/count)<<8)|(b/count);
                    sum+=54*r+183*g+19*b;
                }
                tiles[(gy+1)*columns-1]=tiles[(gy+1)*columns-2];
            }
            Array.Copy(tiles,(rows-2)*columns,tiles,(rows-1)*columns,columns);
            Array.Copy(tiles,mid,columns*rows);
            // Blur only the low-frequency face. Background lettering becomes diffuse while
            // the clear bevel still bends fine lines and borrows their actual colors.
            for(int y=0;y<rows;y++)
            for(int x=0;x<columns;x++)
            {
                int row=y*columns;
                frost[row+x]=Diffuse(tiles[row+Math.Max(0,x-2)],tiles[row+Math.Max(0,x-1)],tiles[row+x],
                    tiles[row+Math.Min(columns-1,x+1)],tiles[row+Math.Min(columns-1,x+2)]);
            }
            for(int y=0;y<rows;y++)
            for(int x=0;x<columns;x++)
            {
                int i=y*columns+x;
                tiles[i]=Diffuse(frost[Math.Max(0,y-2)*columns+x],frost[Math.Max(0,y-1)*columns+x],frost[i],
                    frost[Math.Min(rows-1,y+1)*columns+x],frost[Math.Min(rows-1,y+2)*columns+x]);
                tiles[i]=Mix(tiles[i],mid[i],49);
            }
            return sum/(width*height*256.0);
        }
        public bool Update(int[] source,int sw,int sh)
        {
            return Update(source,new Rectangle(0,0,sw,sh),new Size(sw,sh));
        }
        public bool Update(int[] source,Rectangle crop,Size tile,bool readBackdrop=true)
        {
            bool changed=readBackdrop && ReadBackdrop(source,crop,tile);
            long now=Stopwatch.GetTimestamp();
            if(changed)
            {
                double mean=BuildTiles();
                bool night=mean<(double.IsNaN(Tone) ? 128 : Dark ? 143 : 113);
                if(double.IsNaN(Tone)) Tone=night ? 1 : 0;
                if(night!=Dark){startTone=Tone;started=now;Dark=night;}
            }
            double target=Dark ? 1 : 0;
            if(!changed && Tone==target)return false;
            double progress=(now-started)/(Stopwatch.Frequency*.24);
            Tone=animate && progress<1 ? startTone+(target-startTone)*Smooth(progress) : target;
            first=false;
            int tone=(int)Math.Round(Tone*256);
            int tint=Mix(0xffffff,0,tone);
            int rayIndex=0,lastFieldRow=-2*columns;
            for(int y=0;y<height;y++)
            {
                int dest=y*width;
                if(centerWidth==0 || y<centerInset || y>=height-centerInset)
                {
                    DrawEdges(rayIndex,dest,width,tone,tint);
                    rayIndex+=width;
                    continue;
                }
                DrawEdges(rayIndex,dest,centerInset,tone,tint);
                rayIndex+=centerInset;
                var field=new Tap(0,(y+.5)/Tile-.5,columns);
                if(field.index!=lastFieldRow)
                {
                    if(field.index==lastFieldRow+columns)
                    {
                        var swap=flatTop;flatTop=flatBottom;flatBottom=swap;
                    }
                    else ExpandFieldRow(field.index,flatTop);
                    ExpandFieldRow(field.index+columns,flatBottom);
                    lastFieldRow=field.index;
                }
                int right=centerInset+centerWidth;
                for(int x=centerInset;x<right;x++)
                    output[dest+x]=unchecked((int)0xff000000)|Mix(Mix(flatTop[x],flatBottom[x],field.fy),tint,TintWeight);
                DrawEdges(rayIndex,dest+right,centerInset,tone,tint);
                rayIndex+=centerInset;
            }
            return true;
        }
        void ExpandFieldRow(int source,int[] line)
        {
            for(int x=centerInset;x<centerInset+centerWidth;x++)
            {
                var field=fieldX[x];
                int i=source+field.index;
                line[x]=Mix(tiles[i],tiles[i+1],field.fx);
            }
        }
        void DrawEdges(int rayIndex,int dest,int count,int tone,int tint)
        {
            for(int end=dest+count;dest<end;dest++)
            {
                Ray p=rays[rayIndex++];
                int rgb=Sample(tiles,columns,p.field);
                if(p.medium!=0)rgb=Mix(rgb,Sample(mid,columns,p.field),p.medium);
                if(p.clear!=0)
                {
                    int edge=(Component(sharp,stride,p.red,16)<<16)|(Component(sharp,stride,p.green,8)<<8)|Component(sharp,stride,p.blue,0);
                    rgb=Mix(rgb,edge,p.clear);
                }
                rgb=Mix(rgb,tint,TintWeight);
                if(p.occlusion!=0)rgb=Mix(rgb,0x39424b,p.occlusion);
                if(p.reflection!=0)rgb=Mix(rgb,0xf3f9ff,p.reflection*(512-tone)/512);
                // WPF clips the animated outline in view coordinates. Keep this texture full bleed.
                output[dest]=unchecked((int)0xff000000)|rgb;
            }
        }
    }
}
