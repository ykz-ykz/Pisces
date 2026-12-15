using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        bool rhinePresented;
        void StartRhineOptics()
        {
            if(rhinePresented || !WorkspaceMotion || !IsVisible)return;
            rhinePresented=true;
            var frame=rhineShell;
            // Wait until the caption and plate have final coordinates, including per-monitor scaling.
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate{
                if(frame!=rhineShell || !RhineActive || !IsVisible || !WorkspaceMotion || StudyFocusLayout)return;
                RhineScan(0);
            }));
        }

        void AnimateRhineDetails(int direction)
        {
            var active=Math.Max(0,Array.IndexOf(navigationOrder,navCurrent));
            var plaque=rhineTabs[active].Button;
            var marker=R<Border>("RailMarker");
            var accent=R<Canvas>("RailIndex");
            double top=rhineHead.ActualHeight;
            bool wide=marker.Visibility==Visibility.Visible && !Double.IsNaN(Canvas.GetTop(plaque));
            if(wide){
                PrintRail(rhineTabs[active],rhineCodes[active].Length);
                // glancing reflection across the black file, registered on its final bounds
                var glare=R<Grid>("RailGlint");
                Canvas.SetLeft(glare,Canvas.GetLeft(plaque));
                Canvas.SetTop(glare,top+Canvas.GetTop(railPlate));
                glare.RenderTransform=railPlate.RenderTransform;
                glare.Width=plaque.Width;glare.Height=plaque.Height;
                var lens=R<System.Windows.Shapes.Rectangle>("GlintLens");
                var travel=new TranslateTransform();
                lens.RenderTransform=travel;
                var glide=new DoubleAnimation(-lens.Width,plaque.Width,TimeSpan.FromMilliseconds(356)){
                    BeginTime=TimeSpan.FromMilliseconds(114),FillBehavior=FillBehavior.Stop,
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
                travel.BeginAnimation(TranslateTransform.XProperty,glide);
                RhineScope.Exposure(glare,0,0,116,0,215,.46,330,.28,461,0);
                Canvas.SetLeft(accent,Canvas.GetLeft(marker)+9);
                Canvas.SetTop(accent,top+Canvas.GetTop(marker)+5);
                accent.RenderTransform=marker.RenderTransform;
                RhineScope.Exposure(accent,0,0,139,0,168,.8,206,.04,260,.97,357,.18,550,0);
                RhineScope.Exposure(marker,0,.33,49,.95,97,.41,181,1);
                RhineScope.Exposure(R<Border>("RailDash"),0,.15,73,1,107,.23,167,1);
                for(int i=0;i<rhineTabs.Length;i++){
                    if(i==active)continue;
                    int t=31*Math.Abs(active-i);
                    RhineScope.Exposure(rhineTabs[i].Stop,0,.4,t,.2,t+42,1,t+84,.22,t+165,1);
                }
            }
            if(direction==0){
                ExposeRhinePlate(R<FrameworkElement>("LogoColumn"),16);
                var order=RhineOrder(rhineTabs.Length);
                for(int i=0;i<rhineTabs.Length;i++)ExposeRhinePlate(rhineTabs[i].Content,28+order[i]*33);
                ExposeRhinePlate(R<Grid>("RailSlides"),161);
                DriftSlides(1);
                ExposeRhinePlate(R<FrameworkElement>("HeadControls"),126);
            }
            var title=R<TextBlock>("PageTitle");
            var english=R<TextBlock>("PageCaption");
            // These labels are shared by every tab and stay visible during navigation.
            // Cancel the outgoing mask even when switching back within a few frames.
            SectionScan old;
            if(sectionScans.TryGetValue(title,out old))old.End();
            if(sectionScans.TryGetValue(english,out old))old.End();
            if(active==0)ExposeRhinePlate(title,18);
            ExposeRhinePlate(active==0?english:title,14,false,"cipher");
            if(currentPage==null)return;
            switch(currentPage.Name){
                case "UsagePanel": RevealRhineGroup(Part<ScrollViewer>("UsageOverview").Content as Panel,44);break;
                case "StudyPanel":
                    if(Part<Grid>("StudyDashboard").Visibility==Visibility.Visible)RevealRhineDashboard();
                    break;
                case "RecentPanel": RevealRhineGroup(Part<Panel>("RecentOverview"),32);break;
                case "SettingsPanel":
                    ExposeRhinePlate(Part<Grid>("SectionRail"),31);
                    RevealRhineGroup(Part<StackPanel>("Section"+settingsSection),60);
                    break;
                case "Reader": ExposeRhinePlate(Part<ScrollViewer>("Scroll"),83);break;
            }
        }
    }
}
