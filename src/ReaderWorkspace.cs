using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        static readonly string[] SettingsSections={"Models","Translation","Appearance","Speech","Keys","About"};
        string settingsSection="Models";
        ReaderScroll settingsScroll;
        readonly TranslateTransform sectionPosition=new TranslateTransform();
        Brush frostedDesktop;
        static bool reduceDesktopMotion;

        void WireWorkspace()
        {
            frostedDesktop=(Brush)view.Resources["AppBackdrop"];
            ApplyDesktopAppearance();
            Click("NavHome",delegate {SuspendSettings();ShowHome();});
            Click("ChangeLanguages",delegate {Settings();FocusSetting("Translation","FirstLanguagePicker");});
            Click("EditShortcut",delegate {Settings();FocusSetting("Keys","SelectShortcut");});
            Click("HomeModel",delegate {
                Settings();
                if(choosingProvider && edited!=null)choosingProvider=false;
                UpdateServiceEditor();
                FocusSetting("Models",edited==null?"AddProfile":"ModelId");
                if(edited==null)OpenProviderPicker();
            });
            settingsScroll=new ReaderScroll(Part<ScrollViewer>("SettingsScroll"));
            var rail=Part<Grid>("SectionRail");
            Part<Border>("SectionMark").RenderTransform=sectionPosition;
            rail.SizeChanged+=delegate {PlaceSectionMark(false);};
            rail.IsVisibleChanged+=delegate {
                if(rail.IsVisible)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>PlaceSectionMark(false)));
            };
            foreach(var name in SettingsSections)
            {
                string section=name;
                Part<RadioButton>("Tab"+section).Checked+=delegate {ShowSection(section);};
            }
            Part<RadioButton>("TabModels").IsChecked=true;
            UiSound.Watch(this);
            WireRhineTabs();
            foreach(var name in new[]{"Home","Reader","StudyPanel","RecentPanel","UsagePanel","SettingsPanel"})
                Part<Grid>(name).IsVisibleChanged+=delegate {UpdateWorkspace();};
            SizeChanged+=delegate {FitWorkspace(ActualWidth);};
            Part<Grid>("NavHost").SizeChanged+=delegate {PlaceNavMark(false);};
            FitWorkspace(Width);UpdateWorkspace();
            foreach(var name in new[]{"HomeScroll","Scroll","UsageOverview","RecentDetailScroll"})
            {
                var scroll=new ReaderScroll(Part<ScrollViewer>(name));
                if(name=="Scroll")readerScroll=scroll;
            }
            foreach(var name in new[]{"UsageRows","RecentRecords","ModelChoices"})
                WireListScroll(Part<ListBox>(name));
            foreach(var name in new[]{"EmptySelectionPicker","AutoMorphPicker","ExampleCountPicker","ProfilePicker","ThinkingPicker","FirstLanguagePicker","SecondLanguagePicker",
                "SpeechSource","SpeechRegion","EnglishSpeechVoice","WordSpeechPicker","SpeechKeyProfiles","UsageMonth","GlassPicker","CapturePicker"})
                WirePicker(Part<ComboBox>(name));
            foreach(var name in SettingSwitches)
                WireSwitch(Part<CheckBox>(name));
            WireUiSoundSettings();
            WireDisclosures();
        }

        void WireUiSoundSettings()
        {
            UiSound.Configure(preferences.UiSounds,preferences.UiSoundVolume);
            var toggle=Part<CheckBox>("UiSounds");
            var volume=Part<Slider>("UiSoundVolume");
            var sample=Part<Button>("PreviewUiSound");
            sample.Click+=delegate {UiSound.Preview();};
            toggle.Checked+=delegate {ApplyUiSoundPreview();};
            toggle.Unchecked+=delegate {ApplyUiSoundPreview();};
            volume.ValueChanged+=delegate {ApplyUiSoundPreview();};
            // A drag can produce dozens of value changes. Sample once on release.
            volume.AddHandler(Thumb.DragCompletedEvent,new DragCompletedEventHandler(delegate(object sender,DragCompletedEventArgs e){
                if(!e.Canceled && volume.IsVisible && sample.IsEnabled && e.HorizontalChange!=0)UiSound.PreviewLevel();
            }),true);
        }

        void LoadUiSoundFields()
        {
            Part<CheckBox>("UiSounds").IsChecked=preferences.UiSounds;
            Part<Slider>("UiSoundVolume").Value=preferences.UiSoundVolume;
        }

        void StoreUiSoundFields(Preferences target)
        {
            target.UiSounds=Part<CheckBox>("UiSounds").IsChecked==true;
            target.UiSoundVolume=(int)Math.Round(Part<Slider>("UiSoundVolume").Value);
        }

        void ApplyUiSoundPreview()
        {
            if(!editing || draft==null || Part<Grid>("SettingsPanel").Visibility!=Visibility.Visible)return;
            StoreUiSoundFields(draft);
            Part<Button>("PreviewUiSound").IsEnabled=draft.UiSounds && draft.UiSoundVolume>0;
            UiSound.Configure(draft.UiSounds,draft.UiSoundVolume);
        }

        static void RevealWorkspace(FrameworkElement page,double x,double y)
        {
            if(!WorkspaceMotion)return;
            var offset=new TranslateTransform();
            page.RenderTransform=offset;
            var axis=x==0 ? TranslateTransform.YProperty : TranslateTransform.XProperty;
            offset.BeginAnimation(axis,Transition(x==0?y:x,0,280));
            page.BeginAnimation(OpacityProperty,Transition(.72,1,200));
        }

        static readonly string[] SettingSwitches={"MergeShortcuts","ExpandWords","ShowTokenUsage","DesktopMotion","DesktopGlass","AutoStart","RhineTheme","UiSounds"};

        void RefreshRhineControls()
        {
            ResetRhineTabs();
            if(!RhineActive && Part<Grid>("SectionRail").IsVisible)
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>PlaceSectionMark(false)));
            view.Resources["RhineControlsMotion"]=WorkspaceMotion;
            // Replacing a style on a visible switch does not raise Loaded or Checked.
            foreach(string name in SettingSwitches)PositionSwitch(Part<CheckBox>(name),false);
            PositionSwitch(Part<CheckBox>("WordbookShuffleCheck"),false);
        }

        static void WireSwitch(CheckBox toggle)
        {
            toggle.Loaded+=delegate {PositionSwitch(toggle,false);};
            toggle.IsVisibleChanged+=delegate {if(toggle.IsVisible)PositionSwitch(toggle,false);};
            toggle.Checked+=delegate {PositionSwitch(toggle,true);};
            toggle.Unchecked+=delegate {PositionSwitch(toggle,true);};
        }

        static void PositionSwitch(CheckBox toggle,bool animate)
        {
            // Build the parts even when the settings section is currently collapsed.
            toggle.ApplyTemplate();
            var knob=toggle.Template==null?null:toggle.Template.FindName("Knob",toggle) as System.Windows.Shapes.Shape;
            if(knob==null)return;
            bool on=toggle.IsChecked==true;
            bool square=knob is System.Windows.Shapes.Rectangle;
            animate=animate && toggle.IsVisible && WorkspaceMotion;
            var move=(TranslateTransform)knob.RenderTransform;
            if(move.IsFrozen){move=move.Clone();knob.RenderTransform=move;}
            var track=toggle.Template.FindName("Track",toggle) as Border;
            double travel=track.Width-track.BorderThickness.Left-track.BorderThickness.Right-knob.Margin.Left-knob.Margin.Right-knob.Width;
            double start=move.X, end=on?travel:0;
            move.X=end;
            move.BeginAnimation(TranslateTransform.XProperty,animate?Transition(start,end):null);
            var fill=toggle.Template.FindName("Fill",toggle) as UIElement;
            if(fill!=null)Fade(fill,on?1:0,animate);
            var ink=knob.Fill as SolidColorBrush;
            if(ink==null || ink.IsFrozen){ink=new SolidColorBrush(ink==null?SwitchKnobOff:ink.Color);knob.Fill=ink;}
            var color=square?(on?Color.FromRgb(191,229,38):Color.FromRgb(96,99,93)):(on?Colors.White:SwitchKnobOff);
            Color from=ink.Color;
            ink.Color=color;
            ink.BeginAnimation(SolidColorBrush.ColorProperty,animate && from!=color?new ColorAnimation(from,color,TimeSpan.FromMilliseconds(170)) {
                EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop}:null);
        }

        static readonly Color SwitchKnobOff=Color.FromRgb(121,149,138);
        static void Fade(UIElement element,double to,bool animate)
        {
            double from=element.Opacity;
            element.Opacity=to;
            element.BeginAnimation(OpacityProperty,animate && from!=to?Transition(from,to):null);
        }

        // A disclosure arrow turns over with the same timing as the picker chevrons, and the
        // content it reveals slides down a few pixels while fading in.
        void Disclose(FrameworkElement arrow,FrameworkElement content,bool open,bool animate)
        {
            animate=animate && WorkspaceMotion;
            if(arrow!=null)
            {
                var turn=arrow.RenderTransform as RotateTransform;
                if(turn==null || turn.IsFrozen){turn=turn==null?new RotateTransform():turn.Clone();arrow.RenderTransform=turn;}
                double start=turn.Angle,end=open?180:0;
                turn.Angle=end;
                turn.BeginAnimation(RotateTransform.AngleProperty,animate && start!=end?Transition(start,end):null);
            }
            if(content==null || !open || !animate)return;
            if(RhineActive){
                var fields=content as Panel;
                if(fields!=null)RevealRhineGroup(fields,15);else ExposeRhinePlate(content,10,true);
                return;
            }
            var slide=new TranslateTransform();
            content.RenderTransform=slide;
            slide.BeginAnimation(TranslateTransform.YProperty,Transition(-4,0));
            content.BeginAnimation(OpacityProperty,Transition(0,1));
        }

        void WireDisclosures()
        {
            var details=Part<CheckBox>("ConnectionDetails");
            var fields=Part<StackPanel>("ConnectionFields");
            Action<bool> connection=animate=>{
                details.ApplyTemplate();
                Disclose(details.Template.FindName("Arrow",details) as FrameworkElement,fields,details.IsChecked==true,animate && details.IsVisible);
            };
            details.Loaded+=delegate {connection(false);};
            details.Checked+=delegate {connection(true);};
            details.Unchecked+=delegate {connection(true);};

            var locations=Part<Expander>("RecentLocations");
            Action<bool> expander=animate=>{
                locations.ApplyTemplate();
                var header=locations.Template.FindName("HeaderToggle",locations) as ToggleButton;
                if(header==null)return;
                header.ApplyTemplate();
                Disclose(header.Template.FindName("Arrow",header) as FrameworkElement,
                    locations.Template.FindName("ExpandSite",locations) as FrameworkElement,locations.IsExpanded,animate && locations.IsVisible);
            };
            locations.Loaded+=delegate {expander(false);};
            locations.Expanded+=delegate {expander(true);};
            locations.Collapsed+=delegate {expander(true);};
        }

        ComboBox activePicker;
        void WirePicker(ComboBox picker)
        {
            ReaderScroll scroll=null;
            ScrollViewer attached=null;
            Action rotate=delegate {
                var glyph=picker.Template.FindName("PickerChevron",picker) as FrameworkElement;
                if(glyph==null)return;
                var turn=(RotateTransform)glyph.RenderTransform;
                if(turn.IsFrozen){turn=turn.Clone();glyph.RenderTransform=turn;}
                double start=turn.Angle, end=picker.IsDropDownOpen?180:0;
                turn.Angle=end;
                turn.BeginAnimation(RotateTransform.AngleProperty,WorkspaceMotion?Transition(start,end):null);
            };
            picker.DropDownOpened+=delegate {
                activePicker=picker;
                var viewer=picker.Template.FindName("PickerScroll",picker) as ScrollViewer;
                if(viewer!=null && viewer!=attached){attached=viewer;scroll=new ReaderScroll(viewer);}
                rotate();
                var popup=picker.Template.FindName("PART_Popup",picker) as Popup;
                if(popup!=null && popup.Child!=null && WorkspaceMotion){
                    popup.Child.BeginAnimation(OpacityProperty,Transition(.65,1));
                    var slide=popup.Child.RenderTransform as TranslateTransform;
                    if(slide!=null){
                        if(slide.IsFrozen){slide=slide.Clone();popup.Child.RenderTransform=slide;}
                        slide.BeginAnimation(TranslateTransform.YProperty,Transition(-5,0,180));
                    }
                }
            };
            picker.DropDownClosed+=delegate {if(activePicker==picker)activePicker=null;rotate();};
            picker.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e) {
                if(picker.IsDropDownOpen && scroll!=null)scroll.ScrollWheel(e);
                // Closed pickers keep their selection. A scrollable owner gets first use of the wheel.
                e.Handled=true;
            };
        }

        // WPF already removed the monitor DPI. Share one additional, bounded
        // scale across pages, limited by the shorter axis on split screens.
        // Never derive this from the transformed child or its scroll extent.
        double workspaceScale=1;
        void FitDesktopDensity(double width)
        {
            double height=ActualHeight>0?ActualHeight:Height;
            double extra=Math.Max(0,Math.Min(1,Math.Min((width-1060)/2400,(height-690)/1200)));
            workspaceScale=1+Math.Round(extra,3);
            var content=DesktopZoom(workspaceScale);
            var controls=DesktopZoom(1+extra*.48);
            Part<Grid>("Workspace").LayoutTransform=content;
            Part<Grid>("TrendHost").Height=115+Math.Round(162*extra);
            // The laboratory rail and logo already fit the window independently.
            Part<Border>("Sidebar").LayoutTransform=RhineActive?Transform.Identity:controls;
            Part<Border>("DesktopHeader").LayoutTransform=RhineActive?Transform.Identity:controls;
            ((FrameworkElement)Part<Button>("HideDesktop").Parent).LayoutTransform=controls;
            if(RhineActive && rhineHead!=null){
                R<StackPanel>("HeadControls").LayoutTransform=controls;
                R<StackPanel>("RhineHeading").LayoutTransform=controls;
                Part<Border>("DesktopHeader").Padding=new Thickness(0,0,Math.Ceiling(119*controls.Value.M11),0);
            }
        }

        static Transform DesktopZoom(double scale)
        {
            if(scale<=1)return Transform.Identity;
            var zoom=new ScaleTransform(scale,scale);
            zoom.Freeze();
            return zoom;
        }

        void FitWorkspace(double width)
        {
            FitDesktopDensity(width);
            Part<Button>("HeaderRecent").Visibility=width<485?Visibility.Collapsed:Visibility.Visible;
            bool compact=width<715;
            FitStudySidebar(width, false);
            bool layoutChanged=compact!=Equals(Part<Border>("Sidebar").Tag,"compact");
            Part<Border>("Sidebar").Tag=compact ? "compact" : null;
            foreach(var name in new[]{"NavHome","OpenStudy","OpenRecent","OpenUsage","Config","Pin"})
            {
                var button=Part<Button>(name);
                button.HorizontalContentAlignment=compact ? HorizontalAlignment.Center : name=="OpenStudy" ? HorizontalAlignment.Stretch : HorizontalAlignment.Left;
                button.Padding=compact ? new Thickness() : new Thickness(12,0,12,0);
            }
            Part<Grid>("Workspace").Margin=width<530 ? new Thickness(12,12,10,10) : new Thickness(26,20,22,14);
            // Fit the six tabs as one uninterrupted row even at the minimum width.
            bool tight=width<470;
            foreach(var name in SettingsSections){
                var tab=Part<RadioButton>("Tab"+name);
                tab.Padding=tight?new Thickness(6,6,6,6):new Thickness(10,7,10,7);
                tab.FontSize=tight?13:14;
            }
            var heading=Part<TextBlock>("SettingsHeading");
            heading.FontSize=tight?23:29;
            heading.Margin=new Thickness(0,0,0,tight?6:10);
            Part<TextBlock>("BooksTitle").FontSize=width<530?21:29;
            Part<TextBlock>("BooksTitle").Text=width<480?"词书与计划":"词书与学习计划";
            Part<TextBlock>("RecentHeading").FontSize=width<530?22:29;
            Part<Button>("RecentContinue").Padding=tight?new Thickness(9,5,9,5):new Thickness(12,6,12,6);
            Part<Button>("BackFromRecent").Padding=tight?new Thickness(7,5,7,5):new Thickness(12,6,12,6);
            Part<TextBlock>("RecentDetailTitle").Visibility=width<570?Visibility.Collapsed:Visibility.Visible;
            if(layoutChanged)UpdateStudyBadge();
            Part<Grid>("RhineSwatch").Visibility=width<575?Visibility.Collapsed:Visibility.Visible;
            if(RhineActive)FitRhineShell(width);
        }

        void FitStudySidebar(double width, bool animate)
        {
            var sidebar = Part<Border>("Sidebar");
            bool focused = StudyFocusLayout;
            double target = focused ? 0 : RhineActive ? RhineRailWidth(width) : width < 715 ? 66 : 164;
            if ((double)sidebar.GetAnimationBaseValue(WidthProperty) != target)
            {
                double from = sidebar.Width;
                sidebar.Width = target;
                sidebar.BeginAnimation(WidthProperty, animate ? Transition(from, target, 265) : null);
                Fade(sidebar, focused ? 0 : 1, animate);
            }
            sidebar.IsHitTestVisible = !focused;
            KeyboardNavigation.SetTabNavigation(sidebar, focused ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
            KeyboardNavigation.SetDirectionalNavigation(sidebar, focused ? KeyboardNavigationMode.None : KeyboardNavigationMode.Continue);
        }

        void UpdateWorkspace()
        {
            var area=Part<Grid>("ReadingArea");
            area.Visibility=editing || RecentOpen || UsageOpen || StudyOpen ? Visibility.Collapsed : Visibility.Visible;
            // Closing one panel can briefly expose Home. Resolve the destination
            // once after the command, before WPF lays out and renders the next frame.
            if(navigationQueued)return;
            navigationQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.DataBind,new Action(CommitNavigation));
        }

        bool navigationQueued;
        Grid currentPage;
        static readonly string[] navigationOrder={"NavHome","OpenStudy","OpenRecent","OpenUsage","Config"};
        void CommitNavigation()
        {
            navigationQueued=false;
            if(quitting || Content==null || !IsVisible)return;
            string destination=editing?"SettingsPanel":UsageOpen?"UsagePanel":StudyOpen?"StudyPanel":
                RecentOpen?"RecentPanel":Part<Grid>("Reader").Visibility==Visibility.Visible?"Reader":"Home";
            var page=Part<Grid>(destination);
            string active=editing?"Config":UsageOpen?"OpenUsage":StudyOpen?"OpenStudy":
                RecentOpen || (destination=="Reader" && reading!=workbenchReading)?"OpenRecent":"NavHome";
            if(currentPage==page && navCurrent==active)return;

            if(currentPage!=null && active!=navCurrent && boot==null)UiSound.Gesture(this,"nav");
            int direction=Math.Sign(Array.IndexOf(navigationOrder,active)-Array.IndexOf(navigationOrder,navCurrent));
            bool animate=currentPage!=null && IsLoaded && WorkspaceMotion && WindowState!=WindowState.Minimized;
            foreach(var name in navigationOrder)
                Part<Button>(name).Tag=name==active?"current":null;
            if(currentPage!=page)
            {
                if(currentPage!=null){
                    currentPage.BeginAnimation(OpacityProperty,null);
                    currentPage.RenderTransform=Transform.Identity;
                }
                currentPage=page;
                if(animate && !RhineActive){
                    var shift=new TranslateTransform();
                    page.RenderTransform=shift;
                    if(direction==0)shift.BeginAnimation(TranslateTransform.XProperty,Transition(destination=="Home"?-12:12,0,230));
                    else shift.BeginAnimation(TranslateTransform.YProperty,Transition(14*direction,0,240));
                    page.BeginAnimation(OpacityProperty,Transition(.38,1,190));
                }
            }
            navCurrent=active;
            if(RhineActive){
                LayoutRhineRail(animate);
                UpdateRhineHeader();
                if(animate)RhineScan(direction);
                else if(!rhinePresented)StartRhineOptics();
            }
            PlaceNavMark(animate);
        }

        string navCurrent;
        ReaderScroll readerScroll;
        // One highlight slides between sidebar entries, like the settings tab highlight,
        // instead of each button switching its own background.
        void PlaceNavMark(bool animate)
        {
            if(RhineActive || view==null || navCurrent==null)return;
            var host=Part<Grid>("NavHost");
            var mark=Part<Border>("NavMark");
            var button=Part<Button>(navCurrent);
            if(!button.IsVisible || button.ActualHeight<=0)return;
            var at=button.TranslatePoint(new Point(),host);
            mark.Width=button.ActualWidth;mark.Height=button.ActualHeight;
            var move=mark.RenderTransform as TranslateTransform;
            if(move==null || move.IsFrozen){move=new TranslateTransform();mark.RenderTransform=move;}
            // Layout callbacks should update width without cancelling a slide to the same row.
            if(mark.Opacity>0 && Math.Abs((double)move.GetAnimationBaseValue(TranslateTransform.YProperty)-at.Y)<.5){
                move.X=at.X;
                return;
            }
            double from=move.Y;
            bool slide=animate && mark.Opacity>0 && IsVisible && WorkspaceMotion && Math.Abs(from-at.Y)>.5;
            move.X=at.X;move.Y=at.Y;
            move.BeginAnimation(TranslateTransform.YProperty,slide?Transition(from,at.Y,240):null);
            mark.Opacity=1;
        }

        void ShowSection(string section)
        {
            CloseModelSearch();
            int direction=Array.IndexOf(SettingsSections,section)-Array.IndexOf(SettingsSections,settingsSection);
            Part<Border>("SettingsFooter").Visibility=section=="About"?Visibility.Collapsed:Visibility.Visible;
            settingsSection=section;
            UpdateServiceEditor();
            foreach(var name in SettingsSections)
                Part<StackPanel>("Section"+name).Visibility=name==section ? Visibility.Visible : Visibility.Collapsed;
            settingsScroll.ToTop();
            bool animate=direction!=0 && Part<Grid>("SectionRail").IsVisible && WorkspaceMotion;
            PlaceSectionMark(animate);
            if(!animate)return;
            var panel=Part<StackPanel>("Section"+section);
            if(RhineActive){RevealRhineGroup(panel,30);return;}
            var offset=new TranslateTransform();
            panel.RenderTransform=offset;
            offset.BeginAnimation(TranslateTransform.XProperty,Transition(Math.Sign(direction)*PeerShift,0));
            panel.BeginAnimation(OpacityProperty,Transition(.60,1,175));
        }

        // Horizontal travel: switching between siblings moves a little, going a level deeper
        // (or coming back) moves further. Top-level pages rise vertically instead.
        const double PeerShift=10,DepthShift=12;
        internal static bool WorkspaceMotion {get {return !reduceDesktopMotion && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;}}

        void ApplyDesktopAppearance()
        {
            reduceDesktopMotion=preferences.ReduceDesktopMotion;
            if(rhineScope!=null)rhineScope.RefreshFlow();
            if(rhinePlan!=null)rhinePlan.RefreshFlow();
            RefreshRailFlow();
            if(!WorkspaceMotion){StopRhineSections();ResetRhineTabs();}
            view.Resources["RhineControlsMotion"]=WorkspaceMotion;
            view.Resources["AppBackdrop"]=RhineActive ? (preferences.SolidDesktopBackground?RhineArt.Ink("#EEECE7"):rhineDesktop) : preferences.SolidDesktopBackground ? view.Resources["SolidDesktop"] : frostedDesktop;
        }

        static DoubleAnimation Transition(double start,double end,int duration=170)
        {
            return new DoubleAnimation(start,end,TimeSpan.FromMilliseconds(duration)) {
                EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
            };
        }

        void PlaceSectionMark(bool animate)
        {
            if(RhineActive)return;
            var rail=Part<Grid>("SectionRail");
            var tab=Part<RadioButton>("Tab"+settingsSection);
            if(!rail.IsVisible || tab.ActualHeight<=0)return;
            var position=tab.TranslatePoint(new Point(0,0),rail);
            // On wrap or resize the marker belongs directly under its new row.
            animate=animate && Math.Abs(sectionPosition.Y-position.Y)<.5;
            sectionPosition.Y=position.Y;
            var mark=Part<Border>("SectionMark");
            mark.Height=tab.ActualHeight;
            double previousX=sectionPosition.X,previousWidth=mark.Width;
            double width=Math.Max(1,tab.ActualWidth-3);
            sectionPosition.X=position.X;
            mark.Width=width;
            sectionPosition.BeginAnimation(TranslateTransform.XProperty,animate ? Transition(previousX,position.X) : null);
            mark.BeginAnimation(WidthProperty,animate ? Transition(previousWidth,width) : null);
        }

        void FocusSetting(string section,string name)
        {
            Part<RadioButton>("Tab"+section).IsChecked=true;
            var field=Part<FrameworkElement>(name);
            field.BringIntoView();field.Focus();
        }

        void SuspendSettings()
        {
            if(!editing)return;
            CloseModelSearch();editing=false;
            UiSound.Configure(preferences.UiSounds,preferences.UiSoundVolume);
            Part<Grid>("SettingsPanel").Visibility=Visibility.Collapsed;
            UpdateWorkspace();
        }

        void LocateSettingsError(Preferences next)
        {
            if(next.UseBailianSpeech && (String.IsNullOrWhiteSpace(next.SpeechKey) || next.SpeechKey.Any(Char.IsWhiteSpace) || next.SpeechKey.Any(Char.IsControl)))
            {
                FocusSetting("Speech","SpeechSecret");return;
            }
            foreach(var profile in next.Profiles)
            {
                try {profile.Validate(profile==next.Active);}
                catch(ArgumentException)
                {
                    choosingProvider=false;
                    if(pendingProfile!=null && profile!=pendingProfile)pendingProfile=previousProfile=null;
                    if(profile!=edited)ShowProfile(profile);
                    else UpdateServiceEditor();
                    Part<CheckBox>("ConnectionDetails").IsChecked=true;
                    string field=String.IsNullOrWhiteSpace(profile.Name)?"ProfileName":
                        (profile.StoredKey??"").Any(c=>Char.IsWhiteSpace(c) || Char.IsControl(c) || c>127)?"Secret":"ModelId";
                    try {profile.Endpoint("models");}catch(ArgumentException){field="BaseUrl";}
                    FocusSetting("Models",field);return;
                }
            }
            try {Shortcut.Parse(next.SelectKey);}
            catch(ArgumentException){FocusSetting("Keys","SelectShortcut");return;}
            FocusSetting("Keys","SnipShortcut");
        }

        static void WireListScroll(ListBox list)
        {
            ScrollViewer attached=null;
            list.IsVisibleChanged+=delegate {
                if(!list.IsVisible)return;
                list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                    list.ApplyTemplate();
                    var viewer=FindVisual<ScrollViewer>(list);
                    if(viewer!=null && viewer!=attached){attached=viewer;new ReaderScroll(viewer);}
                }));
            };
        }
        static T FindVisual<T>(DependencyObject root) where T:DependencyObject
        {
            var match=root as T;
            if(match!=null)return match;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                match=FindVisual<T>(VisualTreeHelper.GetChild(root,i));
                if(match!=null)return match;
            }
            return null;
        }
    }
}
