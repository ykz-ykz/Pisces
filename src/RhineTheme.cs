using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Markup;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // A reversible resource scope on this window only. Popup readers never see the theme.
        readonly List<Action> rhineRestore=new List<Action>();
        bool rhineWired,rhineChanging;
        Grid rhineShell;
        Brush rhineDesktop;
        ResourceDictionary rhineStyles;
        readonly Dictionary<object,object> rhineReferences=new Dictionary<object,object>();
        static T RhineLoad<T>(string part)
        {
            using(var stream=typeof(LensWindow).Assembly.GetManifestResourceStream("Pisces.Rhine"+part+".xaml"))
                return (T)XamlReader.Load(stream);
        }
        T R<T>(string name) where T:FrameworkElement {return (T)rhineShell.FindName(name);}
        void WireRhine()
        {
            Click("ReplayBoot",delegate {BeginBoot(true);});
            var switcher=Part<CheckBox>("RhineTheme");
            switcher.Checked+=PreviewRhine;
            switcher.Unchecked+=PreviewRhine;
            rhineWired=true;
            SetRhine(preferences.RhineTheme,false);
        }
        void PreviewRhine(object sender,RoutedEventArgs args)
        {
            if(editing && rhineWired)SetRhine(((CheckBox)sender).IsChecked==true,true);
        }
        void SetRhine(bool enabled,bool motion)
        {
            if(enabled==RhineActive || rhineChanging || !rhineWired)return;
            rhineChanging=true;
            try {
                if(enabled){
                    if(rhineStyles==null)rhineStyles=RhineLoad<ResourceDictionary>("Controls");
                    RhineActive=true;
                    SetRhineResources();
                    ApplyRhineShell();
                    ApplyRhineWorkbench();
                    ApplyRhineStudy();
                }else{
                    RhineActive=false;
                    ApplyRhineStudy();
                    ApplyRhineWorkbench();
                    RemoveRhineShell();
                    for(int i=rhineRestore.Count-1;i>=0;i--)rhineRestore[i]();
                    rhineRestore.Clear();
                    ApplyDesktopAppearance();
                }
                if(trend!=null)trend.SetPalette(enabled);
                Part<Button>("ReplayBoot").Visibility=enabled?Visibility.Visible:Visibility.Collapsed;
                RefreshRhineControls();
                RefreshRhineConversation();
                FitWorkspace(ActualWidth>0?ActualWidth:Width);
                if(enabled)SetRhineImmersion();
                else Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>PlaceNavMark(false)));
                UpdateHints();
                if(about!=null)about.CloseForThemeChange();
                if(motion && IsVisible && WorkspaceMotion){
                    if(enabled)StartRhineOptics();
                    else view.BeginAnimation(OpacityProperty,Transition(.92,1,180));
                }
            }finally{rhineChanging=false;}
        }
        void RhineSet(DependencyObject node,DependencyProperty prop,object value)
        {
            var old=node.ReadLocalValue(prop);
            if(old==value || System.Windows.Data.BindingOperations.IsDataBound(node,prop))return;
            if(old==DependencyProperty.UnsetValue)rhineRestore.Add(()=>node.ClearValue(prop));
            else if(prop.IsValidValue(old))rhineRestore.Add(()=>node.SetValue(prop,old));
            else return;
            node.SetValue(prop,value);
        }
        void RhineOverride(ResourceDictionary resources,object key,object value)
        {
            bool had=resources.Contains(key);
            var old=had?resources[key]:null;
            if(had && old!=null)rhineReferences[old]=value;
            rhineRestore.Add(delegate{if(had)resources[key]=old;else resources.Remove(key);});
            resources[key]=value;
        }
        void SetRhineResources()
        {
            var resources=view.Resources;
            var study=Part<Grid>("StudyPanel").Resources;
            foreach(var key in rhineStyles.Keys){
                object item=rhineStyles[key];
                if(item is Style || item is DataTemplate || item is ControlTemplate){
                    if(study.Contains(key))RhineOverride(study,key,item);
                    else RhineOverride(resources,key,item);
                }
            }
            string[] map={"Ink","101311","Muted","575957","Accent","181C17","Paper","FEFCFB","Inset","F1EFEA","JadeTint","E5E4DC",
                "Line","CFCEC9","PrimaryFill","101311","FocusInk","88601E","DataInk","799707","StudyNight","101311","StudyRule","CECBC4","StudySoft","EBE8DC"};
            for(int i=0;i<map.Length;i+=2)RhineOverride(study.Contains(map[i])?study:resources,map[i],RhineArt.Ink("#"+map[i+1]));
            RhineOverride(resources,"ButtonRadius",new CornerRadius());
            RhineOverride(resources,"SearchHit",RhineArt.Ink("#FFE4BE"));
            var logo=((DrawingImage)resources["BrandSymbol"]).Clone();
            ((GeometryDrawing)logo.Drawing).Brush=RhineArt.Ink("#101311");
            logo.Freeze();
            RhineOverride(resources,"BrandSymbol",logo);
            RhineSet((Hyperlink)view.FindName("ProjectLink"),TextElement.ForegroundProperty,resources["Accent"]);
            rhineDesktop=RhineArt.Wash("#E3DFDA","#F4F1EC",31);
            var desktop=(LinearGradientBrush)rhineDesktop.Clone();
            desktop.GradientStops.Add(new GradientStop(Color.FromRgb(245,243,239),.43));
            desktop.GradientStops[1].Color=Color.FromRgb(228,226,221);
            desktop.Freeze();rhineDesktop=desktop;
            ApplyDesktopAppearance();
            ThemedTree(view,false);
            rhineReferences.Clear();
            RhineSet(Part<Border>("SectionMark"),OpacityProperty,0d);
            RhineSet(Part<DockPanel>("WorkbenchHeading"),VisibilityProperty,Visibility.Collapsed);
            RhineSet(Part<Border>("StudyPlanInset"),Border.BackgroundProperty,RhineArt.Wash("#F2F2ED","#DDDAD1",39));
            DecorateRhinePlan();
        }
        static readonly DependencyProperty[] rhineValues={FrameworkElement.StyleProperty,ContentControl.ContentTemplateProperty,
            ItemsControl.ItemContainerStyleProperty,ItemsControl.ItemTemplateProperty,Control.BackgroundProperty,Panel.BackgroundProperty,
            Image.SourceProperty,TextElement.ForegroundProperty,Control.BorderBrushProperty,Border.BorderBrushProperty,Shape.FillProperty,Shape.StrokeProperty};
        void ThemedTree(FrameworkElement node,bool session)
        {
            // These two dynamic documents are rebuilt from their models on a theme swap.
            if(node.Name=="RhineSwatch" || node.Name=="Paper" || node.Name=="RecentDetailBody")return;
            if(node.Name=="StudySession")session=true;
            foreach(var dp in rhineValues){
                if(session && dp!=StyleProperty && dp!=ContentControl.ContentTemplateProperty)continue;
                object old=node.ReadLocalValue(dp), next;
                if(old==DependencyProperty.UnsetValue || old==null)continue;
                if(rhineReferences.TryGetValue(old,out next))RhineSet(node,dp,next);
                else if(!session && old is SolidColorBrush){
                    var color=((SolidColorBrush)old).Color;
                    if(color.G>color.R && color.G>color.B && color.R<180 && color.G-color.R>12 && color.G-color.B<55){
                        var neutral=(byte)Math.Max(22,(int)color.G-21);
                        RhineSet(node,dp,Frozen(Color.FromArgb(color.A,neutral,neutral,(byte)(neutral-2))));
                    }else if(color.G>color.R && color.G>color.B && color.R>=180 && color.G-color.R>4){
                        var tone=color.G-4;
                        RhineSet(node,dp,Frozen(Color.FromArgb(color.A,(byte)tone,(byte)(tone-1),(byte)(tone-6))));
                    }
                }
            }
            var border=node as Border;
            if(!session && border!=null && border.CornerRadius.TopLeft>0)
                RhineSet(border,Border.CornerRadiusProperty,new CornerRadius());
            if(node is System.Windows.Controls.Primitives.Popup){
                var child=((System.Windows.Controls.Primitives.Popup)node).Child as FrameworkElement;
                if(child!=null)ThemedTree(child,session);
                return;
            }
            foreach(var child in LogicalTreeHelper.GetChildren(node).OfType<FrameworkElement>().ToArray())ThemedTree(child,session);
        }
        void DecorateRhinePlan()
        {
            var plan=Part<Border>("StudyPlanInset");
            var front=(StackPanel)plan.Child;
            RhineSet(front,MarginProperty,plan.Padding);
            RhineSet(plan,Border.PaddingProperty,new Thickness());
            RhineSet(Part<Border>("StudyBookBar"),Border.BackgroundProperty,RhineArt.Ink("#181C17"));
            var title=Part<TextBlock>("StudyActivePlanTitle");
            var manage=Part<Button>("SwitchPlanBtn");
            RhineSet(manage,Control.PaddingProperty,new Thickness(5,4,5,4));
            RhineSet(manage,Control.FontSizeProperty,13d);
            RhineSet(manage,VerticalAlignmentProperty,VerticalAlignment.Center);
            RhineSet(title,VerticalAlignmentProperty,VerticalAlignment.Center);
            RhineSet(Part<TextBlock>("StudyActivePlanProgress"),VerticalAlignmentProperty,VerticalAlignment.Center);
            RhineSet(Part<TextBlock>("StudyStreakText"),TextBlock.FontSizeProperty,13d);
            var layers=new Grid{ClipToBounds=true};
            plan.Child=null;plan.Child=layers;
            var gauge=DecorateRhineGauge();
            rhinePlan=new RhinePlan(this,layers,front,gauge);
            rhineRestore.Add(delegate{rhinePlan.Detach();rhinePlan=null;plan.Child=front;});
        }
        Grid DecorateRhineGauge()
        {
            var progress=Part<Path>("StudyTodayArc");
            var box=(Grid)progress.Parent;
            var baseRing=(Ellipse)box.Children[0];
            RhineSet(box,UseLayoutRoundingProperty,false);
            RhineSet(box,SnapsToDevicePixelsProperty,false);
            RhineSet(baseRing,Shape.StrokeThicknessProperty,1d);
            RhineSet(baseRing,WidthProperty,46d);
            RhineSet(baseRing,HeightProperty,46d);
            RhineSet(baseRing,Shape.StrokeProperty,RhineArt.Ink("#8E8D86"));
            RhineSet(progress,VisibilityProperty,Visibility.Hidden);
            var count=Part<TextBlock>("StudyTodayText");
            var goal=Part<TextBlock>("StudyGoalText");
            RhineSet(count.Parent,UseLayoutRoundingProperty,false);
            RhineSet(goal,TextBlock.FontFamilyProperty,count.FontFamily);
            RhineSet(goal,VerticalAlignmentProperty,VerticalAlignment.Top);
            RhineSet(goal,MarginProperty,new Thickness(6,count.FontFamily.Baseline*(count.FontSize-goal.FontSize),0,0));
            return box;
        }
        bool rhineDark;
        void SetRhineImmersion()
        {
            FitRhineShell(ActualWidth>0?ActualWidth:Width);
            // The sidebar is collapsed by width, so WPF still reports its children visible.
            RefreshRailFlow();
            bool dark=StudySessionOpen;
            if(rhineDark==dark)return;
            rhineDark=dark;
            double before=rhineNight.Opacity;
            rhineNight.Opacity=dark?1:0;
            rhineNight.BeginAnimation(OpacityProperty,WorkspaceMotion && IsVisible?Transition(before,dark?1:0,dark?190:185):null);
            foreach(string name in new[]{"HideDesktop","MaximizeDesktop","MinimizeDesktop"}){
                var b=Part<Button>(name);
                if(dark)b.Foreground=RhineArt.Ink("#EBEAE8");else b.ClearValue(Control.ForegroundProperty);
            }
        }
    }
}
