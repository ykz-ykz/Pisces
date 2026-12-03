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
        static readonly string[] SettingsSections={"Models","Translation","Speech","Keys","About"};
        string settingsSection="Models";
        ReaderScroll settingsScroll;
        readonly ScaleTransform underlineWidth=new ScaleTransform();
        readonly TranslateTransform underlinePosition=new TranslateTransform();

        void WireWorkspace()
        {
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
            var underline=new TransformGroup();
            underline.Children.Add(underlineWidth);
            underline.Children.Add(underlinePosition);
            Part<Border>("SectionMark").RenderTransform=underline;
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
            foreach(var name in new[]{"UsagePanel","RecentPanel","Reader"})
                Part<Grid>(name).IsVisibleChanged+=delegate {UpdateWorkspace();};
            foreach(var name in new[]{"Home","Reader","RecentPanel","UsagePanel","SettingsPanel"})
            {
                var page=Part<Grid>(name);
                page.IsVisibleChanged+=delegate {
                    if(page.IsVisible && IsLoaded)RevealWorkspace(page,0,9);
                };
            }
            SizeChanged+=delegate {FitWorkspace(ActualWidth);};
            FitWorkspace(Width);UpdateWorkspace();
            foreach(var name in new[]{"HomeScroll","Scroll","UsageOverview"})
                new ReaderScroll(Part<ScrollViewer>(name));
            foreach(var name in new[]{"UsageRows","RecentRecords","ModelChoices"})
                WireListScroll(Part<ListBox>(name));
            foreach(var name in new[]{"EmptySelectionPicker","AutoMorphPicker","ProfilePicker","ThinkingPicker","FirstLanguagePicker","SecondLanguagePicker",
                "SpeechSource","SpeechRegion","EnglishSpeechVoice","WordSpeechPicker","SpeechKeyProfiles","UsageMonth"})
                WirePicker(Part<ComboBox>(name));
            foreach(var name in new[]{"MergeShortcuts","ExpandWords","ShowTokenUsage","AutoStart"})
                WireSwitch(Part<CheckBox>(name));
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

        static void WireSwitch(CheckBox toggle)
        {
            Action<bool> position=animate=>{
                var knob=toggle.Template==null?null:toggle.Template.FindName("Knob",toggle) as FrameworkElement;
                if(knob==null)return;
                var move=(TranslateTransform)knob.RenderTransform;
                if(move.IsFrozen){move=move.Clone();knob.RenderTransform=move;}
                double start=move.X, end=toggle.IsChecked==true?16:0;
                move.X=end;
                move.BeginAnimation(TranslateTransform.XProperty,animate && toggle.IsVisible && WorkspaceMotion?Transition(start,end):null);
            };
            toggle.Loaded+=delegate {position(false);};
            toggle.Checked+=delegate {position(true);};
            toggle.Unchecked+=delegate {position(true);};
        }

        static void WirePicker(ComboBox picker)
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
                var viewer=picker.Template.FindName("PickerScroll",picker) as ScrollViewer;
                if(viewer!=null && viewer!=attached){attached=viewer;scroll=new ReaderScroll(viewer);}
                rotate();
                var popup=picker.Template.FindName("PART_Popup",picker) as Popup;
                if(popup!=null && popup.Child!=null && WorkspaceMotion)
                    popup.Child.BeginAnimation(OpacityProperty,Transition(.65,1));
            };
            picker.DropDownClosed+=delegate {rotate();};
            picker.PreviewMouseWheel+=delegate(object sender,MouseWheelEventArgs e) {
                if(picker.IsDropDownOpen && scroll!=null)scroll.ScrollWheel(e);
                // Closed pickers keep their selection. A scrollable owner gets first use of the wheel.
                e.Handled=true;
            };
        }

        void FitWorkspace(double width)
        {
            bool compact=width<715;
            Part<Border>("Sidebar").Width=compact ? 62 : 164;
            Part<TextBlock>("BrandText").Visibility=compact ? Visibility.Collapsed : Visibility.Visible;
            Part<Grid>("Workspace").Margin=width<530 ? new Thickness(12,12,10,10) : new Thickness(26,20,22,14);
        }

        void UpdateWorkspace()
        {
            var area=Part<Grid>("ReadingArea");
            area.Visibility=editing || RecentOpen || UsageOpen ? Visibility.Collapsed : Visibility.Visible;
            string active=editing ? "Config" : UsageOpen ? "OpenUsage" :
                RecentOpen || Part<Grid>("Reader").Visibility==Visibility.Visible ? "OpenRecent" : "NavHome";
            foreach(var name in new[]{"NavHome","OpenRecent","OpenUsage","Config"})
                Part<Button>(name).Tag=name==active?"active":null;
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
            var offset=new TranslateTransform();
            panel.RenderTransform=offset;
            offset.BeginAnimation(TranslateTransform.XProperty,Transition(Math.Sign(direction)*5,0));
            panel.BeginAnimation(OpacityProperty,Transition(.87,1));
        }

        static bool WorkspaceMotion {get {return SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;}}

        static DoubleAnimation Transition(double start,double end,int duration=170)
        {
            return new DoubleAnimation(start,end,TimeSpan.FromMilliseconds(duration)) {
                EasingFunction=new CubicEase {EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
            };
        }

        void PlaceSectionMark(bool animate)
        {
            var rail=Part<Grid>("SectionRail");
            var tab=Part<RadioButton>("Tab"+settingsSection);
            if(!rail.IsVisible || tab.ActualHeight<=0)return;
            var position=tab.TranslatePoint(new Point(0,tab.ActualHeight-2),rail);
            // On wrap or resize the marker belongs directly under its new row.
            animate=animate && Math.Abs(underlinePosition.Y-position.Y)<.5;
            underlinePosition.Y=position.Y;
            double previousX=underlinePosition.X,previousWidth=underlineWidth.ScaleX;
            double width=Math.Max(1,tab.ActualWidth-3);
            underlinePosition.X=position.X;
            underlineWidth.ScaleX=width;
            underlinePosition.BeginAnimation(TranslateTransform.XProperty,animate ? Transition(previousX,position.X) : null);
            underlineWidth.BeginAnimation(ScaleTransform.ScaleXProperty,animate ? Transition(previousWidth,width) : null);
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
