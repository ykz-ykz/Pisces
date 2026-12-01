using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Pisces
{
    internal static class ScreenChrome
    {
        internal static readonly Color Ink=Color.FromArgb(48,40,66), Paper=Color.FromArgb(250,249,253),
            Muted=Color.FromArgb(94,84,113), Accent=Color.FromArgb(92,69,139), Light=Color.FromArgb(223,209,255);

        internal static GraphicsPath Round(Rectangle bounds,int radius)
        {
            int d=Math.Min(2*radius,Math.Min(bounds.Width,bounds.Height));
            var path=new GraphicsPath();
            if(d<2){path.AddRectangle(bounds);return path;}
            path.AddArc(bounds.X,bounds.Y,d,d,180,90);
            path.AddArc(bounds.Right-d,bounds.Y,d,d,270,90);
            path.AddArc(bounds.Right-d,bounds.Bottom-d,d,d,0,90);
            path.AddArc(bounds.X,bounds.Bottom-d,d,d,90,90);
            path.CloseFigure();return path;
        }
        internal static void Frame(Graphics g,Rectangle bounds,float scale,bool dimensions)
        {
            if(bounds.Width<2 || bounds.Height<2)return;
            var r=new Rectangle(bounds.X,bounds.Y,bounds.Width-1,bounds.Height-1);
            var state=g.Save();
            using(var edge=new Pen(Color.FromArgb(210,43,33,64),Math.Max(2,scale*3)))
            using(var fine=new Pen(Light,Math.Max(1,scale)))
            using(var corner=new Pen(Color.White,Math.Max(2,scale*2))){
                g.DrawRectangle(edge,r);g.DrawRectangle(fine,r);
                int arm=Math.Min((int)(9*scale),Math.Min(r.Width,r.Height)/2);
                foreach(int dx in new[]{-1,1})foreach(int dy in new[]{-1,1}){
                    int x=dx==1?r.Left:r.Right,y=dy==1?r.Top:r.Bottom;
                    g.DrawLines(corner,new[]{new Point(x+dx*arm,y),new Point(x,y),new Point(x,y+dy*arm)});
                }
            }
            if(dimensions){
                string text=bounds.Width+" × "+bounds.Height+" px";
                using(var font=new Font("Segoe UI",12*scale,GraphicsUnit.Pixel)){
                    var size=TextRenderer.MeasureText(g,text,font,Size.Empty,TextFormatFlags.NoPadding);
                    int pad=(int)(6*scale);
                    var badge=new Rectangle(r.Left+pad,r.Top+pad,size.Width+pad*2,size.Height+pad);
                    if(r.Contains(badge)){
                        using(var path=Round(badge,pad))using(var brush=new SolidBrush(Ink))g.FillPath(brush,path);
                        TextRenderer.DrawText(g,text,font,badge,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding);
                    }
                }
            }
            g.Restore(state);
        }
        internal static void PickerGuide(Graphics g,Rectangle monitor,float scale)
        {
            const string text="单击整屏     ·     拖动框选     ·     Esc 退出";
            using(var font=new Font("Microsoft YaHei UI",13*scale,GraphicsUnit.Pixel)){
                var size=TextRenderer.MeasureText(g,text,font);
                int pad=(int)(12*scale);
                int w=Math.Min(monitor.Width,size.Width+2*pad);
                var pill=new Rectangle(monitor.X+(monitor.Width-w)/2,monitor.Top+pad,w,size.Height+pad);
                using(var path=Round(pill,pill.Height/2))
                using(var brush=new SolidBrush(Color.FromArgb(241,Ink)))
                using(var line=new Pen(Color.FromArgb(145,Light))){
                    g.FillPath(brush,path);g.DrawPath(line,path);
                }
                TextRenderer.DrawText(g,text,font,pill,Color.White,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPrefix);
            }
        }
    }
}
