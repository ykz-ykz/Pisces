using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Pisces
{
    internal sealed partial class TranslationBubble : Window
    {
        static readonly ControlTemplate scrollTemplate = LoadScrollTemplate();
        static ControlTemplate LoadScrollTemplate()
        {
            using(var stream=typeof(TranslationBubble).Assembly.GetManifestResourceStream("Pisces.GlassScroll.xaml"))
                return (ControlTemplate)System.Windows.Markup.XamlReader.Load(stream);
        }
        Drawing.Point anchor;
        bool? aboveAnchor;
        Drawing.Point pressPoint, pressOrigin;
        Drawing.Point? mouseDownPoint,mouseUpPoint,pendingDragPoint;
        int mouseDownTime,mouseUpTime;
        Drawing.Point? manualOrigin;
        Drawing.Rectangle dragMonitor, dragArea;
        bool pressed, dragging, dragFrames, openReaderOnRelease, previousTap;
        long lastDragMove,lastDragPaint,packetInterval=Stopwatch.Frequency/60;
        // dmSize and dmDisplayFrequency in DEVMODEW. A monitor can run at a
        // different refresh rate from the WPF primary render clock.
        [StructLayout(LayoutKind.Explicit,Size=220)]
        struct DisplayMode
        {
            [FieldOffset(68)] internal ushort Size;
            [FieldOffset(184)] internal uint Hz;
        }
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern bool EnumDisplaySettings(string name,int num,ref DisplayMode mode);
        static long PacketInterval(Forms.Screen display)
        {
            var mode=new DisplayMode{Size=(ushort)Marshal.SizeOf(typeof(DisplayMode))};
            int hz=EnumDisplaySettings(display.DeviceName,-1,ref mode) && mode.Hz>=30 && mode.Hz<=1000
                ? Math.Min(240,(int)mode.Hz) : 60;
            return Stopwatch.Frequency/hz;
        }
        readonly BubblePanel body;
        readonly ScaleTransform appearanceScale=new ScaleTransform();
        AnimationClock enterClock;
        readonly BubbleInputHost inputHost;
        readonly DispatcherTimer wordClickTimer=new DispatcherTimer(DispatcherPriority.Background);
        long leftDownAt;
        Reading pendingWord;
        readonly BubbleGlass finish;
        readonly Button close,dictionary,moreButton,readAloud;
        readonly StackPanel summaryActions;
        readonly Path speaker;
        static readonly Geometry SpeakerShape=Geometry.Parse("M1,4 L3.5,4 6.5,1.5 6.5,10.5 3.5,8 1,8 Z M8.5,3.5 Q11,6 8.5,8.5");
        static readonly Geometry StopShape=Geometry.Parse("M2.8,2.8 L9.2,2.8 9.2,9.2 2.8,9.2 Z");
        readonly SpeechPlayback speech;
        readonly Path cross, chevron;
        readonly Grid definitions;
        WordSurface selectedWords;
        internal event Action<Reading> WordRequested;
        readonly ScrollViewer detailScroll;
        readonly Func<Reading,CancellationToken,Task<DictionaryEntry>> loadEntry;
        CancellationTokenSource lookup;
        Reading reading;
        string compactUsage;
        bool expanded,singleWordTitle;
        readonly TextBlock line, phonetic, meter, expansionLine;
        readonly WordSurface expansionWords;
        readonly BodyWidthRow meterRow;
        readonly Run translationRun=new Run(), phoneticRun=new Run();
        readonly InlineActions lineActions=new InlineActions(),phoneticActions=new InlineActions();
        readonly Grid layout;
        readonly StackPanel loadingDots;
        readonly ScrollViewer translationText;
        // WPF may freeze brushes reachable from a template or a text decoration.
        // A constant binding keeps the shared palette writable across theme changes.
        static SolidColorBrush LiveInk()
        {
            var brush=new SolidColorBrush();
            BindingOperations.SetBinding(brush,Brush.OpacityProperty,new Binding { Source=1d,Mode=BindingMode.OneWay });
            return brush;
        }
        readonly SolidColorBrush primaryInk=LiveInk(), secondaryInk=LiveInk(), mutedInk=LiveInk();
        double inkTone=-1;
        readonly double systemTone=Equals(Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1),0) ? 1 : 0;
        long nextDragPaint;
        readonly DispatcherTimer copyFeedback = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        readonly DispatcherTimer frames = new DispatcherTimer(DispatcherPriority.Input) { Interval=ActiveInterval };
        DispatcherTimer frameClock;
        bool liveDirect;
        long directStamp=-1;
        [ThreadStatic] static DispatcherTimer idleFrames;
        [ThreadStatic] static int idleUsers;
        readonly bool transparency, motion;
        HwndSource host;
        IntPtr backdropHandle;
        GlassRenderer glass;
        GlassComposition direct;
        bool syncDirect,directFailed;
        WriteableBitmap glassImage;
        Drawing.Rectangle requestedBounds,drawnBounds,dragTile,resizeTile;
        IntPtr sampledMonitor;
        bool displayUpdateQueued,outputsChanged;
        DispatcherTimer materialGuard;
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd,ref Drawing.Point point);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd,uint flags);
        bool needsUpload;
        Rect steadyViewport=Rect.Empty;
        int stableFrames;
        long lastMaterialChange;
        bool firstLayoutReady,revealed;
        static readonly TimeSpan ActiveInterval = TimeSpan.FromMilliseconds(15);
        // Match the quiet capture cadence; hover and drag events have their own input path.
        static readonly TimeSpan IdleInterval = TimeSpan.FromMilliseconds(200);
        static readonly TimeSpan DirectIdle = TimeSpan.FromMilliseconds(40);
        static readonly TimeSpan DirectRest = TimeSpan.FromMilliseconds(68);
        bool closing,exitFinished;
        TaskCompletionSource<bool> captureHide;
        internal bool ClosingNow { get { return closing; } }
        string translationToCopy, usageLabel, meterNotice;
        bool showTokenUsage,pointerInside,keyboardNavigation;

        public TranslationBubble(Drawing.Point point, Action expand, Func<string,Task<CopySelection.WriteResult>> copy,
            Func<Reading,CancellationToken,Task<DictionaryEntry>> loadEntry,SpeechPlayback speech=null)
        {
            this.loadEntry=loadEntry;
            this.speech=speech ?? new SpeechPlayback();
            anchor=point;
            Title="Pisces · 划词";
            WindowStyle=WindowStyle.None;
            ResizeMode=ResizeMode.NoResize;
            ShowInTaskbar=ShowActivated=false;
            // A composed input window avoids the per-frame bitmap readback of a layered
            // window. Older systems and software rendering keep per-pixel transparency.
            Topmost=true;
            AllowsTransparency=!BubbleInputHost.CanCompose;
            Background=Brushes.Transparent;
            SizeToContent=SizeToContent.WidthAndHeight;
            MaxWidth=470;
            motion=SystemParameters.ClientAreaAnimation;
            transparency=GlassQuality.Transparent && !SystemParameters.HighContrast && Convert.ToString(Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","EnableTransparency",1))!="0";
            if(transparency && GlassQuality.AllowDirect)GlassCaptureThread.Warm(point);
            // Round the panel geometry while preserving fractional glyph spacing.
            UiFonts.Apply(this);
            layout=new ReflowGrid(this,1) { Background=Brushes.Transparent, UseLayoutRounding=true };
            var text=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            var actions=summaryActions=new StackPanel { Orientation=Orientation.Horizontal, VerticalAlignment=VerticalAlignment.Top,
                Margin=new Thickness(6,0,0,0) };
            body=new BubblePanel(layout,text,actions,ViewportOrigin) { Margin=BubbleGlass.FrameMargin, MinWidth=144, MaxWidth=MaxWidth-26, Background=Brushes.Transparent,
                Opacity=0,RenderTransform=appearanceScale };
            finish=new BubbleGlass(transparency,motion && !GlassQuality.Light);
            body.Children.Add(finish);
            finish.SizeChanged+=delegate { RefreshGlass(); };
            layout.ColumnDefinitions.Add(new ColumnDefinition());
            layout.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
            layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            loadingDots=new StackPanel { Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(2,0,4,0),ToolTip="正在翻译",Visibility=Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetName(loadingDots,"正在翻译");
            for(int i=0;i<3;i++)
                loadingDots.Children.Add(new Ellipse { Width=4,Height=4,Margin=new Thickness(2,0,2,0),
                    Fill=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : secondaryInk });
            loadingDots.IsVisibleChanged+=delegate { AnimateLoadingDots(); };
            text.Children.Add(loadingDots);
            line=Label(HeadlineSize);line.FontWeight=FontWeights.SemiBold;
            line.Inlines.Add(translationRun);
            translationWords=new WordSurface(line,()=>!closing && WordRequested!=null && translationToCopy!=null && !singleWordTitle,QueueWordClick);
            translationWords.SelectableText=translationRun;
            translationWords.Margin=new Thickness(BubblePanel.InkBleed);
            translationText=new ScrollViewer { Template=scrollTemplate,Content=translationWords,MaxHeight=225,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
            translationText.ScrollChanged+=ClipScrollOverflow;
            text.Children.Add(translationText);
            // The full form of an abbreviation sits on its own line, flush with the IPA.
            // Its words open the same hover-and-click lookup as the translation.
            expansionLine=Label(14);expansionLine.Margin=new Thickness(1,2,0,0);
            expansionWords=WrapWords(expansionLine);
            expansionWords.Visibility=Visibility.Collapsed;
            text.Children.Add(expansionWords);
            phonetic=Label(14);phonetic.FontFamily=UiFonts.Phonetic;
            phonetic.Inlines.Add(phoneticRun);
            phonetic.Margin=new Thickness(1,1,0,0);
            meter=Label(11);meter.Margin=new Thickness(1,8,0,0);
            text.Children.Add(phonetic);
            meterRow=new BodyWidthRow(meter);
            layout.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            Grid.SetRow(meterRow,3);Grid.SetColumnSpan(meterRow,2);layout.Children.Add(meterRow);
            phonetic.Visibility=meter.Visibility=Visibility.Collapsed;
            layout.Children.Add(text);
            var dots=Glyph("M1.8,6 h0.5 M5.75,6 h0.5 M9.7,6 h0.5");
            moreButton=IconButton(dots,"更多操作");
            moreButton.Click+=delegate {ToggleActions(copy);};
            actions.Children.Add(moreButton);
            speaker=Glyph("M0,0");speaker.Data=SpeakerShape;
            readAloud=IconButton(speaker,"朗读",inkOffsetY:-.375);
            readAloud.Width=22;readAloud.Height=20;
            readAloud.Click+=async delegate {await PlayReference();};
            this.speech.Changed+=UpdateMenuActions;
            AddPractice();
            chevron=Glyph("M 1.6,4 L 6,8 L 10.4,4");
            dictionary=IconButton(chevron,"展开单词释义",inkOffsetY:-.625);
            dictionary.Visibility=Visibility.Collapsed;
            dictionary.Click+=async delegate { await ToggleDictionary(manualOpen:true); };
            dictionary.Width=20;dictionary.Height=20;
            cross=Glyph("M 2,2 L 10,10 M 10,2 L 2,10");
            close=IconButton(cross,"关闭浮层");
            close.Click+=delegate { Dismiss(); };
            actions.Children.Add(close);
            Grid.SetColumn(actions,1);Panel.SetZIndex(actions,1);layout.Children.Add(actions);
            foreach(var button in new[]{readAloud,moreButton})
            {
                button.Opacity=0;button.IsHitTestVisible=false;
                button.IsKeyboardFocusedChanged+=delegate {UpdateHoverActions();};
                button.IsMouseCapturedChanged+=delegate {UpdateHoverActions();};
            }
            body.MouseEnter+=delegate {TrackHover();};
            body.MouseLeave+=delegate {pointerInside=false;UpdateHoverActions();};
            PreviewKeyDown+=async delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Tab){SetKeyboardNavigation(true);return;}
                if(e.Key==Key.C && Keyboard.Modifiers==ModifierKeys.Control && !closing && !IsAtlas)
                {
                    string piece=ActiveSelectedText();
                    if(String.IsNullOrEmpty(piece ?? translationToCopy) || copy==null)return;
                    e.Handled=true;
                    if(!e.IsRepeat)await CopyBubbleText(copy,piece);
                }
            };
            PreviewMouseDown+=delegate {SetKeyboardNavigation(false);};
            definitions=new ReflowGrid(this) {Margin=new Thickness(BubblePanel.InkBleed)};
            definitions.ColumnDefinitions.Add(new ColumnDefinition { Width=GridLength.Auto });
            definitions.ColumnDefinitions.Add(new ColumnDefinition());
            detailScroll=new ScrollViewer { Template=scrollTemplate, Content=definitions, MinWidth=148, MaxHeight=300, Margin=new Thickness(0,7,0,0),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                Visibility=Visibility.Collapsed };
            detailScroll.ScrollChanged+=ClipScrollOverflow;
            detailScroll.ScrollChanged+=delegate{
                if(!closing && expanded && detailScroll.IsMouseOver && Mouse.Captured==null)
                    Mouse.Synchronize();
            };
            Grid.SetRow(detailScroll,2);Grid.SetColumnSpan(detailScroll,2);layout.Children.Add(detailScroll);
            BuildGrammar(scrollTemplate);
            body.Children.Add(layout);
            wordClickTimer.Tick+=delegate {FinishWordClick(true);};
            body.PreviewMouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) {
                if(closing)return;
                var hitPoint=ButtonPoint(e,mouseDownPoint,mouseDownTime);
                var target=body.InputHitTest(hitPoint) as DependencyObject;
                bool content=inputHost.ContainsFace(body.TranslatePoint(hitPoint,inputHost)) && !OnControl(target);
                bool twice=content && previousTap && e.ClickCount==2;
                previousTap=false;
                FinishWordClick(!twice);
                if(!content)return;
                leftDownAt=Stopwatch.GetTimestamp();
                var sense=SenseSurface.From(target);
                if(sense!=null && (Keyboard.Modifiers & ModifierKeys.Alt)==0 && sense.Press(body.TranslatePoint(hitPoint,sense.Text)))
                {
                    if(selectedWords!=null){selectedWords.Reset();selectedWords=null;}
                    e.Handled=true;
                    return;
                }
                var words=WordSurface.From(target);
                if (selectedWords!=null && selectedWords!=words) selectedWords.Reset();
                selectedWords=words;
                var press=WordSurface.PressResult.Background;
                if(!twice && words!=null && WordRequested!=null && translationToCopy!=null && (words!=translationWords || !singleWordTitle))
                    press=(Keyboard.Modifiers & ModifierKeys.Alt)==0 ? words.Press(e.GetPosition(words.Text)) : WordSurface.PressResult.DragWindow;
                if(press==WordSurface.PressResult.SelectText)
                {
                    e.Handled=true;
                    return;
                }
                if (!body.CaptureMouse()) return;
                openReaderOnRelease=twice;
                pressPoint = e.StylusDevice==null && mouseDownPoint.HasValue ? mouseDownPoint.Value : EventScreenPoint(e);
                mouseDownPoint=null;
                var topLeft = PointToScreen(body.VisibleBounds.Location);
                pressOrigin = new Drawing.Point((int)Math.Round(topLeft.X),(int)Math.Round(topLeft.Y));
                pressed = true;
                dragging = false;
                dragMonitor=Forms.Screen.FromPoint(pressPoint).Bounds;
                e.Handled = true;
            };
            body.MouseMove += TrackPointer;
            body.LostMouseCapture += delegate { EndPointer(); };
            body.PreviewMouseLeftButtonUp += delegate(object sender, MouseButtonEventArgs e) {
                var sense=Mouse.Captured as SenseSurface;
                if(sense!=null && Window.GetWindow(sense)==this){
                    var hitPoint=ButtonPoint(e,mouseUpPoint,mouseUpTime);
                    bool over=SenseSurface.From(body.InputHitTest(hitPoint) as DependencyObject)==sense;
                    sense.Finish(body.TranslatePoint(hitPoint,sense.Text),over);
                    e.Handled=true;return;
                }
                if (!pressed) return;
                if(e.StylusDevice!=null)MoveWithCursor(EventScreenPoint(e));
                bool tap=!dragging && !closing && inputHost.ContainsFace(e.GetPosition(inputHost)) &&
                    !OnControl(body.InputHitTest(e.GetPosition(body)) as DependencyObject);
                bool open=tap && openReaderOnRelease;
                previousTap=tap && !open;
                EndPointer();
                body.ReleaseMouseCapture();
                e.Handled = true;
                if(open)expand();
            };
            copyFeedback.Tick += delegate {
                copyFeedback.Stop();
                RefreshMeter();
            };
            inputHost=new BubbleInputHost(body);
            Content=inputHost;
            line.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : primaryInk;
            phonetic.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : secondaryInk;
            expansionLine.Foreground=phonetic.Foreground;
            meter.Foreground=cross.Stroke=chevron.Stroke=dots.Stroke=speaker.Stroke=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : mutedInk;
            Resources["PiscesScrollInk"]=line.Foreground;
            TextElement.SetForeground(definitions,line.Foreground);
            if(!transparency){finish.SetOpaqueMaterial(systemTone);SetInk(systemTone);}
            ShowLoading();
            SizeChanged+=delegate { Place(); };
            LocationChanged+=delegate { if(!dragging) RefreshGlass(); };
            ContentRendered+=delegate {ReadyForMaterial();};
            IsVisibleChanged += delegate {
                if (!IsVisible)
                {
                    CloseActions();
                    ReleaseActionWindow();
                    inputHost.AcceptInput(false);
                    previousTap=false;FinishWordClick(false);
                    EndPointer();SetFrameClock(null);finish.StopGlint();
                    if(materialGuard!=null)materialGuard.Stop();
                    ResetAppearance(0);
                    CloseDirect();
                    revealed=false;
                    if(glass!=null)glass.Pause();
                    FinishCaptureHide();
                }
                else if(!closing){
                    StartMaterial();
                    if(!firstLayoutReady)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(ReadyForMaterial));
                }
            };
            Closed+=delegate {
                if(materialGuard!=null)materialGuard.Stop();
                ComponentDispatcher.ThreadFilterMessage-=DragMouseMessage;
                FinishWordClick(false);
                CancelPractice();
                CloseDirect();
                inputHost.Dispose();
                if(backdropHandle!=IntPtr.Zero)BackdropSampler.UnregisterPopup(backdropHandle);
                CloseActions();
                ReleaseActionWindow();
                this.speech.Changed-=UpdateMenuActions;
                this.speech.StopFor(this);
                closing=true;CancelLookup();EndPointer();SetFrameClock(null);copyFeedback.Stop();finish.StopGlint();
                if(glass!=null)glass.Dispose();
                finish.Surface.Material=null;glassImage=null;
                FinishCaptureHide();
            };
        }
        void ReadyForMaterial()
        {
            if(closing || host==null || host.IsDisposed || firstLayoutReady || !IsVisible)return;
            // WPF can measure the hidden contents before the HWND has its final
            // monitor DPI. Recompute after layout, before revealing any pixels.
            if(PresentationSource.FromVisual(this)==null || body.ActualWidth<=0)return;
            FitToWindow();
            Place();
            body.InvalidateArrange();
            body.UpdateLayout();
            firstLayoutReady=true;
            StartMaterial();
        }
        void StartMaterial()
        {
            if(!transparency){if(firstLayoutReady)RevealMaterial();return;}
            if(glass==null){
                glass=new GlassRenderer(motion,RefreshGlass,PresentGlass,
                    GlassQuality.AllowDirect ? new Func<DesktopDuplication.GlassFrame,bool>(PresentDirect) : null,DirectUnavailable);
            }
            glass.Prepare(manualOrigin ?? anchor);
            if(!firstLayoutReady)return;
            SetFrameClock(frames);
            AwaitMaterial();
            RefreshGlass();
        }
        void DirectUnavailable()
        {
            // A failed bind applies only to that device generation. Let the
            // renderer retry after backoff, and bound the lifetime of stale pixels
            // if both the compositor and CPU capture have become unavailable.
            directFailed=false;
            if(closing || !IsVisible || captureHide!=null)return;
            if(direct!=null)AwaitMaterial();
            if(frameClock==null)SetFrameClock(IdleClock);
        }
        void AwaitMaterial()
        {
            // Bound both first reveal and recovery after a disconnected display.
            // A slow provider must never leave a transparent or stale popup.
            if(materialGuard==null){
                materialGuard=new DispatcherTimer(DispatcherPriority.Normal);
                materialGuard.Tick+=delegate{
                    materialGuard.Stop();
                    if(closing || !IsVisible || captureHide!=null)return;
                    CloseDirect();
                    finish.SetOpaqueMaterial(systemTone);SetInk(systemTone);
                    RevealMaterial();
                    SetFrameClock(frames);
                };
            }
            materialGuard.Stop();
            materialGuard.Interval=TimeSpan.FromMilliseconds(revealed ? 220 : 550);
            materialGuard.Start();
        }
        static void ClipScrollOverflow(object sender,ScrollChangedEventArgs e)
        {
            var scroll=(ScrollViewer)sender;
            if(scroll.ScrollableHeight<=0){scroll.Clip=null;return;}
            // Reserve the optical margin at actual text ends. Keep mid-scroll glyphs inside the reading area.
            double bleed=BubblePanel.InkBleed;
            double top=Math.Max(0,bleed-scroll.VerticalOffset);
            double bottom=Math.Max(0,bleed-(scroll.ScrollableHeight-scroll.VerticalOffset));
            scroll.Clip=new RectangleGeometry(new Rect(-bleed,-top,scroll.ActualWidth+2*bleed,scroll.ActualHeight+top+bottom));
        }
        void SetKeyboardNavigation(bool active)
        {
            keyboardNavigation=active;
            UpdateHoverActions();
            if(focusedMorphLinkInk!=null)focusedMorphLinkInk();
        }
        WordSurface WrapWords(TextBlock text,bool matchRunInk=false,bool lookupPhrase=false)
        {
            return new WordSurface(text,()=>!closing && WordRequested!=null && translationToCopy!=null,QueueWordClick,matchRunInk,lookupPhrase);
        }
        static WordSurface FindHoveredWords(DependencyObject root)
        {
            if(root==null)return null;
            var words=root as WordSurface;
            if(words!=null)return words.SelectedText()!=null ? words : null;
            int count=VisualTreeHelper.GetChildrenCount(root);
            for(int i=0;i<count;i++)
            {
                var found=FindHoveredWords(VisualTreeHelper.GetChild(root,i));
                if(found!=null)return found;
            }
            return null;
        }
        internal Reading ActiveWordSelection()
        {
            if(closing || !IsVisible || IsAtlas)return null;
            var hit=selectedWords!=null && selectedWords.SelectedText()!=null ? selectedWords : FindHoveredWords(layout);
            return hit==null ? null : hit.ActiveSelection();
        }
        string ActiveSelectedText()
        {
            var hit=selectedWords!=null && selectedWords.SelectedText()!=null ? selectedWords : FindHoveredWords(layout);
            return hit==null ? null : hit.SelectedText();
        }
        void QueueWordClick(Reading word)
        {
            previousTap=true;
            pendingWord=word;
            double elapsed=(Stopwatch.GetTimestamp()-leftDownAt)*1000.0/Stopwatch.Frequency;
            double remaining=Forms.SystemInformation.DoubleClickTime-elapsed;
            if(remaining<=0){FinishWordClick(true);return;}
            wordClickTimer.Interval=TimeSpan.FromMilliseconds(Math.Ceiling(remaining));
            wordClickTimer.Start();
        }
        void FinishWordClick(bool dispatch)
        {
            wordClickTimer.Stop();
            var word=pendingWord;
            pendingWord=null;
            if(dispatch && word!=null && !closing && IsVisible && WordRequested!=null)WordRequested(word);
        }
        static bool OnControl(DependencyObject source)
        {
            while (source!=null)
            {
                if (source is System.Windows.Controls.Primitives.ScrollBar || source is Button || source is FamilyAtlasScene) return true;
                source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
            }
            return false;
        }
        void TrackPointer(object sender, MouseEventArgs e)
        {
            if (closing) return;
            if (pressed)
            {
                if(e.StylusDevice!=null && e.LeftButton==MouseButtonState.Pressed)MoveWithCursor(EventScreenPoint(e));
                return;
            }
            TrackHover();
            var visible=body.VisibleBounds;
            if(visible.Width>0)finish.TrackPointer((e.GetPosition(body).X-visible.Left)/visible.Width);
        }
        Drawing.Point EventScreenPoint(MouseEventArgs e)
        {
            var point=PointToScreen(e.GetPosition(this));
            return new Drawing.Point((int)Math.Round(point.X),(int)Math.Round(point.Y));
        }
        Point ButtonPoint(MouseButtonEventArgs e,Drawing.Point? packet,int timestamp)
        {
            if(e.StylusDevice==null && packet.HasValue && timestamp==e.Timestamp)
                return body.PointFromScreen(new Point(packet.Value.X,packet.Value.Y));
            return e.GetPosition(body);
        }
        void DragMouseMessage(ref MSG message,ref bool handled)
        {
            if(message.hwnd!=backdropHandle || closing || handled)return;
            // MSG.pt is in screen pixels at the instant Windows recorded this packet.
            // A delayed release must never consult the cursor's later position.
            if(message.message==0x0201 || message.message==0x0203) // WM_LBUTTONDOWN / DBLCLK
            {
                mouseDownPoint=new Drawing.Point(message.pt_x,message.pt_y);mouseDownTime=message.time;mouseUpPoint=null;
            }
            else if(message.message==0x0202) // WM_LBUTTONUP
            {
                mouseDownPoint=null;mouseUpPoint=new Drawing.Point(message.pt_x,message.pt_y);mouseUpTime=message.time;
                if(!pressed)return;
                pendingDragPoint=null;
                MoveWithCursor(new Drawing.Point(message.pt_x,message.pt_y));
                if(dragging)
                {
                    previousTap=openReaderOnRelease=false;
                    EndPointer();
                    if(body.IsMouseCaptured)body.ReleaseMouseCapture();
                }
            }
            else if(pressed && message.message==0x0200 && (message.wParam.ToInt64()&1)!=0)
            {
                var point=new Drawing.Point(message.pt_x,message.pt_y);
                // One paired HWND move per display frame usually suffices. If WPF
                // misses a frame, the next input packet can still move the window.
                if(!dragFrames || Stopwatch.GetTimestamp()-lastDragMove>=packetInterval)
                {
                    pendingDragPoint=null;
                    MoveWithCursor(point);
                }
                else pendingDragPoint=point;
            }
        }
        void MoveWithCursor(Drawing.Point cursor)
        {
            if (host == null || host.IsDisposed || host.CompositionTarget == null || closing) return;
            int dx = cursor.X - pressPoint.X, dy = cursor.Y - pressPoint.Y;
            var scale = host.CompositionTarget.TransformToDevice;
            if (!dragging)
            {
                if (Math.Abs(dx) < SystemParameters.MinimumHorizontalDragDistance * scale.M11 &&
                    Math.Abs(dy) < SystemParameters.MinimumVerticalDragDistance * scale.M22) return;
                dragging = true;
                CloseActions();
                dragMonitor = Drawing.Rectangle.Empty;
            }
            if (!dragMonitor.Contains(cursor))
            {
                var screen = Forms.Screen.FromPoint(cursor);
                dragMonitor = screen.Bounds;
                dragArea = screen.WorkingArea;
                packetInterval=PacketInterval(screen);
                if(GlassQuality.RenderTier==0)packetInterval=Math.Max(packetInterval,Stopwatch.Frequency/60);
                if(placementDevice!=screen.DeviceName || placementArea!=dragArea){
                    double sx,sy;
                    FitToDisplay(cursor,dragArea,out sx,out sy);
                }
                RememberScreen(screen);
            }
            var visible=WithMargin(body.VisibleBounds.Size);
            var placed = ClampToArea(new Drawing.Point(pressOrigin.X + dx, pressOrigin.Y + dy),dragArea,
                (int)Math.Ceiling(visible.Width*scale.M11),(int)Math.Ceiling(visible.Height*scale.M22));
            if(manualOrigin==placed)return;
            lastDragMove=Stopwatch.GetTimestamp();
            if(pressed && !dragFrames)
            {
                dragFrames=true;
                // End the background-only clock before dragging. If the user
                // pauses with the button held, WPF takes over again immediately.
                if(glass!=null && glass.FollowDesktop)SetFrameClock(frames);
                nextDragPaint=lastDragPaint=0;
                GlassStats.Begin(placementDevice);
                CompositionTarget.Rendering+=OnDragFrame;
            }
            manualOrigin=placed;
            var outer=PositionFor(new Size(ActualWidth,ActualHeight),dragArea,scale);
            long moveStart=GlassStats.Now;
            inputHost.MoveTo(outer);
            GlassStats.Move(moveStart);
            // Crossing a clamped work-area edge changes the inset inside the backing
            // window. An ordinary position-only move needs no WPF layout pass.
            var local=body.VisibleBounds;
            if((int)Math.Round(local.X*scale.M11)!=placed.X-outer.X ||
                (int)Math.Round(local.Y*scale.M22)!=placed.Y-outer.Y)
            {
                body.InvalidateArrange();
                body.UpdateLayout();
            }
            // Submit the exact crop with the native move, without waiting for
            // WPF's next layout. The worker keeps a single latest request.
            if(dragFrames && glass!=null)PaintDrag();
        }
        void PaintDrag()
        {
            long now=GlassStats.Now;
            if(GlassQuality.LimitDrag(placementDevice)){
                // Mouse input can be ahead of a software WPF renderer. Share
                // one wall clock between both, without waiting on another render.
                if(now<nextDragPaint)return;
                long period=Stopwatch.Frequency/30;
                long late=now-nextDragPaint;
                nextDragPaint=now+period-(late<period ? late : 0);
            }
            lastDragPaint=now;
            RefreshGlass();
            GlassStats.Paint(lastDragPaint,(int)Math.Round(body.VisibleBounds.Width),(int)Math.Round(body.VisibleBounds.Height));
        }
        void OnDragFrame(object sender, EventArgs e)
        {
            if(pendingDragPoint.HasValue && Stopwatch.GetTimestamp()-lastDragMove>=packetInterval*3/4)
            {
                var point=pendingDragPoint.Value;
                pendingDragPoint=null;
                MoveWithCursor(point);
            }
            long stamp=((RenderingEventArgs)e).RenderingTime.Ticks;
            GlassStats.Render(stamp);
            long now=Stopwatch.GetTimestamp();
            if(glass!=null && now-lastDragPaint>=packetInterval)PaintDrag();
            if(!pendingDragPoint.HasValue && now-lastDragMove>Stopwatch.Frequency/7)StopDragFrames();
        }
        void StopDragFrames()
        {
            if(!dragFrames)return;
            CompositionTarget.Rendering-=OnDragFrame;
            dragFrames=false;
            GlassStats.End();
        }
        void EndPointer()
        {
            bool tracked=pressed || dragging;
            pressed = false;
            pendingDragPoint=null;
            if (!tracked) return;
            dragging = false;
            dragTile=Drawing.Rectangle.Empty;
            StopDragFrames();
            if (closing || !IsVisible || glass == null) return;
            steadyViewport=Rect.Empty;
            SetFrameClock(frames);
            if(requestedBounds!=SurfacePixels())RefreshGlass();
        }
        internal void BeginReading(Drawing.Point point, bool loading)
        {
            if (anchor!=point) aboveAnchor=null;
            anchor = point;
            if (loading) ShowLoading();
            Place();
            body.InvalidateArrange();
        }
        static TextBlock Label(double size)
        {
            return new TextBlock { FontSize=size, FontFamily=UiFonts.Bubble,
                TextWrapping=TextWrapping.Wrap };
        }
        static Path Glyph(string data)
        {
            return new Path { Data=Geometry.Parse(data),Width=12,Height=12,StrokeThickness=1.6,
                StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round };
        }
        Button IconButton(Path icon,string name,double inkOffsetY=0,FrameworkElement artwork=null)
        {
            var border=new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.BackgroundProperty,new TemplateBindingExtension(Control.BackgroundProperty));
            var content=new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            // Lift the drawing within the hit box, including when the chevron rotates.
            if(inkOffsetY!=0)
                content.SetValue(UIElement.RenderTransformProperty,new TranslateTransform(0,inkOffsetY));
            border.AppendChild(content);
            var visual=artwork ?? icon;
            var button=new Button { Width=24,Height=24,Content=visual,ToolTip=name,Cursor=Cursors.Hand,
                Background=Brushes.Transparent, Template=new ControlTemplate(typeof(Button)) { VisualTree=border } };
            System.Windows.Automation.AutomationProperties.SetName(button,name);
            var glow=new DropShadowEffect {ShadowDepth=0,BlurRadius=5,Opacity=0};
            BindingOperations.SetBinding(glow,DropShadowEffect.ColorProperty,new Binding("Stroke.Color"){Source=icon});
            button.MouseEnter+=delegate { ButtonInk(icon,visual,glow,true); };
            button.MouseLeave+=delegate { ButtonInk(icon,visual,glow,false); };
            return button;
        }
        void ButtonInk(Path icon,FrameworkElement visual,DropShadowEffect glow,bool hovered)
        {
            double from=glow.Opacity,to=hovered?.66:0;
            icon.StrokeThickness=hovered?1.9:1.6;
            if(SystemParameters.HighContrast)return;
            visual.Effect=glow;
            glow.BeginAnimation(DropShadowEffect.OpacityProperty,null);
            glow.Opacity=to;
            if(!motion || from==to){glow.Opacity=to;if(!hovered)visual.Effect=null;return;}
            var fade=new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(hovered?75:105)){
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            if(!hovered)fade.Completed+=delegate {if(glow.Opacity==0)visual.Effect=null;};
            glow.BeginAnimation(DropShadowEffect.OpacityProperty,fade);
        }
        static Color Blend(Color a,Color b,double t)
        {
            return Color.FromArgb((byte)Math.Round(a.A+(b.A-a.A)*t),(byte)Math.Round(a.R+(b.R-a.R)*t),
                (byte)Math.Round(a.G+(b.G-a.G)*t),(byte)Math.Round(a.B+(b.B-a.B)*t));
        }
        static double InkMix(double tone)
        {
            double t=Math.Max(0,Math.Min(1,(tone-.36)/.28));
            return t*t*(3-2*t);
        }
        static Color IconInk(double tone)
        {
            return Blend(Color.FromArgb(238,41,47,60),Color.FromArgb(238,245,247,255),InkMix(tone));
        }
        void SetInk(double tone)
        {
            if(inkTone==tone)return;
            inkTone=tone;
            // Spend only a short part of the material transition in low-contrast midtones.
            double t=InkMix(tone);
            primaryInk.Color=Blend(Color.FromRgb(22,22,22),Colors.White,t);
            secondaryInk.Color=Blend(Color.FromRgb(40,40,40),Color.FromRgb(246,246,246),t);
            practiceRed.Color=Blend(Color.FromRgb(153,24,36),Color.FromRgb(255,154,158),t);
            practiceAmber.Color=Blend(Color.FromRgb(111,76,0),Color.FromRgb(246,204,92),t);
            mutedInk.Color=IconInk(tone);
            UpdateGrammarInk(t);
        }
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            host=HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            backdropHandle=host.Handle;
            BackdropSampler.RegisterPopup(backdropHandle);
            host.AddHook(PreventActivation);
            ComponentDispatcher.ThreadFilterMessage+=DragMouseMessage;
            inputHost.Attach(host);
            if(IsVisible && !firstLayoutReady)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(ReadyForMaterial));
            Place();
        }
        IntPtr PreventActivation(IntPtr hwnd,int msg,IntPtr a,IntPtr b,ref bool handled)
        {
            if(msg==0x0021){handled=true;return new IntPtr(3);}
            if(msg==0x007e)outputsChanged=true; // WM_DISPLAYCHANGE
            if(msg==0x007e || msg==0x02e0)QueueDisplayUpdate(); // also WM_DPICHANGED
            return IntPtr.Zero;
        }
        protected override void OnDpiChanged(DpiScale oldDpi,DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi,newDpi);
            CloseActions();
            if(host!=null) QueueDisplayUpdate();
        }
        void QueueDisplayUpdate()
        {
            if(displayUpdateQueued || closing) return;
            displayUpdateQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                displayUpdateQueued=false;
                if(closing || host==null || host.IsDisposed) return;
                ResetGlass();
                FitToWindow();
                aboveAnchor=null;
                dragMonitor=Drawing.Rectangle.Empty;
                body.InvalidateArrange();
                Place();
                RefreshGlass();
            }));
        }
        void ResetGlass()
        {
            directFailed=false;
            sampledMonitor=MonitorFromWindow(host.Handle,2);
            if(glass!=null){
                glass.DisplayChanged(outputsChanged);
                if(IsVisible && firstLayoutReady)AwaitMaterial();
            }
            outputsChanged=false;
            requestedBounds=Drawing.Rectangle.Empty;
            dragTile=Drawing.Rectangle.Empty;
            resizeTile=Drawing.Rectangle.Empty;
            steadyViewport=Rect.Empty;
            stableFrames=0;
            if(frameClock!=null || liveDirect)SetFrameClock(frames);
        }
        void Place()
        {
            if(host==null || host.IsDisposed || host.CompositionTarget==null || PresentationSource.FromVisual(this)==null)return;
            var area=Forms.Screen.FromPoint(manualOrigin ?? anchor).WorkingArea;
            var scale=host.CompositionTarget.TransformToDevice;
            var placed=PositionFor(new Size(ActualWidth,ActualHeight),area,scale);
            var origin=PointToScreen(new Point());
            if (placed.X!=(int)Math.Round(origin.X) || placed.Y!=(int)Math.Round(origin.Y))
                Native.SetWindowPos(host.Handle,IntPtr.Zero,placed.X,placed.Y,0,0,0x15);
        }
        Point ViewportOrigin(Size backing,Size shown)
        {
            var origin=new Point();
            var destination=new Point();
            if(backing!=shown && host!=null && !host.IsDisposed && host.CompositionTarget!=null)
            {
                var scale=host.CompositionTarget.TransformToDevice;
                var area=Forms.Screen.FromPoint(manualOrigin ?? anchor).WorkingArea;
                var outer=PositionFor(WithMargin(backing),area,scale);
                var inner=PositionFor(WithMargin(shown),area,scale);
                origin=new Point((inner.X-outer.X)/scale.M11,(inner.Y-outer.Y)/scale.M22);
                if(shown!=body.Target)
                {
                    var end=PositionFor(WithMargin(body.Target),area,scale);
                    destination=new Point((end.X-outer.X)/scale.M11,(end.Y-outer.Y)/scale.M22);
                }
            }
            var face=new Rect(origin.X+body.Margin.Left,origin.Y+body.Margin.Top,shown.Width,shown.Height);
            inputHost.SetFace(face,shown==body.Target ? face :
                new Rect(destination.X+body.Margin.Left,destination.Y+body.Margin.Top,body.Target.Width,body.Target.Height));
            return origin;
        }
        Drawing.Point PositionFor(Size size,Drawing.Rectangle area,Matrix scale)
        {
            int h=(int)Math.Ceiling(size.Height*scale.M22),w=(int)Math.Ceiling(size.Width*scale.M11);
            if(manualOrigin.HasValue)return ClampToArea(manualOrigin.Value,area,w,h);
            if(dockEdge.HasValue)return ClampToArea(DockedOrigin(w,h,scale),area,w,h);
            int gap=(int)(7*scale.M22);
            if (!aboveAnchor.HasValue && h>0)
                aboveAnchor=anchor.Y+gap+WithMargin(body.Target).Height*scale.M22>area.Bottom && anchor.Y-area.Top>area.Bottom-anchor.Y;
            int y=aboveAnchor==true ? anchor.Y-h-gap : anchor.Y+gap;
            return ClampToArea(new Drawing.Point(anchor.X,y),area,w,h);
        }
        Size WithMargin(Size size)
        {
            var m=body.Margin;
            return new Size(size.Width+m.Left+m.Right,size.Height+m.Top+m.Bottom);
        }
        static Drawing.Point ClampToArea(Drawing.Point desired, Drawing.Rectangle area, int w,int h)
        {
            return new Drawing.Point(Math.Max(area.Left, Math.Min(desired.X,area.Right-w)),
                Math.Max(area.Top,Math.Min(desired.Y,area.Bottom-h)));
        }
        static DispatcherTimer IdleClock
        {
            get { return idleFrames ?? (idleFrames=new DispatcherTimer(DispatcherPriority.Input) { Interval=IdleInterval }); }
        }
        // Quiet bubbles wake together on their UI dispatcher, so nearby views can
        // share a single exclusion-filtered capture. The last subscriber stops it.
        void SetFrameClock(DispatcherTimer next,bool submitted=false)
        {
            // Follow desktop frames during playback. The WPF clock still drives
            // animations, multi-window sampling and the first poll after a move.
            bool render=direct!=null && next==frames && !GlassQuality.Light;
            // A successful submission can schedule its own successor. Unhook
            // WPF entirely while the desktop is the only thing animating.
            bool follow=submitted && render && glass.CanFollow && !pressed && !dragging && !closing &&
                captureHide==null && steadyViewport==body.VisibleBounds && body.VisibleBounds.Size==body.Target;
            if(glass!=null)glass.FollowDesktop=follow;
            bool visualClock=render && !follow;
            if(visualClock!=liveDirect){
                liveDirect=visualClock;
                if(visualClock)CompositionTarget.Rendering+=LiveDirectFrame;
                else CompositionTarget.Rendering-=LiveDirectFrame;
            }
            if(render)next=null;
            bool cheapPoll=direct!=null && next!=null && next!=frames && !GlassQuality.Light;
            if(cheapPoll)next=frames;
            bool resting=cheapPoll && Stopwatch.GetTimestamp()-lastMaterialChange>Stopwatch.Frequency*2;
            var interval=cheapPoll ? (resting ? DirectRest : DirectIdle) : GlassQuality.Light ? TimeSpan.FromMilliseconds(32) : ActiveInterval;
            if(frames.Interval!=interval)frames.Interval=interval;
            if(frameClock==next)return;
            if(frameClock!=null)
            {
                frameClock.Tick-=OnFrame;
                if(frameClock==frames || --idleUsers==0)frameClock.Stop();
            }
            frameClock=next;
            if(next==null)return;
            if(next!=frames)idleUsers++;
            next.Tick+=OnFrame;
            next.Start();
        }
        void LiveDirectFrame(object sender,EventArgs e)
        {
            long stamp=((RenderingEventArgs)e).RenderingTime.Ticks;
            if(stamp==directStamp || !liveDirect)return;
            directStamp=stamp;
            OnFrame(null,e);
        }
        void OnFrame(object sender,EventArgs e)
        {
            if(sender!=frameClock || closing || dragFrames)return;
            // SizeChanged drives the actual visual frames and requests their shared
            // backing tile. A second timer pass between two layout frames is redundant.
            if(revealed && !pressed && !dragging && body.VisibleBounds.Size!=body.Target && !resizeTile.IsEmpty)return;
            if(revealed && !pressed && !dragging && glass!=null && steadyViewport==body.VisibleBounds &&
                body.VisibleBounds.Size==body.Target)
                glass.Poll();
            else RefreshGlass();
        }
        bool QuietBackdrop(long now)
        {
            // Duplicate frames between video frames are normal. Keep the live cadence
            // through short gaps, then switch to the shared idle timer.
            return stableFrames>=5 && now-lastMaterialChange>=Stopwatch.Frequency/8;
        }
        void RefreshGlass()
        {
            var visible=body.VisibleBounds;
            int w=(int)Math.Round(visible.Width),h=(int)Math.Round(visible.Height);
            if(glass==null || !firstLayoutReady || closing || captureHide!=null ||
                w<8 || h<8 || host==null || host.IsDisposed || !IsVisible)return;
            var monitor=MonitorFromWindow(host.Handle,2);
            if(sampledMonitor!=IntPtr.Zero && sampledMonitor!=monitor) ResetGlass();
            sampledMonitor=monitor;
            var previous=requestedBounds;
            requestedBounds=SurfacePixels();
            if(requestedBounds.IsEmpty) return;
            var screen=Forms.Screen.FromRectangle(requestedBounds);
            BackdropSampler.UpdatePopupMonitor(backdropHandle,screen.Primary);
            long now=Stopwatch.GetTimestamp();
            bool tracking=dragFrames || (dragging && now-lastDragMove<Stopwatch.Frequency/12);
            var area=requestedBounds;
            if(tracking && revealed)area=DragCaptureArea(area,previous);
            else if(revealed && visible.Size!=body.Target)
            {
                // Capture the whole transition once. Reallocating native capture surfaces
                // for every intermediate dictionary size can stall the UI compositor.
                var needed=Drawing.Rectangle.Union(area,FaceBoundsAtSize(body.Target));
                var monitorBounds=screen.Bounds;
                needed=Drawing.Rectangle.Intersect(needed,monitorBounds);
                if(resizeTile.IsEmpty || !resizeTile.Contains(needed))
                    resizeTile=resizeTile.IsEmpty ? needed : Drawing.Rectangle.Intersect(Drawing.Rectangle.Union(resizeTile,needed),monitorBounds);
                area=resizeTile;
            }
            else
            {
                resizeTile=Drawing.Rectangle.Empty;
                if(revealed)area=Drawing.Rectangle.Intersect(ShadowBounds(area),screen.Bounds);
            }
            steadyViewport=revealed && !tracking && visible.Size==body.Target ? visible : Rect.Empty;
            if(direct!=null && visible.Size!=body.Target)SyncDirect();
            glass.Request(requestedBounds,w,h,area,tracking,
                revealed && visible.Size!=body.Target);
        }
        Drawing.Rectangle DragCaptureArea(Drawing.Rectangle face,Drawing.Rectangle previous)
        {
            var screen=dragMonitor.IsEmpty ? Forms.Screen.FromRectangle(face).Bounds : dragMonitor;
            var guard=face;
            const int guardX=152,guardY=80;
            guard.Inflate(guardX,guardY);
            if(dragTile.Contains(Drawing.Rectangle.Intersect(guard,screen)))return dragTile;
            int dx=previous.IsEmpty ? 0 : face.X-previous.X,dy=previous.IsEmpty ? 0 : face.Y-previous.Y;
            // Keep the filtered native surface the same size across turns. A
            // direction change moves this margin instead of reallocating it.
            // A wider tile lets a whole gesture run on one capture. Retargeting costs a
            // full desktop read, while copying a larger tile is comparatively cheap.
            int padX=Math.Max(360,Math.Min(480,face.Width)),padY=Math.Max(208,Math.Min(280,face.Height));
            var tile=face;
            tile.Inflate(padX,padY);
            int leadX=padX-guardX-16,leadY=padY-guardY-16;
            tile.Offset(Math.Max(-leadX,Math.Min(leadX,dx*6)),Math.Max(-leadY,Math.Min(leadY,dy*6)));
            tile.Width=Math.Min(tile.Width,screen.Width);tile.Height=Math.Min(tile.Height,screen.Height);
            tile.Location=ClampToArea(tile.Location,screen,tile.Width,tile.Height);
            dragTile=tile;
            return tile;
        }
        Drawing.Rectangle ShadowBounds(Drawing.Rectangle face)
        {
            if(face.IsEmpty)return face;
            var dpi=VisualTreeHelper.GetDpi(this);
            face.Inflate((int)Math.Ceiling(24*dpi.DpiScaleX),(int)Math.Ceiling(24*dpi.DpiScaleY));
            return face;
        }
        Drawing.Rectangle SurfacePixels()
        {
            if(host==null || host.IsDisposed || host.CompositionTarget==null)return Drawing.Rectangle.Empty;
            var start=new Drawing.Point();
            if(!ClientToScreen(host.Handle,ref start))return Drawing.Rectangle.Empty;
            // The entry/exit scale belongs to the presented scene. Sample the footprint
            // in desktop coordinates so that the material and its rounding stay registered.
            var rect=body.VisibleBounds;
            rect.Offset(body.Margin.Left,body.Margin.Top);
            var device=host.CompositionTarget.TransformToDevice;
            double sx=device.M11,sy=device.M22;
            int left=start.X+(int)Math.Round(rect.Left*sx), top=start.Y+(int)Math.Round(rect.Top*sy);
            int right=start.X+(int)Math.Round(rect.Right*sx), bottom=start.Y+(int)Math.Round(rect.Bottom*sy);
            return right<=left || bottom<=top ? Drawing.Rectangle.Empty : Drawing.Rectangle.FromLTRB(left,top,right,bottom);
        }
        bool PresentDirect(DesktopDuplication.GlassFrame frame)
        {
            if(closing || !IsVisible || captureHide!=null)return true;
            if(directFailed || host==null || host.IsDisposed)return false;
            if(direct!=null && direct.BoundTo(frame) && revealed && !syncDirect &&
                inkTone==frame.Tone && drawnBounds==frame.Bounds && (materialGuard==null || !materialGuard.IsEnabled)){
                UpdateFrameRate(frame.Changed,frame.Tone,frame.Dark);
                return true;
            }
            try{
                if(direct!=null && direct.SourceDevice!=frame.Device)CloseDirect();
                if(direct==null)direct=new GlassComposition(host.Handle,frame);
                direct.Bind(frame);
                finish.PresentDirect(frame.Tone);
                drawnBounds=frame.Bounds;
                SetInk(frame.Tone);
                RevealMaterial();
                SyncDirect();
                UpdateFrameRate(frame.Changed,frame.Tone,frame.Dark);
                return !directFailed;
            }
            catch(Exception ex){DirectError(ex);return false;}
        }
        void DirectError(Exception ex)
        {
            if(ex is OutOfMemoryException)throw ex;
            GlassStats.Note("DirectComposition: "+ex.Message);
            directFailed=true;
            CloseDirect();
            finish.SetOpaqueMaterial(systemTone);SetInk(systemTone);
        }
        void SyncDirect()
        {
            if(direct==null || host==null || host.IsDisposed || host.CompositionTarget==null)return;
            try{
                var rect=appearanceScale.TransformBounds(body.VisibleBounds);
                rect.Offset(body.Margin.Left,body.Margin.Top);
                direct.Arrange(rect,host.CompositionTarget.TransformToDevice,body.Opacity);
                bool follow=enterClock!=null || closing || captureHide!=null;
                if(follow!=syncDirect){
                    syncDirect=follow;
                    if(follow)CompositionTarget.Rendering+=DirectTick;
                    else CompositionTarget.Rendering-=DirectTick;
                }
            }catch(Exception ex){DirectError(ex);}
        }
        void DirectTick(object sender,EventArgs args){SyncDirect();}
        void CloseDirect()
        {
            if(syncDirect){CompositionTarget.Rendering-=DirectTick;syncDirect=false;}
            if(direct!=null){direct.Dispose();direct=null;}
        }
        void PresentGlass(Drawing.Rectangle sampled, int w, int h, LiquidLens lens, bool changed)
        {
            // A mouse packet can arrive while the last frame was being drawn.
            // Rejecting every such frame starves fast drags. The renderer serializes
            // results, rejects old displays, and submits the newest crop next.
            if(closing || !IsVisible || captureHide!=null || (!dragFrames && body.VisibleBounds.Size==body.Target &&
                (sampled!=requestedBounds || w!=(int)Math.Round(body.VisibleBounds.Width) ||
                 h!=(int)Math.Round(body.VisibleBounds.Height))))
            {
                needsUpload = true;
                return;
            }
            // Allocate for the end of the current animation, rather than a maximally expanded dictionary.
            int targetW=(Math.Max(w,(int)Math.Ceiling(body.Target.Width))+31)/32*32;
            int targetH=(Math.Max(h,(int)Math.Ceiling(body.Target.Height))+31)/32*32;
            bool resized=glassImage==null || glassImage.PixelWidth<w || glassImage.PixelHeight<h ||
                (body.VisibleBounds.Size==body.Target && (long)glassImage.PixelWidth*glassImage.PixelHeight>4L*targetW*targetH);
            if(resized)glassImage=new WriteableBitmap(targetW,targetH,96,96,PixelFormats.Pbgra32,null);
            if(changed || resized || needsUpload)
            {
                // Let the compositor finish its existing frame without stalling input.
                bool tryUpload=!resized;
                if(tryUpload && !glassImage.TryLock(new Duration(TimeSpan.Zero)))
                {
                    needsUpload=true;
                    GlassStats.LockMiss();
                    if(!dragFrames)SetFrameClock(frames);
                    return;
                }
                long uploadStart=GlassStats.Now;
                try { glassImage.WritePixels(new Int32Rect(0,0,w,h),lens.Pixels,w*4,0); }
                finally { if(tryUpload)glassImage.Unlock(); }
                GlassStats.Upload(uploadStart);
            }
            needsUpload=false;
            CloseDirect();
            UpdateFrameRate(changed,lens.Tone,lens.Dark);
            finish.Present(glassImage,w,h,lens.Tone);
            drawnBounds=sampled;
            SetInk(lens.Tone);
            RevealMaterial();
        }
        void UpdateFrameRate(bool changed,double tone,bool dark)
        {
            if (!dragFrames)
            {
                long lastGlassFrame=Stopwatch.GetTimestamp();
                if(changed)lastMaterialChange=lastGlassFrame;
                stableFrames = changed ? 0 : Math.Min(5, stableFrames + 1);
                bool changingTone=tone!=(dark ? 1 : 0);
                SetFrameClock(!changingTone && QuietBackdrop(lastGlassFrame) ? IdleClock : frames,true);
            }
        }
        void RevealMaterial()
        {
            if(materialGuard!=null)materialGuard.Stop();
            if(revealed || closing || !IsVisible)return;
            revealed=true;
            finish.StartGlint();
            if(motion)
            {
                PrepareAppearanceScale();
                enterClock=BubbleGlass.AnimateIn(body,appearanceScale,delegate(object clock,EventArgs args) {
                    if(ReferenceEquals(enterClock,clock))ResetAppearance(1);
                });
            }
            else body.Opacity=1;
            inputHost.AcceptInput(true);
        }
        void PrepareAppearanceScale()
        {
            var bounds=body.VisibleBounds;
            var origin=body.TranslatePoint(new Point(),inputHost);
            appearanceScale.CenterX=bounds.X+bounds.Width*.5;
            appearanceScale.CenterY=bounds.Y+bounds.Height*.5;
            inputHost.SetAppearanceScale(appearanceScale,origin);
        }
        void ResetAppearance(double opacity)
        {
            body.Opacity=opacity;
            body.BeginAnimation(OpacityProperty,null);
            enterClock=null;
            appearanceScale.ScaleX=appearanceScale.ScaleY=1;
            appearanceScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,null);
            appearanceScale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,null);
            inputHost.SetAppearanceScale(null,new Point());
        }
        void CancelLookup()
        {
            CancelMorph();
            CancelExample();
            ResetGrammar();
            var operation=lookup;
            lookup=null;
            if(operation!=null) operation.Cancel();
        }
        void SetExpanded(bool value)
        {
            CancelMorph();
            CancelExample();
            morphPanel=null;
            bool changed=expanded!=value;
            expanded=value;
            chevron.RenderTransformOrigin=new Point(.5,.5);
            var turn=chevron.RenderTransform as RotateTransform;
            if(turn==null)chevron.RenderTransform=turn=new RotateTransform();
            if(changed)
            {
                double from=turn.Angle,to=value ? 180 : 0;
                turn.BeginAnimation(RotateTransform.AngleProperty,null);
                turn.Angle=to;
                if(dictionary.IsVisible && CanAnimateContent)
                    turn.BeginAnimation(RotateTransform.AngleProperty,ContentTween(from,to,150,EasingMode.EaseOut));
            }
            string name=value ? "收起单词释义" : "展开单词释义";
            dictionary.ToolTip=name;
            System.Windows.Automation.AutomationProperties.SetName(dictionary,name);
            definitions.Children.Clear();
            definitions.RowDefinitions.Clear();
            detailScroll.Visibility=Visibility.Collapsed;
        }
        public void Display(Reading source,string usage,bool regenerated=false)
        {
            CancelLookup();
            if(regenerated || reading!=source){speech.StopFor(this);CancelPractice();}
            reading=source;
            UpdatePractice();
            compactUsage=usage;
            SetExpanded(false);
            dictionary.Visibility=source.DictionaryWord!=null ? Visibility.Visible : Visibility.Collapsed;
            OfferGrammar(source);
            ShowText(source.Result.Plain,source.Result.ipa,usage,true);
            OpenFamilyEntryWhenReady();
        }
        public void DisplayMessage(string message)
        {
            ResetReading();
            ShowText(message,null,null,false);
        }
        public void ShowLoading()
        {
            ResetReading();
            ShowText(null,null,null,false,true);
        }
        void ResetReading()
        {
            CancelLookup();
            speech.StopFor(this);
            reading=null;
            CancelPractice();
            UpdatePractice();
            SetExpanded(false);
            dictionary.Visibility=Visibility.Collapsed;
        }
        void AnimateLoadingDots()
        {
            for(int i=0; i<loadingDots.Children.Count; i++)
            {
                var dot=loadingDots.Children[i];
                if(!loadingDots.IsVisible || !motion || SystemParameters.HighContrast)
                {
                    dot.BeginAnimation(OpacityProperty,null);
                    continue;
                }
                dot.BeginAnimation(OpacityProperty,new DoubleAnimation(1,.32,TimeSpan.FromMilliseconds(520)) {
                    BeginTime=TimeSpan.FromMilliseconds(i*110),AutoReverse=true,
                    RepeatBehavior=RepeatBehavior.Forever,EasingFunction=new SineEase { EasingMode=EasingMode.EaseInOut }
                });
            }
        }
        void TrackHover()
        {
            bool inside=body.IsMouseOver && inputHost.ContainsFace(Mouse.GetPosition(inputHost));
            if(inside==pointerInside)return;
            pointerInside=inside;
            UpdateHoverActions();
        }
        void UpdateHoverActions()
        {
            bool menuOpen=actionMenu!=null && actionMenu.IsOpen;
            FadeAction(readAloud,menuOpen || (compactStatus!=null && compactStatus.Visibility==Visibility.Visible) ||
                (reading!=null && speech.Current==reading));
            FadeAction(moreButton,recording!=null || menuOpen);
            UpdateExampleSpeakers();
        }
        void FadeAction(Button button,bool active)
        {
            bool show=button.Visibility==Visibility.Visible && (pointerInside || active || (keyboardNavigation && button.IsKeyboardFocused));
            if(button.IsHitTestVisible==show)return;
            button.IsHitTestVisible=show;
            double from=button.Opacity,to=show ? 1 : 0;
            button.BeginAnimation(OpacityProperty,null);
            button.Opacity=to;
            if(motion && button.IsVisible && !SystemParameters.HighContrast && from!=to)
                button.BeginAnimation(OpacityProperty,new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(120)){
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop});
        }
        async Task ToggleDictionary(bool more=false,bool manualOpen=false)
        {
            var source=reading;
            if (closing || source==null || source.DictionaryWord==null) return;
            if (expanded && !more) { Display(source,compactUsage); return; }
            if(more && lookup!=null)return;
            if(!more)SetExpanded(true);
            string word=source.DictionaryWord;
            var cached=source.Entry;
            using(var operation=new CancellationTokenSource())
            {
                lookup=operation;
                try
                {
                    bool local=!more && source.FamilyGloss!=null && cached==null;
                    var request=local ? Task.FromResult(new DictionaryEntry{ipa=source.Result.ipa,
                        senses=new[]{new DictionarySense{pos="释义",meaning=source.FamilyGloss}}}) : loadEntry(source,operation.Token);
                    if(!request.IsCompleted && !more) ShowText(word,source.Result.ipa,null,false,notice:"正在生成词条…");
                    var entry=await request;
                    if (lookup!=operation || closing) return;
                    VocabStore.Local.EnrichFromDictionary(word,entry);
                    if(more)SetExpanded(true);
                    var plain=new StringBuilder().AppendLine(word);
                    string headerIpa=AddDictionaryReadings(source,entry,plain);
                    var flows=entry.senses.GroupBy(s=>s.pos,StringComparer.OrdinalIgnoreCase)
                        .Select(group=>AddSenses(plain,group)).ToList();
                    double partWidth=0;
                    foreach(var flow in flows)
                    {
                        flow.Part.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
                        partWidth=Math.Max(partWidth,flow.Part.DesiredSize.Width);
                    }
                    // Pixel-snapped text and layout rounding can need a fraction more than the
                    // unconstrained measurement; round up so the column never forces a wrap.
                    partWidth=Math.Ceiling(partWidth)+1;
                    foreach(var flow in flows)flow.PartWidth=partWidth;
                    OfferMorphology(source,word,manualOpen);
                    if(local)OfferFullDefinition();
                    var area=Forms.Screen.FromPoint(manualOrigin ?? anchor).WorkingArea;
                    double scale=host!=null && !host.IsDisposed && host.CompositionTarget!=null
                        ? host.CompositionTarget.TransformToDevice.M22 : VisualTreeHelper.GetDpi(this).DpiScaleY;
                    detailScroll.MaxHeight=Math.Min(320,Math.Max(80,area.Height/scale-180));
                    detailScroll.Visibility=Visibility.Visible;
                    RevealContent(detailScroll);
                    detailScroll.ScrollToTop();
                    string usage=local || ReferenceEquals(cached,entry)
                        ? Gemini.Usage.LocalReuse(entry.Tokens==null?null:entry.Tokens.ModelId) : entry.Tokens.Label(true);
                    ShowText(word,headerIpa,usage,true);
                    line.ToolTip=null;
                    translationToCopy=plain.ToString().TrimEnd();
                }
                catch(Exception ex)
                {
                    if(lookup!=operation || closing) return;
                    string reason=ex is OperationCanceledException ? "请求超时。" :
                        ex is System.Net.Http.HttpRequestException ? "无法连接当前 API。" : ex.Message;
                    if(more){meterNotice=reason;RefreshMeter();return;}
                    if(source.SecondLanguage=="en")
                    {
                        SetExpanded(true);
                        string headerIpa=AddDictionaryReadings(source,null,null);
                        OfferMorphology(source,word);OfferFullDefinition();
                        detailScroll.Visibility=Visibility.Visible;
                        RevealContent(detailScroll);
                        ShowText(word,headerIpa,null,true,notice:reason+" 可点更多释义重试。");
                        return;
                    }
                    SetExpanded(false);
                    ShowText(source.Result.Plain,source.Result.ipa,compactUsage,true,notice:reason+" 点展开重试。");
                }
                finally { if(lookup==operation)lookup=null; }
            }
        }
        string AddDictionaryReadings(Reading source,DictionaryEntry entry,StringBuilder plain)
        {
            var variants=source.Result.DictionaryReadings();
            string first=entry==null ? source.Result.ipa : entry.ipa;
            if(variants==null)
            {
                if(plain!=null)plain.AppendLine(source.SecondLanguage=="en" ? Pronunciation.EnglishDisplay(first) : first);
                return first;
            }
            for(int i=0;i<variants.Length;i++)
            {
                string label=Pronunciation.FormLabel(source.DictionaryWord,variants[i],source.FirstLanguage);
                if(label==null && entry!=null)entry.ReadingLabels.TryGetValue(variants[i],out label);
                string value=Pronunciation.EnglishDisplay(variants[i])+(label==null ? "" : "  "+label);
                if(plain!=null)plain.AppendLine(value);
                if(i==0){first=value;continue;}
                var other=Label(14);
                other.FontFamily=phonetic.FontFamily;
                other.Foreground=phonetic.Foreground;
                other.Text=value;
                int row=definitions.RowDefinitions.Count;
                definitions.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
                Grid.SetRow(other,row);Grid.SetColumnSpan(other,2);definitions.Children.Add(other);
            }
            return first;
        }
        SenseFlow AddSenses(StringBuilder plain,IGrouping<string,DictionarySense> group)
        {
            int row=definitions.RowDefinitions.Count;
            definitions.RowDefinitions.Add(new RowDefinition { Height=GridLength.Auto });
            double space=row==0 ? 0 : 7;
            var part=Label(13);
            // Long inflection notes wrap within the shared part-of-speech column.
            part.MaxWidth=72;
            part.VerticalAlignment=VerticalAlignment.Top;
            part.HorizontalAlignment=HorizontalAlignment.Left;
            part.Foreground=phonetic.Foreground;
            part.Margin=new Thickness(1,2,12,0);
            int note=group.Key.IndexOfAny(new[]{'(','（'});
            if(note>0)
            {
                string prefix=group.Key.Substring(0,note).TrimEnd();
                part.Inlines.Add(new Run(prefix){FontStyle=UiFonts.PartOfSpeech(prefix)});
                part.Inlines.Add(new LineBreak());
                part.Inlines.Add(new Run(group.Key.Substring(note)){FontSize=12});
            }
            else
            {
                part.FontStyle=UiFonts.PartOfSpeech(group.Key);
                part.Text=group.Key;
                // A plain part of speech ("n.", "conj.") is one token: never let rounding
                // push its full stop onto a second line.
                part.TextWrapping=TextWrapping.NoWrap;
            }
            StackPanel exampleContent;
            var drawer=CreateExampleDrawer(out exampleContent);
            var flow=new SenseFlow(this,drawer,part) { Margin=new Thickness(0,space,2,1) };
            Grid.SetRow(flow,row);Grid.SetColumnSpan(flow,2);
            definitions.Children.Add(flow);
            var meanings=group.SelectMany(sense=>SplitSenseMeanings(sense.meaning)).ToList();
            for(int i=0;i<meanings.Count;i++)
            {
                var glosses=Label(15);
                glosses.LineHeight=22;
                var run=new Run(meanings[i]);
                glosses.Inlines.Add(run);
                if(i+1<meanings.Count)glosses.Inlines.Add(new Run("；"));
                var surface=new SenseSurface(glosses,motion,()=>!closing && expanded && GenerateExample!=null && translationToCopy!=null,ToggleSenseExample);
                surface.AddItem(new SenseItem { Run=run, Pos=group.Key, Meaning=meanings[i], Drawer=drawer, Content=exampleContent, Surface=surface });
                flow.Children.Add(surface);
            }
            plain.Append(group.Key).Append("  ").AppendLine(String.Join("；",group.Select(s=>s.meaning)));
            return flow;
        }
        internal void SetShowTokenUsage(bool value)
        {
            showTokenUsage=value;
            RefreshMeter();
        }
        async Task CopyBubbleText(Func<string,Task<CopySelection.WriteResult>> copy,string piece)
        {
            var original=reading;
            string translation=translationToCopy;
            var result=await copy(piece ?? translation);
            if(closing || !IsVisible || reading!=original || translationToCopy!=translation)return;
            string message=CopySelection.Message(result,piece!=null?"已复制选中文字":"译文已复制");
            if(message==null)return;
            SetMeter(message,false);
            copyFeedback.Stop();copyFeedback.Start();
        }
        void RefreshMeter()
        {
            if(copyFeedback.IsEnabled)return;
            string usage=usageLabel;
            if(showTokenUsage && grammarOpened && grammarResult!=null)
                usage="语法 · "+grammarResult.Meter(true);
            SetMeter(meterNotice ?? (showTokenUsage ? usage : null),meterNotice==null);
        }
        void SetMeter(string text,bool usage)
        {
            meterRow.FitBody=usage;
            meter.Text=text??"";
            meter.Visibility = String.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
        }
        // Reserve one line for usage; only translations, dictionary content and notices set the width.
        sealed class BodyWidthRow : Decorator
        {
            readonly TextBlock label;
            internal BodyWidthRow(TextBlock label) { Child=this.label=label; }
            internal bool FitBody
            {
                get { return label.TextTrimming!=TextTrimming.None; }
                set {
                    if(FitBody==value)return;
                    label.TextWrapping=value ? TextWrapping.NoWrap : TextWrapping.Wrap;
                    label.TextTrimming=value ? TextTrimming.CharacterEllipsis : TextTrimming.None;
                    InvalidateMeasure();
                }
            }
            protected override Size MeasureOverride(Size available)
            {
                if(!FitBody)return base.MeasureOverride(available);
                // Other rows determine the width. Measure at that width only during
                // measure; remeasuring the TextBlock inside arrange restarts layout.
                var measured=base.MeasureOverride(new Size(Math.Min(RenderSize.Width,available.Width),available.Height));
                return new Size(0,measured.Height);
            }
            protected override void OnRenderSizeChanged(SizeChangedInfo change)
            {
                base.OnRenderSizeChanged(change);
                if(change.WidthChanged && FitBody)InvalidateMeasure();
            }
        }
        sealed class InlineActions : StackPanel
        {
            readonly InlineUIContainer slot;
            internal InlineActions()
            {
                Orientation=Orientation.Horizontal;
                slot=new InlineUIContainer(this){BaselineAlignment=BaselineAlignment.Baseline};
            }
            internal static void Place(FrameworkElement child,InlineActions row,int order)
            {
                var previous=child.Parent as InlineActions;
                if(previous==row)return;
                if(previous!=null)previous.Children.Remove(child);
                if(row!=null)row.Children.Insert(Math.Min(order,row.Children.Count),child);
            }
            internal void Fit(TextBlock label,string text)
            {
                var items=Children.Cast<FrameworkElement>();
                Width=items.Sum(b=>b.Width);
                // Reserve the buttons' width once. A zero-advance inline stays with the last
                // glyph, while its actual buttons still render and receive input in that space.
                label.Padding=new Thickness(0,0,Width,0);
                Margin=new Thickness(0,0,-Width,0);
                if(Children.Count==0)
                {
                    if(slot.Parent!=null)label.Inlines.Remove(slot);
                    return;
                }
                var type=new Typeface(label.FontFamily,label.FontStyle,label.FontWeight,label.FontStretch);
                double size=label.FontSize,center=(type.XHeight+type.CapsHeight)*size/4;
                string sample="x";
                for(int i=text.Length-1;i>=0;i--)
                {
                    if(i>0 && Char.IsSurrogatePair(text,i-1))i--;
                    if(!Char.IsLetterOrDigit(text,i))continue;
                    sample=Char.ConvertFromUtf32(Char.ConvertToUtf32(text,i));break;
                }
                var glyph=new FormattedText(sample,label.Language.GetSpecificCulture(),label.FlowDirection,type,
                    size,Brushes.Black,null,TextOptions.GetTextFormattingMode(label),VisualTreeHelper.GetDpi(label).PixelsPerDip);
                var ink=glyph.BuildGeometry(new Point()).Bounds;
                double rise=ink.IsEmpty ? center : glyph.Baseline-ink.Y-ink.Height/2;
                double drift=Math.Max(-size*.045,Math.Min(size*.045,(rise-center)*.45));
                Height=items.Max(b=>b.Height);
                TextBlock.SetBaselineOffset(this,Height/2+center+drift);
                if(slot.Parent==null)label.Inlines.Add(slot);
            }
        }
        void PlaceSummaryActions()
        {
            bool word=dictionary.Visibility==Visibility.Visible;
            bool status=compactPractice && compactStatus.Visibility==Visibility.Visible;
            bool hasIpa=phonetic.Visibility==Visibility.Visible;
            bool grammar=grammarButton.Visibility==Visibility.Visible;
            var row=grammarShowingResult ? grammarControls : status || (hasIpa && (word || compactPractice)) ? phoneticActions : lineActions;
            InlineActions.Place(dictionary,word ? lineActions : null,0);
            InlineActions.Place(grammarButton,grammar ? row : null,0);
            InlineActions.Place(readAloud,readAloud.Visibility==Visibility.Visible ? row : null,grammar || row==lineActions && word ? 1 : 0);
            InlineActions.Place(compactStatus,status ? phoneticActions : null,3);
            lineActions.Fit(line,translationRun.Text);
            phoneticActions.Fit(phonetic,phoneticRun.Text);
            if(grammarShowingResult)grammarControls.Fit(grammarSource,grammarInput.Text);
        }
        bool IsSingleWordTitle(Reading source,string titleText)
        {
            if(source==null || source.Image!=null)return false;
            bool studyLanguage=expanded || (source.Result!=null && source.Result.direction==source.FirstLanguage+"-"+source.SecondLanguage);
            return LanguageRouting.IsSingleWord(titleText,studyLanguage ? source.SecondLanguage : source.FirstLanguage);
        }
        // Words and short phrases read as a heading. Sentences and paragraphs use body text,
        // which fits roughly twice as much into the same scroll height and reads more easily.
        const double HeadlineSize=21,BodySize=16,BodyLineHeight=24;
        static bool IsShortTitle(string text)
        {
            if(String.IsNullOrWhiteSpace(text))return true;
            text=text.Trim();
            if(text.IndexOf('\n')>=0)return false;
            int width=0;
            // Wide (CJK) characters take about twice the advance of Latin letters.
            foreach(char c in text)width+=c>=0x2E80 ? 2 : 1;
            return width<=36;
        }
        void SetTitleStyle(bool headline)
        {
            double size=headline ? HeadlineSize : BodySize;
            if(line.FontSize==size)return;
            line.FontSize=size;
            line.FontWeight=headline ? FontWeights.SemiBold : FontWeights.Normal;
            if(headline)
            {
                line.ClearValue(TextBlock.LineHeightProperty);
                line.ClearValue(TextBlock.LineStackingStrategyProperty);
            }
            else
            {
                line.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
                line.LineHeight=BodyLineHeight;
            }
        }
        void ShowText(string text, string ipa, string usage, bool translated,bool waiting=false,string notice=null)
        {
            if(closing)return;
            CloseActions();
            RestorePracticeText();
            previousTap=false;FinishWordClick(false);
            if(waiting!=(loadingDots.Visibility==Visibility.Visible))
            {
                loadingDots.Visibility=waiting ? Visibility.Visible : Visibility.Collapsed;
                translationText.Visibility=waiting ? Visibility.Collapsed : Visibility.Visible;
                layout.Margin=waiting ? new Thickness(12,5,7,5) : new Thickness(22,13,13,14);
                body.MinWidth=waiting ? 80 : 144;
                if(motion && !waiting && IsVisible)
                    translationText.BeginAnimation(OpacityProperty,new DoubleAnimation(.25,1,TimeSpan.FromMilliseconds(140)) { FillBehavior=FillBehavior.Stop });
            }
            copyFeedback.Stop();
            translationToCopy = translated ? text : null;
            singleWordTitle = translated && IsSingleWordTitle(reading,text);
            SetTitleStyle(waiting || singleWordTitle || ((translated || expanded) && IsShortTitle(text)));
            if(selectedWords!=null){selectedWords.Reset();selectedWords=null;}
            ((WordSurface)translationText.Content).Reset();
            line.ToolTip=null;
            usageLabel = usage;
            meterNotice=notice;
            bool hasIpa=!String.IsNullOrWhiteSpace(ipa);
            phonetic.Visibility=hasIpa?Visibility.Visible:Visibility.Collapsed;
            moreButton.Visibility=waiting ? Visibility.Collapsed : Visibility.Visible;
            UpdateMenuActions();
            translationRun.Text=text??"";
            string fullForm=translated && reading!=null && reading.Result!=null && text==reading.Result.Plain ? reading.Result.expansion : null;
            expansionWords.Reset();
            expansionLine.Text=fullForm??"";
            expansionWords.Visibility=fullForm==null ? Visibility.Collapsed : Visibility.Visible;
            phoneticRun.Text=(reading!=null && reading.SecondLanguage=="en" ? Pronunciation.EnglishDisplay(ipa) : ipa)??"";
            PlaceSummaryActions();
            if(lineActions.Children.Count>0)translationRun.Text=translationRun.Text.TrimEnd();
            if(practiceText!=null && (lastScore!=null || practiceJob!=null))RenderPracticeText(lastScore);
            TrackHover();
            UpdateHoverActions();
            RefreshMeter();
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if(e.Cancel || exitFinished || !motion || !revealed || !IsVisible)return;
            e.Cancel=true;
            Dismiss();
        }
        internal Task HideForCapture()
        {
            if(!IsVisible)return Task.CompletedTask;
            if(captureHide!=null)return captureHide.Task;
            var hidden=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            captureHide=hidden;
            GlassStats.Note("hide "+GetHashCode()+" revealed="+revealed+" closing="+closing+" motion="+motion);
            if(!closing)StartExit();
            // A capture must never wait on an animation that fails to finish.
            var guard=new DispatcherTimer(DispatcherPriority.Normal) {Interval=TimeSpan.FromMilliseconds(400)};
            guard.Tick+=delegate {
                guard.Stop();
                if(captureHide!=hidden)return;
                GlassStats.Note("hide "+GetHashCode()+" forced, visible="+IsVisible);
                if(IsVisible)Hide();
                FinishCaptureHide();
            };
            guard.Start();
            return hidden.Task;
        }
        void FinishCaptureHide()
        {
            var hidden=captureHide;
            captureHide=null;
            if(hidden!=null)GlassStats.Note("hide "+GetHashCode()+" done");
            if(hidden!=null)hidden.TrySetResult(true);
        }
        void Dismiss()
        {
            if(closing)return;
            closing=true;CancelPractice();CancelLookup();
            if(captureHide==null)StartExit();
        }
        void StartExit()
        {
            CloseActions();
            previousTap=false;FinishWordClick(false);
            EndPointer();
            if(body.IsMouseCaptured)body.ReleaseMouseCapture();
            inputHost.AcceptInput(false);
            SetFrameClock(null);finish.StopGlint();
            if(!motion || !revealed){FinishExit();return;}
            if(enterClock==null)PrepareAppearanceScale();
            enterClock=null;
            BubbleGlass.AnimateOut(body,appearanceScale,delegate {if(IsVisible)FinishExit();});
            SyncDirect();
        }
        void FinishExit()
        {
            if(closing){exitFinished=true;Close();}
            else Hide();
        }
    }
}
