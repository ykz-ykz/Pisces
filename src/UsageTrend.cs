using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pisces
{
    internal sealed class UsageTrend : Canvas
    {
        static readonly Brush DefaultInk=Frozen(Color.FromRgb(40,95,80));
        static readonly Brush DefaultMuted=Frozen(Color.FromRgb(80,99,92));
        static readonly Brush DefaultRule=Frozen(Color.FromRgb(215,231,222));
        bool rhine;
        Brush Ink,Rule,Muted;
        internal void SetPalette(bool useRhine)
        {
            rhine=useRhine;
            Ink=rhine?RhineArt.Ink("#151812"):DefaultInk;
            Rule=rhine?RhineArt.Ink("#D7D6CF"):DefaultRule;
            Muted=rhine?RhineArt.Ink("#52534F"):DefaultMuted;
            if(data!=null)Draw(false);
        }
        // Shared brushes never change; frozen ones skip change tracking.
        static Brush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}
        readonly TextBlock readout;
        UsagePeriod data;
        bool tokens;
        int selected=-1;
        const double LeftEdge=42,TopEdge=8;
        double right,bottom,ceiling;
        Line cursor;
        Ellipse marker;
        string summary;

        internal UsageTrend(TextBlock readout)
        {
            this.readout=readout;SetPalette(false);
            Background=Brushes.Transparent;Focusable=true;ClipToBounds=true;
            AutomationProperties.SetName(this,"时间趋势，用左右方向键逐点查看");
            SizeChanged+=delegate {Draw(false);};
            MouseMove+=delegate(object sender,MouseEventArgs e) {
                if(data==null || data.Rows.Length==0 || right<=LeftEdge)return;
                double ratio=(e.GetPosition(this).X-LeftEdge)/(right-LeftEdge);
                int index=Math.Max(0,(int)Math.Round(ratio*(data.Buckets.Length-1)));
                Select(index<=data.Last?index:-1);
            };
            MouseLeftButtonDown+=delegate {Focus();};
            MouseLeave+=delegate {if(!IsKeyboardFocused)Select(-1);};
            GotKeyboardFocus+=delegate {if(data!=null && selected<0)Select(data.Last);};
            LostKeyboardFocus+=delegate {if(!IsMouseOver)Select(-1);};
            KeyDown+=delegate(object sender,KeyEventArgs e) {
                if(data==null || data.Rows.Length==0 || (e.Key!=Key.Left && e.Key!=Key.Right && e.Key!=Key.Home && e.Key!=Key.End))return;
                Select(e.Key==Key.Home?0:e.Key==Key.End?data.Last:Math.Max(0,Math.Min(data.Last,selected+(e.Key==Key.Left?-1:1))));
                e.Handled=true;
            };
        }
        internal void Display(UsagePeriod period,bool showTokens,bool animate)
        {
            if(data==null || data.Key!=period.Key || selected>period.Last)selected=-1;
            data=period;tokens=showTokens;Draw(animate);
        }
        internal void Clear(){data=null;selected=-1;cursor=null;marker=null;Children.Clear();readout.Text="";}
        double X(int i){return LeftEdge+(right-LeftEdge)*i/(data.Buckets.Length-1);}
        double Y(double value){return bottom-(bottom-TopEdge)*value/ceiling;}
        static string Tick(double value)
        {
            if(value>=100000000)return (value/100000000).ToString("0.#")+"亿";
            if(value>=10000)return (value/10000).ToString("0.#")+"万";
            return value.ToString("0");
        }
        void Label(string text,double x,double y,double align)
        {
            var label=new TextBlock {Text=text,Foreground=Muted,FontSize=11,IsHitTestVisible=false};
            label.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            SetLeft(label,Math.Max(0,Math.Min(ActualWidth-label.DesiredSize.Width,x-align*label.DesiredSize.Width)));
            SetTop(label,y);Children.Add(label);
        }
        void Draw(bool animate)
        {
            Children.Clear();marker=null;cursor=null;
            if(data==null || ActualWidth<75 || ActualHeight<55)return;
            right=ActualWidth-9;bottom=ActualHeight-22;
            var values=data.Buckets.Take(data.Last+1).Select(b=>b.Value(tokens)).ToArray();
            double peak=values.Max()??0;
            double power=Math.Pow(10,Math.Floor(Math.Log10(Math.Max(2,peak))));
            double multiple=Math.Max(2,peak)/power;
            ceiling=(multiple<=1?1:multiple<=2?2:multiple<=4?4:multiple<=6?6:10)*power;
            for(int i=0;i<3;i++){
                double value=ceiling*i/2,y=Y(value);
                Children.Add(new Line {X1=LeftEdge,Y1=y,X2=right,Y2=y,Stroke=Rule,StrokeThickness=1});
                Label(Tick(value),LeftEdge-7,y-7,1);
            }
            int ticks=ActualWidth<340?3:5;
            for(int i=0;i<ticks;i++){
                int last=data.Buckets.Length-1;
                int index=i==ticks-1?last:data.Hourly?24*i/(ticks-1):(int)Math.Round(i*last/(double)(ticks-1));
                Label(data.Hourly?index.ToString("00")+":00":(index+1)+"日",X(index),bottom+4,.5);
            }
            if(data.Rows.Length==0){
                summary="此时段暂无请求";Select(-1);return;
            }
            var plot=new Canvas {IsHitTestVisible=false};
            Children.Add(plot);
            for(int start=0;start<values.Length;){
                if(!values[start].HasValue){start++;continue;}
                var points=new PointCollection();
                int end=start;
                while(end<values.Length && values[end].HasValue){
                    points.Add(new Point(X(end),Y(values[end].Value)));end++;
                }
                var area=new PointCollection(points);
                area.Add(new Point(X(end-1),bottom));area.Add(new Point(X(start),bottom));
                plot.Children.Add(new Polygon {Points=area,Fill=rhine?RhineArt.Wash("#58CADF54","#04BCE133",90):new LinearGradientBrush(Color.FromArgb(53,80,149,129),Color.FromArgb(5,80,149,129),90)});
                plot.Children.Add(new Polyline {Points=points,Stroke=Ink,StrokeThickness=2.4,StrokeLineJoin=PenLineJoin.Round});
                var last=points[points.Count-1];
                var dot=new Ellipse {Width=6,Height=6,Fill=rhine?RhineArt.Ink("#ED7E18"):Ink};SetLeft(dot,last.X-3);SetTop(dot,last.Y-3);plot.Children.Add(dot);
                start=end;
            }
            if(animate && LensWindow.WorkspaceMotion){
                var full=new Rect(0,0,ActualWidth,ActualHeight);
                var clip=new RectangleGeometry(full);plot.Clip=clip;
                clip.BeginAnimation(RectangleGeometry.RectProperty,new RectAnimation(new Rect(0,0,LeftEdge,ActualHeight),full,TimeSpan.FromMilliseconds(320))
                    {EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop});
            }
            cursor=new Line {Y1=TopEdge,Y2=bottom,Stroke=Muted,StrokeDashArray=new DoubleCollection {2,3},IsHitTestVisible=false};
            marker=new Ellipse {Width=8,Height=8,Fill=Brushes.White,Stroke=Ink,StrokeThickness=2,IsHitTestVisible=false};
            Children.Add(cursor);Children.Add(marker);
            int peakIndex=Array.FindIndex(values,v=>v.HasValue && v.Value==peak);
            summary=tokens && data.Total.Missing==data.Total.Requests?"此时段的请求均未返回 Token 总量":
                peakIndex<0?"": "峰值   "+data.Label(peakIndex)+"   ·   "+peak.ToString("N0")+(tokens?" token":" 次请求");
            Select(selected);
        }
        void Select(int index)
        {
            selected=index;
            string detail=index>=0 && data!=null && data.Rows.Length>0?data.Detail(index):summary;
            readout.Text=detail;
            AutomationProperties.SetHelpText(this,detail??"");
            if(cursor==null)return;
            cursor.Visibility=marker.Visibility=index<0?Visibility.Hidden:Visibility.Visible;
            if(index<0)return;
            cursor.X1=cursor.X2=X(index);
            var value=data.Buckets[index].Value(tokens);
            if(!value.HasValue){marker.Visibility=Visibility.Hidden;return;}
            SetLeft(marker,X(index)-4);SetTop(marker,Y(value.Value)-4);
        }
    }
}
