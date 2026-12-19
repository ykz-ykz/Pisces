using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        static readonly string[] rhineNames={"翻译工作台","学习","最近翻译","用量记录","设置"};
        static readonly string[] rhineCodes={"TRNS","LRN","HIST","DATA","PREF"};
        static readonly string[] rhineEnglish={"TRANSLATION","LEARN","HISTORY","USAGE","SETTINGS"};
        static readonly string[] rhineGlyphs={
            "M2 5H14 M8 2V5 M12 5Q11 12 3 16 M5 8Q7 12 11 14 M11 21L16.5 10 22 21 M13 17H20",
            "M12 6Q7 3 2 4V19Q7 18 12 21Q17 18 22 19V4Q17 3 12 6V21 M5 9L9 10 M15 10L19 9",
            "M3 4V10H9 M3.5 9.5A9 9 0 1 1 4.4 16.1 M12 6.5V12L16 14.5",
            "M4 20V12 M9.4 20V5 M14.7 20V9 M20 20V2",
            "M3 6H7 M11 6H21 M3 12H14 M18 12H21 M3 18H6 M10 18H21 M7 4H11V8H7Z M14 10H18V14H14Z M6 16H10V20H6Z"};
        static readonly FontFamily rhineLatin=new FontFamily("Bahnschrift, Segoe UI");
        sealed class LabTab
        {
            internal Button Button;
            internal Grid Content,Row;
            internal Canvas Lettering;
            internal TextBlock Caption;
            internal Grid Legend,Code;
            internal TextBlock En,Label,Count;
            internal Path Glyph;
            internal Rectangle Stop;
        }
        LabTab[] rhineTabs;
        Viewbox railPlate;
        RhineFilaments railFibres;
        string railCurrent;
        Border rhinePaper,rhineNight;
        Grid rhineHead;
        Canvas rhineRail,rhineEffects;
        double rhineWidth;
        static double RhineRailWidth(double width){return width<715?62:Math.Round(Math.Max(151,Math.Min(309,width*.192)));}
        static TextBlock LabText(string value,double size,Brush ink,bool heavy=false)
        {
            return new TextBlock{Text=value,FontSize=size,Foreground=ink,FontWeight=heavy?FontWeights.Bold:FontWeights.Normal,
                VerticalAlignment=VerticalAlignment.Center,FontFamily=rhineLatin};
        }
        static void At(Canvas canvas,UIElement child,double x,double y)
        {Canvas.SetLeft(child,x);Canvas.SetTop(child,y);canvas.Children.Add(child);}
        LabTab LabNavigation(int i,Button button)
        {
            var tab=new LabTab{Button=button,Content=new Grid{ClipToBounds=true},Row=new Grid()};
            tab.Content.Children.Add(tab.Row);
            tab.Glyph=new Path{Data=Geometry.Parse(rhineGlyphs[i]),Stroke=RhineArt.Ink("#171915"),StrokeThickness=1.6,
                Width=19,Height=19,Stretch=Stretch.Uniform,VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left};
            tab.Row.Children.Add(tab.Glyph);
            tab.Label=LabText(rhineNames[i],15,Brushes.Black,true);
            tab.Label.FontFamily=UiFonts.Text;tab.Row.Children.Add(tab.Label);
            tab.En=LabText(rhineEnglish[i],10,RhineArt.Ink("#555954"));
            tab.En.HorizontalAlignment=HorizontalAlignment.Right;tab.Row.Children.Add(tab.En);
            if(i==1){
                tab.Count=LabText("",11,Brushes.Black);tab.Count.Padding=new Thickness(5,2,5,1);
                tab.Count.Background=RhineArt.Ink("#D0FFFFFF");tab.Count.HorizontalAlignment=HorizontalAlignment.Left;
                tab.Count.SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=Part<TextBlock>("StudyNavCount")});
                tab.Count.SetBinding(VisibilityProperty,new Binding("Visibility"){Source=Part<Border>("StudyNavBadge")});
                tab.Row.Children.Add(tab.Count);
            }
            var print=tab.Lettering=new Canvas{Width=245,Height=157};
            ((Canvas)railPlate.Child).Children.Add(print);
            tab.Caption=LabText("0"+(i+1)+"    /    SECTION",11,Brushes.White);
            At(print,tab.Caption,17,10);
            tab.Code=new Grid{Width=214,Height=80};
            At(print,tab.Code,15.5,29);
            if(i==0)tab.Code.Children.Add(new Image{Width=214,Source=RhineArt.Picture("Trns"),Stretch=Stretch.Uniform});
            else{
                // Fit the capital outlines, not the typeface's ascent and descender space.
                var code=new FormattedText(rhineCodes[i],System.Globalization.CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface(new FontFamily("Arial"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),86,Brushes.White,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                tab.Code.Children.Add(new Path{Data=code.BuildGeometry(new Point()),Height=63,Width=214,
                    Stretch=Stretch.Uniform,Fill=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center});
            }
            var legend=tab.Legend=new Grid{Width=211,Height=26};
            var cn=LabText(rhineNames[i],17,Brushes.White,true);cn.FontFamily=tab.Label.FontFamily;
            var sub=LabText(rhineEnglish[i],12,Brushes.White);sub.HorizontalAlignment=HorizontalAlignment.Right;
            legend.Children.Add(cn);legend.Children.Add(sub);
            At(print,legend,17,113);
            tab.Stop=new Rectangle{Width=5,Height=5,Fill=RhineArt.Ink("#252825"),IsHitTestVisible=false};
            rhineRail.Children.Add(tab.Stop);
            RhineSet(button,AutomationProperties.NameProperty,rhineNames[i]);
            return tab;
        }
        void ApplyRhineShell()
        {
            rhineShell=RhineLoad<Grid>("Shell");
            rhineHead=R<Grid>("RhineHead");rhineRail=R<Canvas>("RhineRail");rhineEffects=R<Canvas>("RhineEffects");
            rhineShell.Children.Clear();
            var header=Part<Border>("DesktopHeader");
            var sidebar=Part<Border>("Sidebar");
            var oldHead=header.Child;
            var oldSide=sidebar.Child;
            rhineRestore.Add(delegate{header.Child=oldHead;sidebar.Child=oldSide;});
            header.Child=rhineHead;sidebar.Child=rhineRail;
            RhineSet(header,Border.BorderThicknessProperty,new Thickness());
            RhineSet(header,Border.PaddingProperty,new Thickness(0,0,119,0));
            RhineSet(sidebar,Border.BackgroundProperty,Brushes.Transparent);
            RhineSet(sidebar,Border.BorderThicknessProperty,new Thickness());
            RhineSet(sidebar,Border.PaddingProperty,new Thickness());
            rhinePaper=new Border{Background=RhineArt.Texture(),IsHitTestVisible=false};
            Grid.SetColumnSpan(rhinePaper,2);Grid.SetRowSpan(rhinePaper,2);view.Children.Insert(0,rhinePaper);
            rhineNight=new Border{Background=RhineArt.Ink("#0D0E11"),Opacity=0,IsHitTestVisible=false};
            Grid.SetColumnSpan(rhineNight,2);Grid.SetRowSpan(rhineNight,2);view.Children.Insert(1,rhineNight);
            Grid.SetRowSpan(rhineEffects,2);Grid.SetColumnSpan(rhineEffects,2);view.Children.Add(rhineEffects);
            var original=Part<Button>("HomeModel");
            var model=R<Button>("RhineModel");
            var pin=R<Button>("RhinePin");
            model.Style=pin.Style=(Style)view.Resources["Quiet"];
            model.SetBinding(ToolTipProperty,new Binding("ToolTip"){Source=original});
            R<TextBlock>("ModelLabel").SetBinding(TextBlock.TextProperty,new Binding("Text"){Source=Part<TextBlock>("HomeModelId")});
            R<Rectangle>("ModelSquare").SetBinding(Shape.FillProperty,new Binding("Fill"){Source=Part<Ellipse>("HomeModelLight")});
            model.Click+=delegate {original.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));};
            var oldPin=Part<Button>("Pin");
            pin.SetBinding(ToolTipProperty,new Binding("ToolTip"){Source=oldPin});
            pin.Background=Topmost?RhineArt.Ink("#BFE526"):Brushes.Transparent;
            pin.Click+=delegate {oldPin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));pin.Background=Topmost?RhineArt.Ink("#BFE526"):Brushes.Transparent;};
            foreach(var name in new[]{"LogoBox","SmallLogo"})
                R<FrameworkElement>(name).MouseUp+=delegate(object sender,MouseButtonEventArgs args){args.Handled=true;OpenAbout();};
            var commands=(Grid)Part<Button>("TranslationMenu").Parent;
            var oldTools=(Panel)commands.Parent;
            int at=oldTools.Children.IndexOf(commands);
            oldTools.Children.Remove(commands);
            var slot=R<ContentControl>("CommandSlot");
            slot.Content=commands;
            rhineRestore.Add(delegate{slot.Content=null;oldTools.Children.Insert(at,commands);});
            // One continuous background and fibre clock. Only the ink changes on a switch.
            var tile=new Canvas{Width=245,Height=157,ClipToBounds=true,Background=new ImageBrush(RhineArt.Picture("Tile"))};
            tile.Children.Add(railFibres=new RhineFilaments());
            railPlate=new Viewbox{Child=tile,Stretch=Stretch.Uniform,IsHitTestVisible=false};
            RenderOptions.SetBitmapScalingMode(railPlate,BitmapScalingMode.HighQuality);
            Panel.SetZIndex(railPlate,2);
            rhineRail.Children.Add(railPlate);
            rhineTabs=new LabTab[navigationOrder.Length];
            for(int i=0;i<navigationOrder.Length;i++){
                var b=Part<Button>(navigationOrder[i]);
                // On a Rhine cold start the original glyph is detached before
                // its first ancestor lookup. Bind to its owning button directly
                // so both its normal and selected strokes survive a theme swap.
                var glyph=FindVisual<Path>((DependencyObject)b.Content);
                if(glyph!=null)glyph.SetBinding(Shape.StrokeProperty,new Binding("Foreground"){Source=b});
                var parent=(Panel)b.Parent;
                int index=parent.Children.IndexOf(b);
                parent.Children.Remove(b);
                var tab=rhineTabs[i]=LabNavigation(i,b);
                var content=b.Content;var style=b.Style;
                var transform=b.RenderTransform;
                b.RenderTransform=new TranslateTransform();
                b.Style=(Style)rhineShell.Resources["Navigation"];
                b.Content=tab.Content;
                rhineRail.Children.Add(b);
                var host=rhineRail;
                rhineRestore.Add(delegate{
                    host.Children.Remove(b);b.Content=content;b.Style=style;
                    b.ClearValue(HeightProperty);b.ClearValue(WidthProperty);b.ClearValue(Canvas.TopProperty);b.ClearValue(Canvas.LeftProperty);
                    b.RenderTransform=transform;
                    parent.Children.Insert(index,b);
                });
            }
            MountRailFilm();
            WireRhineSections();
            rhineRail.SizeChanged+=delegate {if(RhineActive)LayoutRhineRail(false);};
            railCurrent=null;
        }
        void RemoveRhineShell()
        {
            CloseBoot();
            UnmountRailFilm();
            StopRhineSections();
            view.Children.Remove(rhinePaper);
            view.Children.Remove(rhineNight);
            rhineNight=null;rhineDark=false;rhinePresented=false;
            view.Children.Remove(rhineEffects);
            railPlate=null;railFibres=null;
            rhineTabs=null;rhinePaper=null;rhineEffects=null;rhineRail=null;rhineHead=null;rhineShell=null;
            railCurrent=null;
        }
        void UpdateRhineHeader()
        {
            if(!RhineActive || rhineHead==null)return;
            bool home=currentPage==null || currentPage==Part<Grid>("Home");
            bool mini=rhineWidth<600;
            var h=R<TextBlock>("PageTitle");
            int index=Math.Max(0,Array.IndexOf(navigationOrder,navCurrent));
            h.Text=home?"翻译工作台":"0"+(index+1)+"   /   "+String.Join(" ",rhineEnglish[index].ToCharArray());
            h.FontFamily=home?view.GetValue(System.Windows.Documents.TextElement.FontFamilyProperty) as FontFamily:rhineLatin;
            h.FontSize=!home?14:mini?17:Math.Min(31,Math.Max(21,Math.Round(rhineWidth*.020)));
            R<TextBlock>("PageCaption").Text=home?"T R A N S L A T I O N":String.Join(" ",rhineEnglish[index].ToCharArray());
            R<Border>("TitleDivider").Visibility=R<TextBlock>("PageCaption").Visibility=home && rhineWidth>=1010?Visibility.Visible:Visibility.Collapsed;
            R<ContentControl>("CommandSlot").Visibility=home?Visibility.Collapsed:Visibility.Visible;
            R<Button>("RhineModel").Visibility=home?Visibility.Visible:Visibility.Collapsed;
            R<Button>("RhinePin").Visibility=rhineWidth<550?Visibility.Collapsed:Visibility.Visible;
            var heading=R<StackPanel>("RhineHeading");
            heading.Visibility=mini && !home?Visibility.Collapsed:Visibility.Visible;
            // Follow the same reading column as the current page on ultra-wide displays.
            var page=currentPage ?? Part<Grid>("Home");
            var column=page==Part<Grid>("StudyPanel")
                ?Part<FrameworkElement>(studyPage=="StudyDashboard"?"StudyDashBody":studyPage):page;
            var inset=Part<Grid>("Workspace").Margin;
            double free=rhineWidth-RhineRailWidth(rhineWidth)-inset.Left-inset.Right;
            heading.Margin=new Thickness(Math.Max(0,Math.Round((free-column.MaxWidth*workspaceScale)*.5)),0,0,0);
            R<TextBlock>("ModelLabel").MaxWidth=Math.Max(47,Math.Min(213,rhineWidth-(mini?343:515)));
            R<Button>("RhineModel").FontSize=rhineWidth<620?12:rhineWidth<1100?14:16;
        }
        void FitRhineShell(double width)
        {
            if(rhineHead==null)return;
            rhineWidth=width;
            double rail=RhineRailWidth(width);
            bool compact=width<715;
            double hh=ActualHeight>0?ActualHeight:Height;
            double h=hh<486?45:Math.Min(129,Math.Max(65,Math.Round(Math.Min(width*.083,hh*.131))));
            rhineHead.Height=h;
            var logo=R<Viewbox>("LogoBox");
            logo.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            logo.Width=Math.Floor(Math.Min(196,Math.Min(h*2.53,rail*.65)));
            var axis=R<Rectangle>("HeadAxis");
            axis.Margin=new Thickness(Math.Floor(rail*.848),0,0,0);
            axis.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            R<Image>("SmallLogo").Visibility=compact?Visibility.Visible:Visibility.Collapsed;
            double left=compact?13:Math.Min(30,Math.Round(width*.019));
            R<Grid>("LogoColumn").Width=rail+left;
            logo.Margin=new Thickness(0,0,left+Math.Round(rail*.09),0);
            var space=Part<Grid>("Workspace");
            space.Margin=StudyFocusLayout?new Thickness(9,3,9,8):new Thickness(left,3,compact?10:Math.Min(49,width*.028),10);
            UpdateRhineHeader();
            LayoutRhineRail(false);
        }
    }
}
