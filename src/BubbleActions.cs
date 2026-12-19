using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Drawing=System.Drawing;
using Forms=System.Windows.Forms;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        internal Func<Task> Regenerate;
        Popup actionMenu;
        Button practiceButton,regenerateAction,copyAction,starAction;
        const double ActionButtonSize=28,ActionPadding=6;
        Drawing.Rectangle compactPracticeAnchor;
        System.Windows.Shapes.Path microphone,loadingRing,starGlyph;
        readonly ScaleTransform starPop=new ScaleTransform(1,1);
        static readonly SolidColorBrush StarGold=CreateFrozen(Color.FromRgb(0xF4,0xB8,0x3A));
        static SolidColorBrush CreateFrozen(Color c){var b=new SolidColorBrush(c);b.Freeze();return b;}
        System.Windows.Shapes.Rectangle recordingStop;
        readonly RotateTransform practiceRotation=new RotateTransform();
        static readonly TimeSpan MinimumStartupRing=TimeSpan.FromMilliseconds(320);
        bool holdStartupRing;
        // A download or scoring message temporarily replaces the practice button's name.
        string practiceNotice;
        TimeSpan? firstStartupRingFrame;
        readonly SolidColorBrush actionInk=LiveInk();
        BubbleGlass actionFinish;
        Grid actionBody;
        readonly ScaleTransform actionScale=new ScaleTransform();
        AnimationClock actionEnter;
        Drawing.Rectangle actionBounds;
        long actionLastChange;
        bool actionNeedsUpload;
        bool actionRevealed;
        GlassRenderer actionGlass;
        WriteableBitmap actionImage;
        IntPtr actionHandle;
        bool referencePressed;
        [StructLayout(LayoutKind.Sequential)]
        struct MenuWindowRect { public int Left,Top,Right,Bottom; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out MenuWindowRect bounds);
        DispatcherTimer actionFrames;
        bool requestBusy;

        sealed class ActionPopup : Popup
        {
            readonly Action dismissing;
            internal ActionPopup(Action dismissing){this.dismissing=dismissing;}
            protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
            {
                base.OnPropertyChanged(e);
                // Outside clicks and loss of capture clear IsOpen inside WPF, bypassing CloseActions.
                if(e.Property==IsOpenProperty && !(bool)e.NewValue && dismissing!=null)dismissing();
            }
        }
        Button ActionIcon(System.Windows.Shapes.Path icon,string name,FrameworkElement artwork=null)
        {
            icon.Stroke=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : actionInk;
            var button=IconButton(icon,name,artwork:artwork);
            // Show the name above the toolbar after a short dwell, away from the bubble's glass.
            button.ToolTip=name;
            ToolTipService.SetPlacement(button,PlacementMode.Top);
            ToolTipService.SetVerticalOffset(button,-4);
            ToolTipService.SetInitialShowDelay(button,400);
            ToolTipService.SetShowOnDisabled(button,true);
            button.Width=ActionButtonSize;button.Height=ActionButtonSize;
            button.IsEnabledChanged+=delegate {button.Opacity=button.IsEnabled ? 1 : .36;};
            return button;
        }
        Button CreatePracticeButton()
        {
            var artwork=new Grid {Width=12,Height=12};
            microphone=Glyph("M4,3 A2,2 0 0 1 8,3 L8,6 A2,2 0 0 1 4,6 Z M2,5.5 Q2,9.5 6,9.5 Q10,9.5 10,5.5 M6,9.5 V11.5 M4,11.5 H8");
            var button=ActionIcon(microphone,"录音跟读",artwork);
            // The round caps leave about a quarter-turn of daylight between the arc ends.
            loadingRing=Glyph("M6,1.1 A4.9,4.9 0 1 1 1.40,7.68");
            loadingRing.Stroke=microphone.Stroke;
            loadingRing.StrokeThickness=1.7;
            loadingRing.RenderTransformOrigin=new Point(.5,.5);
            loadingRing.RenderTransform=practiceRotation;
            loadingRing.OpacityMask=new LinearGradientBrush(Color.FromArgb(105,0,0,0),Colors.Black,
                new Point(0,.8),new Point(1,.2));
            recordingStop=new System.Windows.Shapes.Rectangle {Width=10,Height=10,RadiusX=2,RadiusY=2,Fill=microphone.Stroke};
            loadingRing.Visibility=recordingStop.Visibility=Visibility.Collapsed;
            artwork.Children.Add(microphone);artwork.Children.Add(loadingRing);artwork.Children.Add(recordingStop);
            return button;
        }
        void ToggleActions(Func<string,Task<CopySelection.WriteResult>> copy)
        {
            if(closing || !IsVisible)return;
            if(actionMenu==null)
            {
                var tools=new Grid {Margin=new Thickness(ActionPadding,2,ActionPadding,2)};
                for(int i=0;i<4;i++)tools.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
                practiceButton=CreatePracticeButton();
                regenerateAction=ActionIcon(Glyph("M10.4,5 A4.4,4.4 0 1 0 10,8 M10.4,1.8 V5.2 H7"),"重新生成");
                copyAction=ActionIcon(Glyph("M3.5,8.5 H2 Q1.5,8.5 1.5,8 V2 Q1.5,1.5 2,1.5 H7 Q7.5,1.5 7.5,2 V3 M4.5,4 H10 Q10.5,4 10.5,4.5 V10 Q10.5,10.5 10,10.5 H4.5 Q4,10.5 4,10 V4.5 Q4,4 4.5,4 Z"),"复制");
                starGlyph=Glyph("M6,1.2 L7.45,4.15 L10.7,4.62 L8.35,6.9 L8.9,10.15 L6,8.62 L3.1,10.15 L3.65,6.9 L1.3,4.62 L4.55,4.15 Z");
                starGlyph.RenderTransformOrigin=new Point(.5,.5);
                starGlyph.RenderTransform=starPop;
                starAction=ActionIcon(starGlyph,"收藏到生词本");
                tools.Children.Add(practiceButton);tools.Children.Add(regenerateAction);tools.Children.Add(copyAction);tools.Children.Add(starAction);
                Grid.SetColumn(regenerateAction,1);Grid.SetColumn(copyAction,2);Grid.SetColumn(starAction,3);
                practiceButton.Click+=delegate {TogglePractice();};
                regenerateAction.Click+=async delegate {CloseActions();if(!requestBusy && Regenerate!=null)await Regenerate();};
                copyAction.Click+=async delegate {
                    CloseActions();
                    if(translationToCopy!=null && copy!=null)await CopyBubbleText(copy,null);
                };
                starAction.Click+=delegate {ToggleStarWord();};
                var pane=new Grid();
                actionBody=new Grid {Margin=BubbleGlass.FrameMargin,Opacity=0,RenderTransform=actionScale,
                    RenderTransformOrigin=new Point(.5,.5)};
                actionFinish=new BubbleGlass(transparency,motion && !GlassQuality.Light);
                actionBody.Children.Add(actionFinish);actionBody.Children.Add(tools);
                actionBody.SizeChanged+=delegate {UpdateMenuAnchor(null,EventArgs.Empty);};
                actionBody.MouseMove+=delegate(object sender,MouseEventArgs e) {
                    if(actionBody.ActualWidth>0)actionFinish.TrackPointer(e.GetPosition(actionBody).X/actionBody.ActualWidth);
                };
                pane.Children.Add(actionBody);
                actionMenu=new ActionPopup(AnimateActionsOut) {Placement=PlacementMode.Top,PlacementTarget=moreButton,AllowsTransparency=true,
                    StaysOpen=false,Child=pane};
                KeyboardNavigation.SetTabNavigation(tools,KeyboardNavigationMode.Cycle);
                pane.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                    if(e.Key==Key.Escape)
                    {
                        CloseActions();
                        if(practiceJob!=null)CancelPractice(false);
                        moreButton.Focus();e.Handled=true;return;
                    }
                    if(e.Key!=Key.Left && e.Key!=Key.Right)return;
                    var items=tools.Children.OfType<Button>().Where(item=>item.IsVisible && item.IsEnabled).OrderBy(Grid.GetColumn).ToArray();
                    if(items.Length==0)return;
                    int at=Array.FindIndex(items,item=>item.IsKeyboardFocused);
                    int next=at<0 ? 0 : (at+items.Length+(e.Key==Key.Right ? 1 : -1))%items.Length;
                    items[next].Focus();e.Handled=true;
                };
                PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                    if(e.Key==Key.Escape && actionMenu.IsOpen){CloseActions();e.Handled=true;}
                };
                actionMenu.Opened+=delegate {
                    var source=PresentationSource.FromVisual(actionBody) as HwndSource;
                    actionMenu.PopupAnimation=motion ? PopupAnimation.Fade : PopupAnimation.None;
                    if(source!=null)
                    {
                        InputManager.Current.PreProcessInput+=DismissFromAnchor;
                        ComponentDispatcher.ThreadFilterMessage+=ReferenceMouseMessage;
                        actionHandle=source.Handle;
                        source.AddHook(MenuWindowMessage);
                        body.LayoutUpdated+=UpdateMenuAnchor;
                        LocationChanged+=UpdateMenuAnchor;
                        UpdateMenuAnchor(null,EventArgs.Empty);
                        StartActionGlass();
                    }
                    RevealActions();
                    if(practicePhase==PracticePhase.Preparing)BeginStartupRing();
                    if(keyboardNavigation)tools.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
                    UpdateMenuActions();
                };
                actionMenu.Closed+=delegate {ReleaseActionWindow();UpdateMenuActions();};
            }
            if(actionMenu.IsOpen){CloseActions();return;}
            // Reopening can cancel WPF's pending Closed event.
            ReleaseActionWindow();
            actionMenu.PopupAnimation=PopupAnimation.None;
            UpdateMenuActions();
            // A missed desktop frame must never hide the controls or block input.
            double tone=inkTone<0 ? systemTone : inkTone;
            actionFinish.SetOpaqueMaterial(tone);
            SetActionInk(tone);
            actionMenu.IsOpen=true;
        }
        void SetActionInk(double tone)
        {
            var color=IconInk(tone);
            if(actionInk.Color!=color)actionInk.Color=color;
        }
        void StartActionGlass()
        {
            BackdropSampler.RegisterPopup(actionHandle,false);
            if(!actionBounds.IsEmpty)BackdropSampler.UpdatePopupMonitor(actionHandle,Forms.Screen.FromRectangle(actionBounds).Primary);
            if(!transparency)return;
            actionGlass=new GlassRenderer(motion && !GlassQuality.Light,RefreshActionGlass,PresentActionGlass);
            if(actionFrames==null)
            {
                actionFrames=new DispatcherTimer(DispatcherPriority.Input);
                actionFrames.Tick+=delegate {RefreshActionGlass();};
            }
            actionFrames.Interval=ActiveInterval;actionFrames.Start();
        }
        void RefreshActionGlass()
        {
            if(actionGlass==null || !actionMenu.IsOpen || actionBounds.IsEmpty)return;
            var size=actionBody.RenderSize;
            var area=Drawing.Rectangle.Intersect(ShadowBounds(actionBounds),Forms.Screen.FromRectangle(actionBounds).Bounds);
            actionGlass.Request(actionBounds,(int)Math.Round(size.Width),(int)Math.Round(size.Height),area);
        }
        void PresentActionGlass(Drawing.Rectangle sampled,int w,int h,LiquidLens lens,bool changed)
        {
            if(!actionMenu.IsOpen || actionGlass==null || actionBounds!=sampled)return;
            long now=Stopwatch.GetTimestamp();
            bool resized=actionImage==null || actionImage.PixelWidth!=w || actionImage.PixelHeight!=h;
            if(resized)
            {
                actionImage=new WriteableBitmap(w,h,96,96,PixelFormats.Pbgra32,null);
                changed=true;
            }
            if(changed || actionNeedsUpload)
            {
                if(!resized && !actionImage.TryLock(new Duration(TimeSpan.Zero)))
                {
                    actionNeedsUpload=true;
                    actionFrames.Interval=ActiveInterval;
                    return;
                }
                try {actionImage.WritePixels(new Int32Rect(0,0,w,h),lens.Pixels,w*4,0);}
                finally {if(!resized)actionImage.Unlock();}
                actionNeedsUpload=false;actionLastChange=now;
            }
            actionFinish.Present(actionImage,w,h,lens.Tone);
            SetActionInk(lens.Tone);
            var interval=lens.Tone==(lens.Dark ? 1 : 0) && now-actionLastChange>Stopwatch.Frequency/8 ? IdleInterval : ActiveInterval;
            if(actionFrames.Interval!=interval)actionFrames.Interval=interval;
        }
        void RevealActions()
        {
            if(actionRevealed || !actionMenu.IsOpen)return;
            actionRevealed=true;
            actionFinish.StartGlint();
            actionBody.Opacity=1;
            if(motion)actionEnter=BubbleGlass.AnimateIn(actionBody,actionScale,delegate(object clock,EventArgs e) {
                if(ReferenceEquals(clock,actionEnter))ResetActionAnimation();
            });
        }
        void ResetActionAnimation()
        {
            actionEnter=null;
            actionScale.ScaleX=actionScale.ScaleY=1;
            actionScale.ApplyAnimationClock(ScaleTransform.ScaleXProperty,null);
            actionScale.ApplyAnimationClock(ScaleTransform.ScaleYProperty,null);
            actionBody.BeginAnimation(OpacityProperty,null);
        }
        void AnimateActionsOut()
        {
            InputManager.Current.PreProcessInput-=DismissFromAnchor;
            ComponentDispatcher.ThreadFilterMessage-=ReferenceMouseMessage;
            referencePressed=false;
            EndStartupRing();
            if(!motion || !actionRevealed || actionHandle==IntPtr.Zero)return;
            actionEnter=null;
            actionFinish.StopGlint();
            BubbleGlass.AnimateOut(actionBody,actionScale,null,true);
        }
        void ReferenceMouseMessage(ref MSG message,ref bool handled)
        {
            // StaysOpen=false captures clicks for native outside-dismiss. Route just the speaker
            // gesture before WPF dismisses the popup, leaving every other outside click alone.
            if(handled || !actionMenu.IsOpen || host==null || host.IsDisposed ||
                (message.hwnd!=actionHandle && message.hwnd!=host.Handle))return;
            bool down=message.message==0x0201 || message.message==0x0203;
            if(!down && (message.message!=0x0202 || !referencePressed))return;
            long coordinates=message.lParam.ToInt64();
            var screen=new Drawing.Point(unchecked((short)coordinates),unchecked((short)(coordinates>>16)));
            bool hit=ClientToScreen(message.hwnd,ref screen) && readAloud.IsVisible && readAloud.IsEnabled && Native.WindowFromPoint(screen)==host.Handle &&
                new Rect(readAloud.RenderSize).Contains(readAloud.PointFromScreen(new Point(screen.X,screen.Y)));
            if(down)
            {
                referencePressed=hit;
                if(hit)handled=true;
                return;
            }
            referencePressed=false;
            handled=true;
            if(hit)readAloud.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,readAloud));
        }
        void DismissFromAnchor(object sender,PreProcessInputEventArgs e)
        {
            var press=e.StagingItem.Input as MouseButtonEventArgs;
            if(press==null || press.RoutedEvent!=Mouse.PreviewMouseDownEvent || press.ChangedButton!=MouseButton.Left ||
                closing || !actionMenu.IsOpen || !moreButton.IsVisible || host==null || host.IsDisposed ||
                PresentationSource.FromVisual(moreButton)==null)return;
            var local=press.GetPosition(moreButton);
            if(!new Rect(moreButton.RenderSize).Contains(local))return;
            var screen=moreButton.PointToScreen(local);
            if(Native.WindowFromPoint(new Drawing.Point((int)Math.Round(screen.X),(int)Math.Round(screen.Y)))!=host.Handle)return;
            // The captured popup normally dismisses on down, then the anchor receives a click on up.
            // Consume this down as the toggle gesture while the popup still owns capture.
            press.Handled=true;e.Cancel();
            CloseActions();
        }
        void ReleaseActionWindow()
        {
            InputManager.Current.PreProcessInput-=DismissFromAnchor;
            ComponentDispatcher.ThreadFilterMessage-=ReferenceMouseMessage;
            referencePressed=false;
            if(actionBody==null)return;
            compactPracticeAnchor=Drawing.Rectangle.Empty;
            body.LayoutUpdated-=UpdateMenuAnchor;
            LocationChanged-=UpdateMenuAnchor;
            if(actionHandle!=IntPtr.Zero)
            {
                var source=HwndSource.FromHwnd(actionHandle);
                if(source!=null && !source.IsDisposed)source.RemoveHook(MenuWindowMessage);
            }
            StopActionGlass();
        }
        void StopActionGlass()
        {
            if(actionFrames!=null)actionFrames.Stop();
            if(actionGlass!=null){actionGlass.Dispose();actionGlass=null;}
            BackdropSampler.UnregisterPopup(actionHandle);actionHandle=IntPtr.Zero;
            actionFinish.StopGlint();
            ResetActionAnimation();
            actionBody.Opacity=0;actionRevealed=false;actionBounds=Drawing.Rectangle.Empty;
            actionImage=null;actionFinish.Surface.Material=null;
        }
        void UpdateMenuActions()
        {
            bool playing=reading!=null && speech.Current==reading;
            speaker.Data=playing ? StopShape : SpeakerShape;
            string speak=SpeechPlayback.TextFor(reading);
            readAloud.Visibility=String.IsNullOrWhiteSpace(speak) ? Visibility.Collapsed : Visibility.Visible;
            string label=playing ? "停止朗读" :
                reading!=null && reading.Result!=null && speak!=reading.Result.Plain ? "朗读原文" : "朗读";
            readAloud.ToolTip=label;AutomationProperties.SetName(readAloud,label);
            UpdateHoverActions();
            if(actionMenu==null)return;
            UpdatePracticeButton();
            regenerateAction.IsEnabled=Regenerate!=null && !requestBusy;
            copyAction.IsEnabled=translationToCopy!=null;
            UpdateStarButton();
        }
        bool CanStarWord()
        {
            return reading!=null && reading.VocabularyText!=null;
        }
        void UpdateStarButton()
        {
            if(starAction==null)return;
            bool allowed=CanStarWord();
            starAction.Visibility=allowed ? Visibility.Visible : Visibility.Collapsed;
            if(!allowed)return;
            bool starred;
            try { starred=VocabStore.Local.Contains(reading.VocabularyText); }
            catch(StudyStorageException ex){starAction.ToolTip=ex.Message;starGlyph.Fill=Brushes.Transparent;return;}
            if(starred)
            {
                var brush=SystemParameters.HighContrast ? SystemColors.HighlightBrush : StarGold;
                starGlyph.Fill=brush;
                starGlyph.Stroke=brush;
            }
            else
            {
                starGlyph.Fill=Brushes.Transparent;
                starGlyph.Stroke=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : actionInk;
            }
            string name=starred ? "已收藏 · 点击取消" : "收藏到生词本";
            starAction.ToolTip=name;
            AutomationProperties.SetName(starAction,name);
        }
        void ToggleStarWord()
        {
            if(!CanStarWord())return;
            bool added;
            try { added=VocabStore.Local.ToggleFromReading(reading); }
            catch(StudyStorageException)
            {
                SetMeter("生词本读写失败，请重试",false);
                copyFeedback.Stop();copyFeedback.Start();
                return;
            }
            UpdateStarButton();
            if(motion)
            {
                var pop=new DoubleAnimationUsingKeyFrames { Duration=TimeSpan.FromMilliseconds(220) };
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1.28,KeyTime.FromPercent(.45),new QuadraticEase { EasingMode=EasingMode.EaseOut }));
                pop.KeyFrames.Add(new EasingDoubleKeyFrame(1,KeyTime.FromPercent(1),new QuadraticEase { EasingMode=EasingMode.EaseInOut }));
                starPop.BeginAnimation(ScaleTransform.ScaleXProperty,pop);
                starPop.BeginAnimation(ScaleTransform.ScaleYProperty,pop);
            }
            SetMeter(added ? "已收藏到生词本" : "已从生词本移除",false);
            copyFeedback.Stop();copyFeedback.Start();
        }
        void UpdatePracticeButton()
        {
            bool loading=holdStartupRing || practicePhase==PracticePhase.Preparing || practicePhase==PracticePhase.Scoring;
            microphone.Visibility=practicePhase==PracticePhase.Idle ? Visibility.Visible : Visibility.Collapsed;
            loadingRing.Visibility=loading ? Visibility.Visible : Visibility.Collapsed;
            recordingStop.Visibility=practicePhase==PracticePhase.Recording && !loading ? Visibility.Visible : Visibility.Collapsed;
            bool spin=loading && motion && actionMenu.IsOpen;
            if(spin!=practiceRotation.HasAnimatedProperties)
                practiceRotation.BeginAnimation(RotateTransform.AngleProperty,spin ? new DoubleAnimation(0,360,TimeSpan.FromMilliseconds(800))
                    {RepeatBehavior=RepeatBehavior.Forever} : null);
            string name="录音跟读";
            if(practicePhase==PracticePhase.Preparing)name="取消准备录音";
            if(practicePhase==PracticePhase.Recording)name="结束录音并评分";
            if(practicePhase==PracticePhase.Scoring)name="取消评分";
            AutomationProperties.SetName(practiceButton,name);
            practiceButton.ToolTip=practiceNotice ?? name;
            practiceButton.IsEnabled=practiceText!=null && (practiceJob==null || !practiceJob.IsCancellationRequested);
        }
        void BeginStartupRing()
        {
            if(holdStartupRing || actionMenu==null || !actionMenu.IsOpen)return;
            holdStartupRing=true;
            CompositionTarget.Rendering+=OnStartupRingFrame;
        }
        void OnStartupRingFrame(object sender,EventArgs e)
        {
            if(!actionMenu.IsOpen || !IsVisible){EndStartupRing();return;}
            if(!actionRevealed || actionBody.Opacity<=0 || !loadingRing.IsVisible)return;
            // A fast device can already be recording before WPF draws the first frame.
            // Time the glyph here; device readiness and the stop action remain independent.
            var frame=((RenderingEventArgs)e).RenderingTime;
            if(!firstStartupRingFrame.HasValue)firstStartupRingFrame=frame;
            if(frame-firstStartupRingFrame.Value<MinimumStartupRing)return;
            EndStartupRing();
            UpdatePracticeButton();
        }
        void EndStartupRing()
        {
            if(!holdStartupRing)return;
            CompositionTarget.Rendering-=OnStartupRingFrame;
            firstStartupRingFrame=null;
            holdStartupRing=false;
        }
        internal void SetRequestBusy(bool busy)
        {
            requestBusy=busy;
            UpdateMenuActions();
        }
        internal void ActionNotice(string text)
        {
            meterNotice=text;RefreshMeter();
        }
        void CloseActions()
        {
            if(actionMenu!=null && actionMenu.IsOpen)actionMenu.IsOpen=false;
        }
        IntPtr MenuWindowMessage(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            // Let Windows finish moving or resizing the popup before checking its actual bounds.
            if(msg==0x0047) // WM_WINDOWPOSCHANGED
                Dispatcher.BeginInvoke(DispatcherPriority.Render,new Action(()=>UpdateMenuAnchor(null,EventArgs.Empty)));
            return IntPtr.Zero;
        }
        void UpdateMenuAnchor(object sender,EventArgs e)
        {
            if(actionHandle==IntPtr.Zero || actionMenu==null || !actionMenu.IsOpen || !moreButton.IsVisible || !IsVisible)return;
            var root=actionMenu.Child;
            if(root==null || PresentationSource.FromVisual(root)==null || PresentationSource.FromVisual(moreButton)==null)return;
            var face=ScreenBounds;
            MenuWindowRect window;
            if(face.IsEmpty || !GetWindowRect(actionHandle,out window) || window.Right<=window.Left || window.Bottom<=window.Top)return;
            // Anchor and sample the face in its settled pose. The HWND also contains the shadow margins.
            var inset=VisualTreeHelper.GetOffset(actionBody);
            var top=root.PointToScreen(new Point(inset.X,inset.Y));
            var end=root.PointToScreen(new Point(inset.X+actionBody.ActualWidth,inset.Y+actionBody.ActualHeight));
            var size=new Size(Math.Round(end.X)-Math.Round(top.X),Math.Round(end.Y)-Math.Round(top.Y));
            if(size.Width<=0 || size.Height<=0)return;
            var center=moreButton.PointToScreen(new Point(moreButton.ActualWidth/2,moreButton.ActualHeight/2));
            var area=Forms.Screen.FromRectangle(face).WorkingArea;
            var dpi=VisualTreeHelper.GetDpi(root);
            Point pos;
            if(!compactPracticeAnchor.IsEmpty)
                pos=new Point(Math.Max(area.Left,Math.Min(compactPracticeAnchor.Left,area.Right-size.Width)),
                    Math.Max(area.Top,Math.Min(compactPracticeAnchor.Top,area.Bottom-size.Height)));
            else
            {
                var others=Application.Current.Windows.OfType<TranslationBubble>().Where(w=>w!=this && w.IsVisible && !w.closing)
                    .Select(w=>w.OccupiedBounds).ToArray();
                pos=ActionMenuPosition(face,area,others,center.X,size,6*dpi.DpiScaleY);
            }
            int dx=(int)(pos.X-Math.Round(top.X)),dy=(int)(pos.Y-Math.Round(top.Y));
            if((dx!=0 || dy!=0) && !Native.SetWindowPos(actionHandle,IntPtr.Zero,window.Left+dx,window.Top+dy,0,0,0x215))return;
            actionBounds=new Drawing.Rectangle((int)pos.X,(int)pos.Y,(int)size.Width,(int)size.Height);
            BackdropSampler.UpdatePopupMonitor(actionHandle,Forms.Screen.FromRectangle(actionBounds).Primary);
        }
        internal static Point ActionMenuPosition(Drawing.Rectangle face,Drawing.Rectangle area,Drawing.Rectangle[] others,
            double center,Size menu,double gap)
        {
            menu=new Size(Math.Ceiling(menu.Width),Math.Ceiling(menu.Height));
            gap=Math.Round(gap);
            double x=Math.Max(area.Left,Math.Min(Math.Round(center-menu.Width/2),area.Right-menu.Width));
            double above=face.Top-gap-menu.Height,below=face.Bottom+gap;
            var work=new Rect(area.X,area.Y,area.Width,area.Height);
            // Prefer the side with the most visible, unobstructed space. Ties go above.
            Func<double,double> free=y=>{
                var rect=new Rect(x,y,menu.Width,menu.Height);
                rect.Intersect(work);
                if(rect.IsEmpty)return 0;
                double pixels=rect.Width*rect.Height;
                foreach(var other in others)
                {
                    var overlap=Rect.Intersect(rect,new Rect(other.X,other.Y,other.Width,other.Height));
                    if(!overlap.IsEmpty)pixels-=overlap.Width*overlap.Height;
                }
                return pixels;
            };
            bool fitsAbove=above>=area.Top,fitsBelow=below+menu.Height<=area.Bottom;
            bool useAbove=fitsAbove==fitsBelow ? free(above)>=free(below) : fitsAbove;
            double yPos=useAbove ? above : below;
            return new Point(x,Math.Max(area.Top,Math.Min(yPos,area.Bottom-menu.Height)));
        }
    }
}
