using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        readonly Random rhineRandom=new Random();
        // Sample once per presentation. Timing and drawing share this schedule, not a timer per control.
        int[] RhineOrder(int count)
        {
            var order=new int[count];
            for(int i=0;i<count;i++){
                int slot=rhineRandom.Next(i+1);
                order[i]=order[slot];
                order[slot]=i;
            }
            return order;
        }
        // The opacity brush never owns the content. Layout, keyboard selection, the
        // accessibility tree and the actual text stay live throughout a reveal.
        sealed class SectionScan : Adorner
        {
            readonly LensWindow window;
            readonly string mode;
            readonly int delayMs;
            readonly Brush mask;
            readonly Brush overlay;
            readonly TranslateTransform sweep;
            readonly bool vertical,reverse;
            AdornerLayer layer;
            static readonly Brush graphite=RhineArt.Ink("#BC20231D");
            static readonly Brush paper=RhineArt.Ink("#78F6F4EC");

            internal SectionScan(LensWindow owner,UIElement item,int delay,string effect) : base(item)
            {
                window=owner;
                IsHitTestVisible=false;
                ClipToBounds=true;
                delayMs=delay;
                mode=effect;
                if(mode=="matrix"){
                    mask=Matrix(owner.rhineRandom,item);
                    return;
                }
                vertical=mode=="down" || mode=="up";
                reverse=mode=="up" || mode=="left";
                var start=new Point(reverse && !vertical?1:0,reverse && vertical?1:0);
                var end=new Point(!reverse && !vertical?1:0,!reverse && vertical?1:0);
                sweep=new TranslateTransform();
                var gradient=new LinearGradientBrush{StartPoint=start,EndPoint=end,RelativeTransform=sweep};
                gradient.GradientStops.Add(new GradientStop(Colors.White,.39));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(235,255,255,255),.47));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb(47,255,255,255),.54));
                gradient.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(mode=="cipher"?0:18),255,255,255),.61));
                mask=gradient;
                if(mode=="cipher")overlay=Cipher(owner.rhineRandom);
            }

            // Cells in a phase are a single path. The number of clocks is independent
            // of the area printed, including on a maximised high-DPI window.
            static DrawingBrush BrushFor(DrawingGroup drawing)
            {
                return new DrawingBrush(drawing){
                    ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect(0,0,1,1),
                    Stretch=Stretch.Fill
                };
            }
            static void Pulse(DrawingGroup part,params double[] frames)
            {
                var timeline=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                for(int i=0;i<frames.Length;i+=2)
                    timeline.KeyFrames.Add(new LinearDoubleKeyFrame(frames[i+1],TimeSpan.FromMilliseconds(frames[i])));
                part.Opacity=frames[frames.Length-1];
                part.BeginAnimation(DrawingGroup.OpacityProperty,timeline);
            }
            static void Block(StreamGeometryContext g,double x,double y,double w,double h)
            {
                g.BeginFigure(new Point(x,y),true,true);
                g.LineTo(new Point(x+w,y),false,false);
                g.LineTo(new Point(x+w,y+h),false,false);
                g.LineTo(new Point(x,y+h),false,false);
            }
            DrawingBrush Matrix(Random random,UIElement item)
            {
                var drawing=new DrawingGroup();
                Size bounds=item.RenderSize;
                double step=random.Next(19,36);
                int cols=bounds.Width>1?Math.Max(4,Math.Min(24,(int)Math.Round(bounds.Width/step))):12;
                int rows=bounds.Height>1?Math.Max(2,Math.Min(10,(int)Math.Round(bounds.Height/step))):4;
                int phases=7;
                int[] order=window.RhineOrder(cols*rows);
                double dx=1d/cols,dy=1d/rows;
                for(int k=0;k<phases;k++){
                    var patch=new StreamGeometry{FillRule=FillRule.Nonzero};
                    using(var g=patch.Open()){
                        for(int n=k;n<order.Length;n+=phases){
                            int c=order[n];
                            Block(g,(c%cols)*dx,(c/cols)*dy,dx+.0008,dy+.002);
                        }
                    }
                    patch.Freeze();
                    var phase=new DrawingGroup();
                    phase.Children.Add(new GeometryDrawing(Brushes.White,null,patch));
                    drawing.Children.Add(phase);
                    int at=delayMs+10+k*24+random.Next(11);
                    // A single short low-contrast pre-flash only on scattered cells.
                    if(k%3==1)Pulse(phase,0,.055,at-32,.055,at,.49,at+31,.19,at+103,1);
                    else Pulse(phase,0,.075,at,.075,at+51,.83,at+115,1);
                }
                // Fill subpixel gaps before lifting the mask on fractional DPI.
                var settle=new DrawingGroup();
                settle.Children.Add(new GeometryDrawing(Brushes.White,null,new RectangleGeometry(new Rect(0,0,1,1))));
                Pulse(settle,0,0,delayMs+208,0,delayMs+284,1);
                drawing.Children.Insert(0,settle);
                return BrushFor(drawing);
            }

            // Tiny 5x7 printed blocks on the technical caption only. Never substitute
            // the string in a TextBlock, especially in the source and result editors.
            static readonly int[][] codes={
                new[]{31,31,31,31,31,31,31},new[]{21,10,21,10,21,10,21},
                new[]{10,10,31,10,31,10,10},new[]{14,17,19,21,25,17,14},
                new[]{1,1,2,4,8,16,16},new[]{31,1,2,4,8,16,31},
                new[]{17,17,10,4,10,17,17},new[]{12,20,4,4,4,4,31}};
            DrawingBrush Cipher(Random random)
            {
                var data=new DrawingGroup();
                int count=random.Next(10,14);
                for(int i=0;i<3;i++){
                    var pattern=new StreamGeometry();
                    using(var g=pattern.Open()){
                        for(int n=0;n<count;n++){
                            if(random.Next(7)==0)continue;
                            var cell=codes[random.Next(codes.Length)];
                            for(int y=0;y<7;y++)
                                for(int x=0;x<5;x++)
                                    if((cell[y] & (16>>x))!=0)
                                        Block(g,(n+x/7d)/count,.2+y*.083,1d/(7*count),.084);
                        }
                    }
                    pattern.Freeze();
                    var phase=new DrawingGroup();
                    phase.Children.Add(new GeometryDrawing(i==1?paper:graphite,null,pattern));
                    int at=delayMs+8+i*38;
                    Pulse(phase,0,0,at,0,at+12,.73,at+33,.58,at+50,0);
                    data.Children.Add(phase);
                }
                return BrushFor(data);
            }
            protected override void OnRender(DrawingContext dc)
            {
                if(overlay!=null)dc.DrawRectangle(overlay,null,new Rect(RenderSize));
            }
            internal void Begin()
            {
                window.sectionScans.Add(AdornedElement,this);
                AdornedElement.IsVisibleChanged+=VisibilityChange;
                if(sweep!=null){
                    var curve=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                    double sign=reverse?-1:1;
                    int start=delayMs+(mode=="cipher"?83:0);
                    curve.KeyFrames.Add(new LinearDoubleKeyFrame(-.64*sign,TimeSpan.Zero));
                    curve.KeyFrames.Add(new LinearDoubleKeyFrame(-.60*sign,TimeSpan.FromMilliseconds(start)));
                    curve.KeyFrames.Add(new SplineDoubleKeyFrame(.66*sign,TimeSpan.FromMilliseconds(start+(mode=="cipher"?173:269)),new KeySpline(.23,.60,.26,1)));
                    var axis=vertical?TranslateTransform.YProperty:TranslateTransform.XProperty;
                    sweep.SetValue(axis,.66*sign);
                    sweep.BeginAnimation(axis,curve);
                }
                var finish=new DoubleAnimation(1,1,TimeSpan.FromMilliseconds(delayMs+296)){FillBehavior=FillBehavior.Stop};
                finish.Completed+=delegate{End();};
                mask.BeginAnimation(Brush.OpacityProperty,finish);
                AdornedElement.OpacityMask=mask;
                if(overlay!=null){
                    layer=AdornerLayer.GetAdornerLayer(AdornedElement);
                    if(layer!=null)layer.Add(this);
                }
            }
            void VisibilityChange(object sender,DependencyPropertyChangedEventArgs e)
            {
                if(!(bool)e.NewValue)End();
            }
            internal void End()
            {
                SectionScan current;
                if(!window.sectionScans.TryGetValue(AdornedElement,out current) || current!=this)return;
                window.sectionScans.Remove(AdornedElement);
                AdornedElement.IsVisibleChanged-=VisibilityChange;
                if(AdornedElement.OpacityMask==mask)AdornedElement.ClearValue(OpacityMaskProperty);
                if(layer!=null)layer.Remove(this);
                mask.BeginAnimation(Brush.OpacityProperty,null);
            }
        }
        readonly Dictionary<UIElement,SectionScan> sectionScans=new Dictionary<UIElement,SectionScan>();
        void StopRhineSections()
        {
            foreach(var scan in new List<SectionScan>(sectionScans.Values))scan.End();
        }
        static readonly string[] shutterModes={"right","left","up","down"};
        void ExposeRhinePlate(UIElement item,int delay,bool down=false,string mode=null)
        {
            if(!RhineActive || !WorkspaceMotion || !IsVisible || WindowState==WindowState.Minimized ||
                item==null || item.Visibility!=Visibility.Visible || item.OpacityMask!=null ||
                item.ReadLocalValue(OpacityMaskProperty)!=DependencyProperty.UnsetValue || sectionScans.ContainsKey(item))return;
            if(mode==null){
                // Keep the micro-print and narrow fields legible. Full panels may also
                // develop one cell at a time, from a newly shuffled set of coordinates.
                bool matrix=!(item is TextBlock || item is ScrollViewer) && rhineRandom.Next(4)==0;
                mode=matrix?"matrix":shutterModes[rhineRandom.Next(down?2:0,4)];
            }
            new SectionScan(this,item,Math.Max(0,delay)+rhineRandom.Next(16),mode).Begin();
        }
        void RevealRhineGroup(Panel group,int delay)
        {
            if(group==null || !WorkspaceMotion || group.Visibility!=Visibility.Visible)return;
            var visible=new List<UIElement>();
            foreach(UIElement element in group.Children){
                if(element.Visibility==Visibility.Visible)visible.Add(element);
                if(visible.Count>=12)break;
            }
            var order=RhineOrder(visible.Count);
            int interval=Math.Min(57,202/Math.Max(1,visible.Count-1));
            int printed=visible.Count>=3?rhineRandom.Next(visible.Count):-1;
            for(int i=0;i<visible.Count;i++){
                var element=visible[i];
                string effect=i==printed && !(element is TextBlock || element is ScrollViewer)?"matrix":
                    shutterModes[rhineRandom.Next(4)];
                ExposeRhinePlate(element,delay+order[i]*interval,false,effect);
            }
        }
        void RevealRhineDashboard()
        {
            var dash=Part<ScrollViewer>("StudyDashScroll").Content as Panel;
            var modes=Part<Panel>("StudyModes");
            if(dash==null || sectionScans.ContainsKey(modes.Children[0]))return;
            var slots=RhineOrder(dash.Children.Count);
            for(int i=0;i<dash.Children.Count;i++){
                var row=dash.Children[i];
                if(row.Visibility!=Visibility.Visible)continue;
                int start=8+slots[i]*32;
                if(row==modes)RevealRhineGroup(modes,start);
                else if(row is ContentControl)ExposeRhinePlate(row,10,true);
                else if(row!=Part<Border>("StudyDetailsFrame"))ExposeRhinePlate(row,start);
            }
            RevealRhinePlan();
        }
        void WatchRhineSection(string name,Action show)
        {
            var section=Part<FrameworkElement>(name);
            DependencyPropertyChangedEventHandler hook=delegate(object sender,DependencyPropertyChangedEventArgs evt){
                // Visibility propagates top down. Descendants can still belong to the
                // previous page during this event. Coalesce before WPF's first render.
                if(!(bool)evt.NewValue)return;
                var attached=rhineShell;
                Dispatcher.BeginInvoke(DispatcherPriority.DataBind,new Action(delegate{
                    if(attached==rhineShell && section.IsVisible && RhineActive && WorkspaceMotion &&
                       WindowState!=WindowState.Minimized)show();
                }));
            };
            section.IsVisibleChanged+=hook;
            rhineRestore.Add(delegate{section.IsVisibleChanged-=hook;});
        }
        void WireRhineSections()
        {
            // Reserve the track even while hidden. Expanding details in an otherwise
            // short page must not recenter the title, plate or action buttons.
            foreach(string scroll in new[]{"StudyDashScroll","PracticeScroll","SettingsScroll"})
                RhineSet(Part<ScrollViewer>(scroll),ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Visible);
            WatchRhineSection("StudyDashboard",RevealRhineDashboard);
            WatchRhineSection("StudyDetailsFrame",RevealRhineRecords);
            WatchRhineSection("PracticeLayer",delegate{
                ExposeRhinePlate(Part<Border>("PracticeSettingsBox"),10,true);
                ExposeRhinePlate(Part<ListBox>("PracticeMode"),108);
            });
            foreach(string slot in new[]{"PracticeGroupSlot","PracticeQuizSlot","PracticeSpellSlot","PracticeCueSlot"}){
                WatchRhineSection(slot,delegate{ExposeRhinePlate(Part<DockPanel>(slot),rhineRandom.Next(51,184));});
            }
            foreach(string name in new[]{"AddWordBox","BatchImportBox"}){
                WatchRhineSection(name,delegate{
                    var entry=Part<Border>(name);
                    var fields=entry.Child as Panel;
                    if(fields!=null)RevealRhineGroup(fields,12);else ExposeRhinePlate(entry,10,true);
                });
            }
            foreach(string panel in new[]{"StudyBooks","StudyVocab","WordbookCatalogView","SavedPlansView","RecentDetail","UsageDrilldown"}){
                WatchRhineSection(panel,delegate{RevealRhineGroup(Part<Panel>(panel),44);});
            }
        }
        void RevealRhineItems(ItemsControl list)
        {
            if(!RhineActive || !WorkspaceMotion || !list.IsVisible)return;
            var source=list.ItemsSource;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(!RhineActive || list.ItemsSource!=source || !list.IsVisible)return;
                var order=RhineOrder(Math.Min(7,list.Items.Count));
                for(int i=0;i<order.Length;i++){
                    var row=list.ItemContainerGenerator.ContainerFromIndex(i) as UIElement;
                    if(row!=null)ExposeRhinePlate(row,32+order[i]*34);
                }
            }));
        }
        void RevealRhineRecords()
        {
            // Each bar has its own shutter. Avoid a second mask on their parent cards.
            var bars=Part<Panel>("StudyForecastBars");
            int[] order=RhineOrder(bars.Children.Count);
            int slot=0;
            foreach(StackPanel day in bars.Children){
                int delay=42+order[slot++]*31;
                var bar=(Border)day.Children[1];
                var size=new ScaleTransform();
                bar.RenderTransformOrigin=new Point(.5,1);
                bar.RenderTransform=size;
                var rise=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
                rise.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.Zero));
                rise.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(delay)));
                rise.KeyFrames.Add(new SplineDoubleKeyFrame(1,TimeSpan.FromMilliseconds(delay+245),new KeySpline(.21,.62,.17,1)));
                size.BeginAnimation(ScaleTransform.ScaleYProperty,rise);
                RhineScope.Exposure(day,0,0,delay,0,delay+96,1);
            }
            RevealRhineGroup(Part<Panel>("StudyCurveBars"),93);
            RevealRhineGroup(Part<Panel>("StudyWeekStrip"),145);
        }
    }
}
