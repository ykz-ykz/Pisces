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
        readonly RichTextBox article=new RichTextBox {IsReadOnly=true,IsDocumentEnabled=true,IsReadOnlyCaretVisible=false,
            Background=Brushes.Transparent,BorderThickness=new Thickness(),Padding=new Thickness(),VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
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
            Resources.MergedDictionaries.Add(theme);
            Background=(Brush)theme["AppBackdrop"];
            FontFamily=new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");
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
            var minimize=Caption("最小化","M3 8 H13");
            var maximize=Caption("最大化","M5.5,2.5 H10.5 Q13.5,2.5 13.5,5.5 V10.5 Q13.5,13.5 10.5,13.5 H5.5 Q2.5,13.5 2.5,10.5 V5.5 Q2.5,2.5 5.5,2.5 Z");
            var close=Caption("关闭","M3.5 3.5 L12.5 12.5 M12.5 3.5 L3.5 12.5","CaptionClose");
            actions.Children.Add(minimize);actions.Children.Add(maximize);actions.Children.Add(close);
            minimize.Click+=delegate{SystemCommands.MinimizeWindow(this);};
            maximize.Click+=delegate{if(WindowState==WindowState.Maximized)SystemCommands.RestoreWindow(this);else SystemCommands.MaximizeWindow(this);};
            close.Click+=delegate{Close();};
            var glyph=(System.Windows.Shapes.Path)maximize.Content;
            var square=glyph.Data;
            var restore=Geometry.Parse("M5.5 4 Q5.5 2 8 2 H11.5 Q14 2 14 4.5 V8 Q14 10.5 12 10.5 M4.5 5.5 H8 Q10.5 5.5 10.5 8 V11.5 Q10.5 14 8 14 H4.5 Q2 14 2 11.5 V8 Q2 5.5 4.5 5.5 Z");
            Action fit=delegate{
                var source=PresentationSource.FromVisual(this) as HwndSource;
                if(source!=null && IsVisible && WindowState!=WindowState.Minimized)LensWindow.FitWindowFrame(this,root,source);
            };
            StateChanged+=delegate{
                bool full=WindowState==WindowState.Maximized;
                glyph.Data=full?restore:square;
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
            var strip=new Border {Child=tabs,Padding=new Thickness(3),CornerRadius=new CornerRadius(owner is LensWindow && ((LensWindow)owner).RhineActive?0:12),Background=new SolidColorBrush(Color.FromArgb(125,255,255,255))};
            DockPanel.SetDock(strip,Dock.Left);header.Children.Add(strip);
            header.Children.Add(new TextBox {Text="作者  ykz-ykz",Style=(Style)theme["RecordText"],FontSize=12,Foreground=(Brush)theme["Muted"],VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Right});
            var card=new Border {Style=(Style)theme["Card"],Padding=new Thickness(18,14,9,14),Margin=new Thickness(17,0,17,17),Child=article,MaxWidth=820};
            Grid.SetRow(card,2);root.Children.Add(card);
            article.FocusVisualStyle=null;
            // WPF's vertical Track uses half this value as its minimum thumb height.
            article.Resources[SystemParameters.VerticalScrollBarButtonHeightKey]=44.0;
            article.Loaded+=delegate {
                var host=article.Template.FindName("PART_ContentHost",article) as ScrollViewer;
                if(host!=null && host.Tag==null){host.Tag=new ReaderScroll(host);}
            };
            foreach(var doc in new[]{credits,licenses}){doc.PagePadding=new Thickness(1,0,4,0);doc.FontFamily=FontFamily;doc.TextAlignment=TextAlignment.Left;}
            AddCredits();
            names.Checked+=delegate {SetPage(credits);};
            terms.Checked+=delegate {if(licenses.Blocks.Count==0)AddLicenses();SetPage(licenses);};
            names.IsChecked=true;
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;Close();}};
        }
        Button Caption(string label,string path,string style="CaptionAction")
        {
            var button=new Button {Style=(Style)FindResource(style),ToolTip=label,
                Content=new System.Windows.Shapes.Path {Style=(Style)FindResource("CaptionStroke"),Data=Geometry.Parse(path)}};
            System.Windows.Automation.AutomationProperties.SetName(button,label);
            return button;
        }
        void SetPage(FlowDocument page)
        {
            article.Document=page;article.ScrollToHome();
            if(IsLoaded && LensWindow.WorkspaceMotion)
                article.BeginAnimation(OpacityProperty,new System.Windows.Media.Animation.DoubleAnimation(.7,1,TimeSpan.FromMilliseconds(170))
                    {FillBehavior=System.Windows.Media.Animation.FillBehavior.Stop});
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
            Heading(licenses,"英语构词数据");
            Paragraph(licenses).Inlines.Add(ReadResource("Pisces.Morph.Notice").Trim());
            AddZipTerms("Pisces.IPA","ipa-license.txt","ipa-dict");
            AddZipTerms("Pisces.IPA","cmu-ipa-license.txt","cmudict-ipa");
            AddZipTerms("Pisces.IPA","cmu-license.txt","CMUdict");
            AddZipTerms("Pisces.Morph.Gloss","ECDICT-LICENSE.txt","ECDICT");
            Heading(licenses,"Html Agility Pack · GitHub 发布说明解析");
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
