using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Forms=System.Windows.Forms;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        enum Side { Right, Left, Below, Above }
        Side openingSide;
        Point? dockEdge;
        // The translation viewport is capped at 225 DIP, with room for pronunciation, actions and usage.
        const int PendingHeight=300;
        internal TranslationBubble OpenedFrom { get; set; }
        string placementDevice;
        Rectangle placementArea;

        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point,uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor,int type,out uint x,out uint y);

        internal Rectangle ScreenBounds
        {
            get { return host==null || host.IsDisposed || !IsVisible ? Rectangle.Empty : SurfacePixels(); }
        }
        internal Rectangle OccupiedBounds
        {
            get
            {
                var visible=ScreenBounds;
                if(visible.IsEmpty)return visible;
                var size=body.Target;
                // A second click can arrive while the preceding lookup still shows three dots.
                // Save its expansion space on that side without moving either window later.
                if(loadingDots.IsVisible)
                {
                    size.Width=body.MaxWidth;
                    size.Height=Math.Max(size.Height,PendingHeight);
                }
                else if(size==body.VisibleBounds.Size)return visible;
                return Rectangle.Union(visible,FaceBoundsAtSize(size));
            }
        }
        Rectangle FaceBoundsAtSize(System.Windows.Size size)
        {
            if(host==null || host.IsDisposed || host.CompositionTarget==null)return Rectangle.Empty;
            var scale=host.CompositionTarget.TransformToDevice;
            var area=Forms.Screen.FromPoint(manualOrigin ?? anchor).WorkingArea;
            var origin=PositionFor(WithMargin(size),area,scale);
            return new Rectangle(origin.X+(int)Math.Round(body.Margin.Left*scale.M11),
                origin.Y+(int)Math.Round(body.Margin.Top*scale.M22),
                (int)Math.Ceiling(size.Width*scale.M11),(int)Math.Ceiling(size.Height*scale.M22));
        }
        internal bool OpenedAt(Point point)
        {
            return !manualOrigin.HasValue && !dockEdge.HasValue && anchor==point;
        }
        void RememberScreen(Forms.Screen screen)
        {
            placementDevice=screen.DeviceName;
            placementArea=screen.WorkingArea;
        }
        // The transparent backing includes the shadow margins. If even a few
        // pixels fall outside the output, neither capture provider can supply
        // a complete crop. Refit only when the monitor would constrain it.
        static double FitWidth(double width,int pixels,double scale,double margin)
        {
            double available=Math.Floor((pixels-1)/Math.Max(.1,scale))-margin;
            return Math.Max(144,Math.Min(width-margin,available));
        }
        void FitToDisplay(Rectangle work,double sx,double sy,bool keepDock=false)
        {
            var m=body.Margin;
            var width=FitWidth(MaxWidth,work.Width,sx,m.Left+m.Right);
            if(keepDock && dockEdge.HasValue && !manualOrigin.HasValue)width=Math.Min(width,body.MaxWidth);
            if(body.MaxWidth!=width)body.MaxWidth=width;
            if(IsAtlas)atlasScene.Height=Math.Min(365,Math.Max(100,work.Height/sy-m.Top-m.Bottom-94));
        }
        void FitToDisplay(Point point,Rectangle work,out double sx,out double sy)
        {
            uint x,y;
            if(GetDpiForMonitor(MonitorFromPoint(point,2),0,out x,out y)!=0 || x==0 || y==0)x=y=96;
            sx=x/96.0;sy=y/96.0;
            FitToDisplay(work,sx,sy);
        }
        void FitToWindow()
        {
            if(host==null || host.IsDisposed || host.CompositionTarget==null)return;
            var scale=host.CompositionTarget.TransformToDevice;
            FitToDisplay(Forms.Screen.FromPoint(manualOrigin ?? anchor).WorkingArea,scale.M11,scale.M22,true);
        }
        internal void ReflowAfterDisplayChange(Rectangle[] occupied)
        {
            var parent=OpenedFrom==null || manualOrigin.HasValue ? Rectangle.Empty : OpenedFrom.ScreenBounds;
            var point=manualOrigin ?? anchor;
            var screen=parent.IsEmpty ? Array.Find(Forms.Screen.AllScreens,s=>s.DeviceName==placementDevice) : Forms.Screen.FromRectangle(parent);
            if(screen==null)screen=Forms.Screen.FromPoint(point);
            var area=screen.WorkingArea;
            if(screen.DeviceName==placementDevice && area==placementArea)return;
            if(parent.IsEmpty && !placementArea.IsEmpty)
            {
                point=new Point(area.X+(int)Math.Round((point.X-placementArea.X)*(double)area.Width/placementArea.Width),
                    area.Y+(int)Math.Round((point.Y-placementArea.Y)*(double)area.Height/placementArea.Height));
                point.X=Math.Max(area.Left,Math.Min(area.Right-1,point.X));
                point.Y=Math.Max(area.Top,Math.Min(area.Bottom-1,point.Y));
            }
            else if(!parent.IsEmpty)point=new Point(parent.Left+parent.Width/2,parent.Top+parent.Height/2);
            aboveAnchor=null;
            dockEdge=null;
            if(manualOrigin.HasValue){
                manualOrigin=point;RememberScreen(screen);
                double sx,sy;
                FitToDisplay(point,area,out sx,out sy);
            }
            else PlaceNear(point,parent,occupied);
            body.InvalidateArrange();
            UpdateLayout();
            Place();
            RefreshGlass();
        }
        internal Rectangle PlaceNear(Point point,Rectangle parent,Rectangle[] occupied)
        {
            anchor=point;
            RememberScreen(Forms.Screen.FromPoint(point));
            var area=placementArea;
            double sx,sy;
            FitToDisplay(point,area,out sx,out sy);
            if(parent.IsEmpty && occupied.Length==0)return Rectangle.Empty;
            int gap=(int)Math.Round(10*sx);
            if(parent.IsEmpty)
            {
                var size=new Size((int)Math.Ceiling(180*sx),(int)Math.Ceiling(82*sy));
                var proposed=new Rectangle(ClampToArea(point,area,size.Width,size.Height),size);
                foreach(var other in occupied)
                    if(other.IntersectsWith(proposed))parent=other;
                if(parent.IsEmpty)return Rectangle.Empty;
            }

            // Find actual free stretches in this row, including space beyond siblings.
            // All coordinates here describe visible glass, never the transparent backing.
            var row=new List<Rectangle>();
            foreach(var other in occupied)
                if(area.IntersectsWith(other) && other.Top<parent.Bottom && other.Bottom>parent.Top)row.Add(other);
            if(!row.Contains(parent))row.Add(parent);
            row.Sort((a,b)=>a.Left.CompareTo(b.Left));
            int left=area.Left+(int)Math.Ceiling(body.Margin.Left*sx);
            int right=area.Right-(int)Math.Ceiling(body.Margin.Right*sx);
            int ideal=(int)Math.Ceiling(body.MaxWidth*sx), minimum=(int)Math.Ceiling((IsAtlas?Math.Min(312,body.MaxWidth):160)*sx);
            int bestDistance=int.MaxValue,bestWidth=0,edge=0;
            for(int i=0;i<=row.Count;i++)
            {
                int end=i==row.Count ? right : Math.Min(right,row[i].Left-gap);
                int width=Math.Min(ideal,end-left);
                if(width>=minimum && (left>=parent.Right || end<=parent.Left))
                {
                    bool toRight=left>=parent.Right;
                    int distance=toRight ? left-parent.Right : parent.Left-end;
                    if(distance<bestDistance || (distance==bestDistance && (width>bestWidth || (width==bestWidth && toRight))))
                    {
                        bestDistance=distance;bestWidth=width;
                        edge=toRight ? left : end;
                        openingSide=toRight ? Side.Right : Side.Left;
                    }
                }
                if(i<row.Count)left=Math.Max(left,row[i].Right+gap);
            }
            if(bestWidth>0)
            {
                dockEdge=new Point(edge,parent.Top);
                body.MaxWidth=Math.Min(body.MaxWidth,bestWidth/sx);
                return parent;
            }
            PlaceInNextRow(parent,occupied,area,sx,sy,minimum,ideal,gap);
            return parent;
        }
        void PlaceInNextRow(Rectangle parent,Rectangle[] occupied,Rectangle area,double sx,double sy,int minimum,int ideal,int gap)
        {
            var usable=Rectangle.FromLTRB(area.Left+(int)Math.Ceiling(body.Margin.Left*sx),area.Top+(int)Math.Ceiling(body.Margin.Top*sy),
                area.Right-(int)Math.Ceiling(body.Margin.Right*sx),area.Bottom-(int)Math.Ceiling(body.Margin.Bottom*sy));
            int height=Math.Min(usable.Height,(int)Math.Ceiling((IsAtlas?atlasScene.Height+90:PendingHeight)*sy));
            int yGap=(int)Math.Round(10*sy);
            var tops=new SortedSet<int> { usable.Top,usable.Bottom-height,parent.Bottom+yGap,parent.Top-yGap-height };
            var cards=new List<Rectangle>();
            foreach(var card in occupied)
            {
                if(!usable.IntersectsWith(card))continue;
                cards.Add(card);
                tops.Add(card.Top);tops.Add(card.Bottom+yGap);tops.Add(card.Top-yGap-height);
            }
            cards.Sort((a,b)=>a.Left.CompareTo(b.Left));
            int best=int.MaxValue;
            foreach(int top in tops)
            {
                if(top<usable.Top || top+height>usable.Bottom)continue;
                int left=usable.Left;
                for(int i=0;i<=cards.Count;i++)
                {
                    if(i<cards.Count && (cards[i].Bottom+yGap<=top || cards[i].Top-yGap>=top+height))continue;
                    int end=i==cards.Count ? usable.Right : Math.Min(usable.Right,cards[i].Left-gap);
                    int width=Math.Min(ideal,end-left);
                    if(width>=minimum)
                    {
                        int x=Math.Max(left,Math.Min(parent.Left,end-width));
                        bool above=top+height<=parent.Top;
                        int distance=above ? parent.Top-(top+height) : Math.Abs(top-parent.Bottom);
                        int score=distance+Math.Abs(x-parent.Left)+(ideal-width)/2;
                        if(score<best)
                        {
                            best=score;openingSide=above ? Side.Above : Side.Below;
                            dockEdge=new Point(x,above ? top+height : top);
                            body.MaxWidth=width/sx;
                        }
                    }
                    if(i<cards.Count)left=Math.Max(left,cards[i].Right+gap);
                }
            }
            if(best!=int.MaxValue)return;
            // When all candidate rectangles are occupied, keep the new card within reach of its source.
            bool below=usable.Bottom-parent.Bottom>=parent.Top-usable.Top;
            openingSide=below ? Side.Below : Side.Above;
            dockEdge=new Point(parent.Left,below ? parent.Bottom+yGap : parent.Top-yGap);
        }
        Point DockedOrigin(int width,int height,Matrix scale)
        {
            var edge=dockEdge.Value;
            int x=openingSide==Side.Left
                ? edge.X-width+(int)Math.Round(body.Margin.Right*scale.M11)
                : edge.X-(int)Math.Round(body.Margin.Left*scale.M11);
            int y=openingSide==Side.Above
                ? edge.Y-height+(int)Math.Round(body.Margin.Bottom*scale.M22)
                : edge.Y-(int)Math.Round(body.Margin.Top*scale.M22);
            return new Point(x,y);
        }
    }
}
