using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        readonly DispatcherTimer viewerWatch=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(4)};
        bool scanningViewers, suspendedDesktop;
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int size);

        internal static void ApplyWindowFrame(Window window)
        {
            WindowChrome.SetWindowChrome(window,new WindowChrome {
                CaptionHeight=39, ResizeBorderThickness=new Thickness(5),
                // A zero glass margin makes WPF install a rectangular HWND region,
                // which disables compositor-managed corners on Windows 11.
                GlassFrameThickness=new Thickness(1), CornerRadius=new CornerRadius(10),
                UseAeroCaptionButtons=false
            });
            window.SourceInitialized+=delegate {
                // Unsupported systems return E_INVALIDARG and retain the native frame.
                int round=2;
                DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle,33,ref round,4);
            };
        }
        void InitializeDesktopShell()
        {
            ApplyWindowFrame(this);
            viewerWatch.Tick+=delegate {ScanViewers();};
            SizeChanged+=delegate {FitMaximizedClient();};
            LocationChanged+=delegate {FitMaximizedClient();};
            StateChanged+=delegate {
                if(view==null)return;
                SyncCaption();
                FitMaximizedClient();
                if(WindowState==WindowState.Minimized){
                    suspendedDesktop=true;
                    usageClock.Stop();
                    usageChanges.Stop();
                }else if(suspendedDesktop){
                    suspendedDesktop=false;
                    if(UsageOpen){usageClock.Start();RefreshUsageHistory();}
                    else if(Part<Grid>("Home").IsVisible)RefreshWorkbenchHistory();
                }
            };
        }
        // The maximized resize border extends past the monitor. Measure the host,
        // never the inset child, so repeated DPI and location changes cannot accumulate.
        void FitMaximizedClient()
        {
            if(view==null || host==null || !IsVisible || WindowState==WindowState.Minimized)return;
            FitWindowFrame(this,view,host);
        }
        internal static void FitWindowFrame(Window window,FrameworkElement view,System.Windows.Interop.HwndSource host)
        {
            Thickness inset=new Thickness();
            if(window.WindowState==WindowState.Maximized && window.ActualWidth>0 && window.ActualHeight>0)
            {
                var bounds=System.Windows.Forms.Screen.FromHandle(host.Handle).WorkingArea;
                var origin=window.PointToScreen(new Point());
                var end=window.PointToScreen(new Point(window.ActualWidth,window.ActualHeight));
                var scale=host.CompositionTarget.TransformFromDevice;
                inset=new Thickness(Math.Max(0,bounds.Left-origin.X)*scale.M11,
                    Math.Max(0,bounds.Top-origin.Y)*scale.M22,
                    Math.Max(0,end.X-bounds.Right)*scale.M11,
                    Math.Max(0,end.Y-bounds.Bottom)*scale.M22);
            }
            if(view.Margin!=inset)view.Margin=inset;
        }
        void WireDesktopShell()
        {
            Click("MinimizeDesktop",()=>SystemCommands.MinimizeWindow(this));
            Click("MaximizeDesktop",delegate {
                if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);
                else SystemCommands.MaximizeWindow(this);
            });
            Click("HideDesktop",Close);
            SyncCaption();
        }
        void SyncCaption()
        {
            var button=Part<Button>("MaximizeDesktop");
            bool full=WindowState==WindowState.Maximized;
            Part<FrameworkElement>("CaptionSquare").Visibility=full?Visibility.Collapsed:Visibility.Visible;
            Part<FrameworkElement>("CaptionRestore").Visibility=full?Visibility.Visible:Visibility.Collapsed;
            button.ToolTip=full?"向下还原":"最大化";
            AutomationProperties.SetName(button,(string)button.ToolTip);
        }
        void SyncViewerWatch()
        {
            if(quitting || bubbleOrder.Count==0 || !GlassQuality.NeedsViewerWatch){viewerWatch.Stop();return;}
            if(viewerWatch.IsEnabled)return;
            viewerWatch.Start();
            ScanViewers();
        }
        async void ScanViewers()
        {
            if(scanningViewers || !viewerWatch.IsEnabled)return;
            scanningViewers=true;
            try{
                if(await Task.Run(()=>GlassQuality.RefreshViewers()) && !quitting)
                    BackdropSampler.RefreshDuplicationExclusion();
            }finally{scanningViewers=false;}
        }

        VocabViewportList vocabViewport;
        void InitializeVocabViewport()
        {
            vocabViewport=new VocabViewportList(this);
            Part<Border>("VocabViewport").Child=vocabViewport;
            WireListScroll(vocabViewport);
        }
        void ToggleVocabEditor(string key)
        {
            var previous=expandedVocabKey;
            expandedVocabKey=previous==key?null:key;
            vocabViewport.RefreshEditors(previous,expandedVocabKey);
        }
        sealed class VocabViewportList : ListBox
        {
            readonly LensWindow owner;
            internal long Timestamp;
            readonly System.Collections.Generic.Dictionary<string,ListBoxItem> realized=new System.Collections.Generic.Dictionary<string,ListBoxItem>();
            internal VocabViewportList(LensWindow window)
            {
                owner=window;
                BorderThickness=new Thickness(0);
                Background=Brushes.Transparent;
                ScrollViewer.SetHorizontalScrollBarVisibility(this,ScrollBarVisibility.Disabled);
                ScrollViewer.SetCanContentScroll(this,true);
                VirtualizingPanel.SetIsVirtualizing(this,true);
                VirtualizingPanel.SetScrollUnit(this,ScrollUnit.Pixel);
                VirtualizingPanel.SetVirtualizationMode(this,VirtualizationMode.Recycling);
                AutomationProperties.SetName(this,"生词本");
            }
            protected override void PrepareContainerForItemOverride(DependencyObject element,object item)
            {
                base.PrepareContainerForItemOverride(element,item);
                var row=(ListBoxItem)element;
                row.Padding=new Thickness(5,0,5,0);
                row.Focusable=false;
                var entry=(VocabEntry)item;
                realized[entry.Key]=row;
                DrawRow(row,entry);
            }
            void DrawRow(ListBoxItem row,VocabEntry entry)
            {
                // Keep only the open editor alive when it scrolls out of view.
                VirtualizingPanel.SetIsContainerVirtualizable(row,entry.Key!=owner.expandedVocabKey);
                row.Content=owner.BuildVocabRow(entry,Timestamp,true);
            }
            internal void RefreshEditors(string previous,string current)
            {
                foreach(var key in new[]{previous,current}){
                    ListBoxItem row;
                    if(key!=null && realized.TryGetValue(key,out row)){
                        var entry=ItemContainerGenerator.ItemFromContainer(row) as VocabEntry;
                        if(entry!=null)DrawRow(row,entry);
                    }
                }
            }
            protected override void ClearContainerForItemOverride(DependencyObject element,object item)
            {
                var row=(ListBoxItem)element;
                realized.Remove(((VocabEntry)item).Key);
                row.Content=null;
                base.ClearContainerForItemOverride(element,item);
            }
        }
    }
}
