using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        const int AboutCommand=0x1EC0;
        AboutWindow about;
        [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr window,bool revert);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool AppendMenu(IntPtr menu,uint flags,UIntPtr id,string title);
        static void AttachAboutMenu(IntPtr window)
        {
            var menu=GetSystemMenu(window,false);
            if(menu==IntPtr.Zero)return;
            AppendMenu(menu,0x800,UIntPtr.Zero,null);
            AppendMenu(menu,0,new UIntPtr(AboutCommand),"关于与致谢(&A)");
        }
        void OpenAbout(){OpenAbout(false);}
        void OpenAbout(bool license)
        {
            EnsureWorkspace();
            if(quitting)return;
            if(!IsVisible)RequestOpen(false);
            if(about==null){
                about=new AboutWindow(this,view.Resources);
                about.Closed+=delegate {about=null;};
            }
            if(!about.IsVisible)about.Show();
            about.SelectPage(license);
            about.Activate();
        }
    }

    internal sealed class AboutWindow : Window
    {
        static readonly Assembly AppAssembly=typeof(AboutWindow).Assembly;
        static readonly Regex Link=new Regex(@"\[([^\]]+)\]\((https://[^)]+)\)");
        RichTextBox article;
        readonly LensWindow.RhineTabStrip tabMotion;
        readonly Grid pages=new Grid{ClipToBounds=true};
        readonly RichTextBox acknowledgements;
        RichTextBox legal;
        TranslateTransform reveal;
        bool presented,changingTheme;
        readonly FlowDocument credits=new FlowDocument(),licenses=new FlowDocument();
        readonly RadioButton names=new RadioButton(),terms=new RadioButton();
        internal void SelectPage(bool license){(license?terms:names).IsChecked=true;}

        internal AboutWindow(Window owner,ResourceDictionary theme)
        {
            Owner=owner;Icon=owner.Icon;Title="关于 Pisces";ShowInTaskbar=false;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            var area=SystemParameters.WorkArea;
            Width=Math.Min(584,area.Width);Height=Math.Min(570,area.Height);
            MinWidth=Math.Min(340,area.Width);MinHeight=Math.Min(310,area.Height);
            UiSound.Watch(this);
            Resources.MergedDictionaries.Add(theme);
            Background=(Brush)theme["AppBackdrop"];
            UiFonts.Apply(this);
            Foreground=(Brush)theme["Ink"];
            UseLayoutRounding=true;
            SnapsToDevicePixels=true;
            LensWindow.ApplyWindowFrame(this);
            var root=new Grid {Background=Background};
            root.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            root.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});
            root.RowDefinitions.Add(new RowDefinition());
            Content=root;
            var bar=new DockPanel {Height=52,Margin=new Thickness(18,0,7,0)};
            var actions=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(actions,true);
            DockPanel.SetDock(actions,Dock.Right);bar.Children.Add(actions);
            var minimize=Caption("最小化","CaptionMinimizeIcon");
            var maximize=Caption("最大化","CaptionMaximizeIcon");
            var close=Caption("关闭","CaptionCloseIcon","CaptionClose");
            actions.Children.Add(minimize);actions.Children.Add(maximize);actions.Children.Add(close);
            minimize.Click+=delegate{SystemCommands.MinimizeWindow(this);};
            maximize.Click+=delegate{if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);else SystemCommands.MaximizeWindow(this);};
            close.Click+=delegate{Close();};
            Action fit=delegate{
                var source=PresentationSource.FromVisual(this) as HwndSource;
                if(source!=null && IsVisible && WindowState!=WindowState.Minimized)LensWindow.FitWindowFrame(this,root,source);
            };
            StateChanged+=delegate{
                if(WindowState==WindowState.Minimized)StopPageMotion();
                bool full=WindowState==WindowState.Maximized;
                maximize.ToolTip=full?"向下还原":"最大化";
                System.Windows.Automation.AutomationProperties.SetName(maximize,(string)maximize.ToolTip);
                fit();
            };
            SizeChanged+=delegate{fit();};
            LocationChanged+=delegate{fit();};
            var brand=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            brand.Children.Add(new Image {Source=(ImageSource)theme["BrandSymbol"],Width=25,Height=25,Margin=new Thickness(0,0,9,0)});
            brand.Children.Add(new TextBlock {Text="Pisces",FontSize=20,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
            brand.Children.Add(new Border {Background=(Brush)theme["Inset"],CornerRadius=new CornerRadius(7),Padding=new Thickness(7,2,7,2),Margin=new Thickness(9,1,0,0),VerticalAlignment=VerticalAlignment.Center,
                Child=new TextBlock {Text="v"+AppAssembly.GetName().Version.ToString(3),FontSize=12,Foreground=(Brush)theme["Accent"]}});
            bar.Children.Add(brand);
            root.Children.Add(new Border {Child=bar,BorderBrush=(Brush)theme["Line"],BorderThickness=new Thickness(0,0,0,1)});
            var header=new DockPanel {Margin=new Thickness(19,15,21,13)};
            Grid.SetRow(header,1);root.Children.Add(header);
            var tabs=new StackPanel {Orientation=Orientation.Horizontal};
            names.Content="项目致谢";terms.Content="开源许可";
            foreach(var tab in new[]{names,terms}){
                tab.Style=(Style)theme["ChartChoice"];tab.GroupName="AboutPages";tab.FontSize=13;
                tabs.Children.Add(tab);
            }
            bool rhine=theme.Contains("RhineTabFace");
            if(rhine)tabMotion=new LensWindow.RhineTabStrip(this,tabs);
            var strip=new Border {Child=tabs,Padding=new Thickness(3),CornerRadius=new CornerRadius(rhine?0:12),Background=new SolidColorBrush(Color.FromArgb(125,255,255,255))};
            DockPanel.SetDock(strip,Dock.Left);header.Children.Add(strip);
            header.Children.Add(new TextBox {Text="作者  ykz-ykz",Style=(Style)theme["RecordText"],FontSize=12,Foreground=(Brush)theme["Muted"],VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right});
            article=acknowledgements=CreateArticle();
            pages.Children.Add(article);
            var card=new Border {Style=(Style)theme["Card"],Padding=new Thickness(18,14,9,14),Margin=new Thickness(17,0,17,17),Child=pages,MaxWidth=820};
            Grid.SetRow(card,2);root.Children.Add(card);
            ContentRendered+=delegate{
                if(presented)return;
                presented=true;
                if(tabMotion==null || !LensWindow.WorkspaceMotion)return;
                // Unpack the bundled notices only once, after this dialog is on
                // screen. Keep file access and first layout off the click path.
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(delegate{
                    if(IsVisible && WindowState!=WindowState.Minimized && legal==null)PrepareLicenses();
                }));
            };
            pages.SizeChanged+=delegate{EndReveal();};
            IsVisibleChanged+=delegate{if(!IsVisible)StopPageMotion();};
            foreach(var doc in new[]{credits,licenses}){doc.PagePadding=new Thickness(1,0,4,0);doc.FontFamily=FontFamily;doc.TextAlignment=TextAlignment.Left;}
            AddCredits();
            names.Checked+=delegate {SetPage(credits);};
            terms.Checked+=delegate {PrepareLicenses();SetPage(licenses);};
            names.IsChecked=true;
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;Close();}};
        }
        static RichTextBox CreateArticle()
        {
            var box=new RichTextBox {IsReadOnly=true,IsDocumentEnabled=true,IsReadOnlyCaretVisible=false,
                Background=Brushes.Transparent,BorderThickness=new Thickness(),Padding=new Thickness(),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,FocusVisualStyle=null};
            // WPF's vertical Track uses half this value as its minimum thumb height.
            box.Resources[SystemParameters.VerticalScrollBarButtonHeightKey]=44.0;
            box.Loaded+=delegate {
                var host=box.Template.FindName("PART_ContentHost",box) as ScrollViewer;
                if(host!=null && host.Tag==null)host.Tag=new ReaderScroll(host);
            };
            return box;
        }
        internal void CloseForThemeChange()
        {
            changingTheme=true;
            try {Close();} finally {changingTheme=false;}
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if(!e.Cancel && !changingTheme)UiSound.Cue(this,"close");
        }
        Button Caption(string label,string template,string style="CaptionAction")
        {
            var button=new Button {Style=(Style)FindResource(style),ToolTip=label,
                ContentTemplate=(DataTemplate)FindResource(template)};
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            return button;
        }
        void PrepareLicenses()
        {
            if(licenses.Blocks.Count==0)AddLicenses();
            if(tabMotion==null || legal!=null)return;
            legal=CreateArticle();
            legal.Visibility=Visibility.Hidden;
            legal.IsHitTestVisible=false;
            legal.Document=licenses;
            pages.Children.Add(legal);
        }
        void SetPage(FlowDocument page)
        {
            if(tabMotion==null){
                if(presented)UiSound.SelectTab(this,(FrameworkElement)names.Parent);
                article.Document=page;article.ScrollToHome();
                article.BeginAnimation(OpacityProperty,IsLoaded && LensWindow.WorkspaceMotion?
                    new DoubleAnimation(.7,1,TimeSpan.FromMilliseconds(170)){FillBehavior=FillBehavior.Stop}:null);
                return;
            }
            var previous=article;
            article=page==credits?acknowledgements:legal;
            if(article.Document!=page)article.Document=page;
            if(previous==article)return;
            bool reverse=reveal!=null;
            double h=pages.ActualHeight,w=pages.ActualWidth;
            const double feather=19;
            double from=reverse?reveal.Y:previous==legal?h+feather:-feather;
            double to=article==legal?h+feather:-feather;
            article.Visibility=Visibility.Visible;
            previous.IsHitTestVisible=false;
            article.IsHitTestVisible=true;
            if(!reverse)article.ScrollToHome();
            if(!presented || !IsVisible || !LensWindow.WorkspaceMotion || WindowState==WindowState.Minimized ||
               h<1 || w<1 || Math.Abs(from-to)<.5){
                if(!presented)tabMotion.Stop();
                EndReveal();return;
            }
            // A common moving seam exposes one live document while retiring the
            // other. The scroll offset and text layout survive a rapid reversal.
            if(reverse)reveal.BeginAnimation(TranslateTransform.YProperty,null);
            var sweep=reveal=new TranslateTransform(0,from);
            // Clip also limits hyperlink hit testing. The soft edge keeps partial
            // lines of type from colliding even when the two scroll positions differ.
            acknowledgements.Clip=new RectangleGeometry(new Rect(0,0,w,h+feather),0,0,sweep);
            legal.Clip=new RectangleGeometry(new Rect(0,-h-feather,w,h+feather),0,0,sweep);
            acknowledgements.OpacityMask=PageEdge(sweep,feather);
            legal.OpacityMask=PageEdge(sweep,-feather);
            var motion=new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(114+158*Math.Abs(to-from)/(h+2*feather))){
                EasingFunction=new SineEase{EasingMode=EasingMode.EaseOut}};
            motion.Completed+=delegate{if(reveal==sweep)EndReveal();};
            sweep.BeginAnimation(TranslateTransform.YProperty,motion);
        }
        static Brush PageEdge(TranslateTransform sweep,double depth)
        {
            return new LinearGradientBrush(Colors.Transparent,Colors.White,new Point(),new Point(0,depth)){
                MappingMode=BrushMappingMode.Absolute,Transform=sweep};
        }
        void EndReveal()
        {
            if(legal==null)return;
            if(reveal!=null){reveal.BeginAnimation(TranslateTransform.YProperty,null);reveal=null;}
            acknowledgements.Clip=legal.Clip=null;
            acknowledgements.OpacityMask=legal.OpacityMask=null;
            (article==legal?acknowledgements:legal).Visibility=Visibility.Collapsed;
        }
        internal void StopPageMotion()
        {
            if(tabMotion!=null)tabMotion.Stop();
            EndReveal();
        }
        static string ReadResource(string name)
        {
            using(var stream=AppAssembly.GetManifestResourceStream(name))
            using(var reader=new StreamReader(stream))return reader.ReadToEnd();
        }
        void AddCredits()
        {
            foreach(var line in ReadResource("Pisces.Credits").Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries)){
                if(line.StartsWith("# "))continue;
                if(line.StartsWith("## ")){Heading(credits,line.Substring(3));continue;}
                var text=Paragraph(credits);
                int pos=0;
                foreach(Match match in Link.Matches(line)){
                    if(match.Index>pos)text.Inlines.Add(line.Substring(pos,match.Index-pos));
                    var uri=new Uri(match.Groups[2].Value);
                    var link=new Hyperlink(new Run(match.Groups[1].Value)) {NavigateUri=uri,Foreground=(Brush)FindResource("Accent"),ToolTip=uri.AbsoluteUri};
                    link.RequestNavigate+=delegate(object sender,System.Windows.Navigation.RequestNavigateEventArgs e){
                        e.Handled=true;
                        try {Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri){UseShellExecute=true});}
                        catch(Win32Exception){MessageBox.Show(this,e.Uri.AbsoluteUri,"无法打开浏览器");}
                    };
                    text.Inlines.Add(link);pos=match.Index+match.Length;
                }
                text.Inlines.Add(line.Substring(pos));
            }
        }
        void AddLicenses()
        {
            Heading(licenses,"Pisces · MIT License");
            Paragraph(licenses).Inlines.Add("MIT 适用于 ykz-ykz 的 Pisces 原创代码。词库、模型和第三方组件沿用各自许可证。");
            Paragraph(licenses).Inlines.Add(ReadResource("Pisces.License").Trim());
            AddZipTerms("Pisces.Fonts","LICENSE","HarmonyOS Sans · 英文标题与学习卡片");
            Heading(licenses,"英语构词数据");
            Paragraph(licenses).Inlines.Add(ReadResource("Pisces.Morph.Notice").Trim());
            AddZipTerms("Pisces.IPA","ipa-license.txt","ipa-dict");
            AddZipTerms("Pisces.IPA","cmu-ipa-license.txt","cmudict-ipa");
            AddZipTerms("Pisces.IPA","cmu-license.txt","CMUdict");
            AddZipTerms("Pisces.Morph.Gloss","ECDICT-LICENSE.txt","ECDICT");
            Heading(licenses,"Html Agility Pack · 剪贴板与发布说明解析");
            Paragraph(licenses).Inlines.Add(ReadResource("Pisces.HtmlParser.License").Trim());
        }
        void AddZipTerms(string resource,string file,string name)
        {
            Heading(licenses,name);
            using(var stream=AppAssembly.GetManifestResourceStream(resource))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
            using(var reader=new StreamReader(zip.GetEntry(file).Open()))Paragraph(licenses).Inlines.Add(reader.ReadToEnd().Trim());
        }
        void Heading(FlowDocument parent,string value)
        {
            parent.Blocks.Add(new Paragraph(new Run(value)) {FontSize=16,FontWeight=FontWeights.SemiBold,
                Foreground=(Brush)FindResource("Ink"),Margin=new Thickness(0,parent.Blocks.Count==0?0:10,6,8),KeepWithNext=true});
        }
        Paragraph Paragraph(FlowDocument parent)
        {
            var text=new Paragraph {FontSize=13.5,LineHeight=23,
                Foreground=(Brush)FindResource("Ink"),Margin=new Thickness(0,0,9,10)};
            parent.Blocks.Add(text);return text;
        }
    }
}
