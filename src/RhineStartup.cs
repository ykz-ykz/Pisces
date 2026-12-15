using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        RhineBoot boot;
        bool desktopPresented,bootPreview;
        bool BootCoveringDesk {get{return boot!=null && !boot.Opening;}}

        // A tray resident may already have an HWND and a populated workspace.
        // First presentation belongs to the desktop, not to either allocation.
        void PrepareDesktopIntro()
        {
            if(desktopPresented || IsVisible)return;
            desktopPresented=true;
            BeginBoot(false);
        }
        void BeginBoot(bool replay)
        {
            if(boot!=null || !RhineActive || !WorkspaceMotion || WindowState==WindowState.Minimized)return;
            bootPreview=replay;
            UiSound.Prepare();
            boot=new RhineBoot((ImageSource)rhineShell.Resources["Symbol"],VisualTreeHelper.GetDpi(this).PixelsPerDip);
            Grid.SetColumnSpan(boot,2);
            Grid.SetRowSpan(boot,2);
            // Keep the actual window controls available above the film.
            var controls=(UIElement)Part<Button>("HideDesktop").Parent;
            Panel.SetZIndex(controls,21);
            Panel.SetZIndex(boot,20);
            view.Children.Add(boot);
            boot.OpenDesk+=OpenBootDesk;
            boot.Finished+=CloseBoot;
            boot.PreviewMouseDown+=SkipBoot;
            PreviewKeyDown+=BootKey;
            StateChanged+=BootVisibility;
            IsVisibleChanged+=BootVisible;
            SystemParameters.StaticPropertyChanged+=BootSystemChange;
            if(replay){
                var intro=new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(138)){
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},
                    FillBehavior=FillBehavior.Stop};
                boot.BeginAnimation(OpacityProperty,intro);
                boot.Play();
            }
            else{
                // Match the native background before WPF sends its first frame.
                SetCurrentValue(BackgroundProperty,RhineArt.Ink("#ECE9E4"));
                boot.Loaded+=BootReady;
            }
        }

        void BootReady(object sender,RoutedEventArgs e)
        {
            if(sender!=boot)return;
            boot.Loaded-=BootReady;
            if(!WorkspaceMotion || !IsVisible || WindowState==WindowState.Minimized){CloseBoot();return;}
            boot.Play();
        }
        void BootVisibility(object sender,EventArgs e){if(WindowState==WindowState.Minimized)CloseBoot();}
        void BootVisible(object sender,DependencyPropertyChangedEventArgs e){if(!(bool)e.NewValue)CloseBoot();}
        void BootSystemChange(object sender,PropertyChangedEventArgs e)
        {
            if(!WorkspaceMotion)CloseBoot();
        }
        void SkipBoot(object sender,MouseButtonEventArgs e){e.Handled=true;CloseBoot();}
        void BootKey(object sender,KeyEventArgs e)
        {
            CloseBoot();
            if(e.Key==Key.Escape)e.Handled=true;
        }
        void OpenBootDesk()
        {
            if(!RhineActive || !IsVisible || !WorkspaceMotion){CloseBoot();return;}
            // Start the real instruments underneath the parting glass. Nothing
            // about the size, position or focus of the live workspace is changed.
            rhinePresented=true;
            RhineScan(0);
            if(!bootPreview && navCurrent=="NavHome")RunDeskMotion(true,true);
        }
        void CloseBoot()
        {
            if(boot==null)return;
            UiSound.StopBoot();
            var retiring=boot;
            boot=null;
            if(!bootPreview){
                ClearValue(BackgroundProperty);
                PrepareNavigationTemplates();
            }
            bootPreview=false;
            retiring.Loaded-=BootReady;
            StateChanged-=BootVisibility;
            IsVisibleChanged-=BootVisible;
            SystemParameters.StaticPropertyChanged-=BootSystemChange;
            PreviewKeyDown-=BootKey;
            retiring.PreviewMouseDown-=SkipBoot;
            retiring.OpenDesk-=OpenBootDesk;
            retiring.Finished-=CloseBoot;
            retiring.Stop();
            view.Children.Remove(retiring);
            ((UIElement)Part<Button>("HideDesktop").Parent).ClearValue(Panel.ZIndexProperty);
        }

        // Measure the landing controls inside their still-collapsed pages. No
        // navigation, data reads or invisible motion. Yield between templates so
        // input and rendering always take precedence. Never run in tray standby.
        async void PrepareNavigationTemplates()
        {
            var shell=rhineShell;
            foreach(var name in new[]{"StudyDashboard","RecentOverview","UsageOverview","SectionRail","SettingsScroll"}){
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if(quitting || !IsVisible || WindowState==WindowState.Minimized ||
                   !RhineActive || shell!=rhineShell || StudyFocusLayout)return;
                var target=Part<FrameworkElement>(name);
                if(!target.IsVisible && !target.IsMeasureValid){
                    var size=Part<Grid>("Workspace").RenderSize;
                    target.Measure(size);
                    if(name=="StudyDashboard")target.Arrange(new Rect(size));
                }
            }
        }
    }

    // A single vector plate, driven by WPF's presentation clock. No timer, media,
    // separate splash HWND or screen copy. The whole drawing dies with the plate.
    internal sealed partial class RhineBoot : FrameworkElement
    {
        // Start the rail lettering under opaque glass. Starting it after the
        // leading edge is exposed makes the completed label blink off and reprint.
        const double OpenAt=1980, SweepAt=2020, FinishAt=2650;
        internal event Action OpenDesk,Finished;
        internal bool Opening {get;private set;}
        static readonly DependencyProperty TimeProperty=DependencyProperty.Register("Time",typeof(double),typeof(RhineBoot),
            new FrameworkPropertyMetadata(0d,FrameworkPropertyMetadataOptions.AffectsRender,TimeChanged));
        static void TimeChanged(DependencyObject d,DependencyPropertyChangedEventArgs e)
        {
            var film=(RhineBoot)d;
            if(film.Opening || (double)e.NewValue<OpenAt)return;
            film.Opening=true;
            // Do not start clocks on the desk inside a nested animation invalidation.
            film.Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(delegate{
                if(film.OpenDesk!=null)film.OpenDesk();
            }));
        }
        internal void Play()
        {
            var action=new DoubleAnimation(0,FinishAt,TimeSpan.FromMilliseconds(FinishAt));
            Timeline.SetDesiredFrameRate(action,60);
            action.Completed+=delegate{if(Finished!=null)Finished();};
            BeginAnimation(TimeProperty,action);
            UiSound.Intro();
        }
        internal void Stop()
        {
            BeginAnimation(TimeProperty,null);
            BeginAnimation(OpacityProperty,null);
        }
        protected override HitTestResult HitTestCore(PointHitTestParameters test)
        {
            if(ClearAt(test.HitPoint))return null;
            return new PointHitTestResult(this,test.HitPoint);
        }
    }
}
