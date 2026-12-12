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
            Width=Math.Min(540,area.Width);Height=Math.Min(545,area.Height);
            MinWidth=Math.Min(340,area.Width);MinHeight=Math.Min(310,area.Height);
            Resources.MergedDictionaries.Add(theme);
            Background=(Brush)theme["AppBackdrop"];
            FontFamily=owner.FontFamily;
            var root=new Grid {Margin=new Thickness(20,17,16,14)};
            root.RowDefinitions.Add(new RowDefinition {Height=GridLength.Auto});root.RowDefinitions.Add(new RowDefinition());
            var header=new DockPanel {Margin=new Thickness(0,0,4,14)};
            var identity=new StackPanel();
            var title=new TextBlock {Text="Pisces",FontSize=28,FontWeight=FontWeights.SemiBold,Foreground=(Brush)theme["Ink"]};
            identity.Children.Add(title);
            identity.Children.Add(new TextBox {Text="作者  ykz-ykz",Style=(Style)theme["RecordText"],FontSize=13,Foreground=(Brush)theme["Muted"]});
            var signature=new StackPanel {Orientation=Orientation.Horizontal};
            signature.Children.Add(new Image {Source=(System.Windows.Media.ImageSource)theme["BrandSymbol"],Width=34,Height=34,Margin=new Thickness(0,0,10,0),VerticalAlignment=VerticalAlignment.Center});
            signature.Children.Add(identity);DockPanel.SetDock(signature,Dock.Left);header.Children.Add(signature);
            var tabs=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            names.Content="项目致谢";terms.Content="开源许可";
            foreach(var tab in new[]{names,terms}){tab.Style=(Style)theme["ChartChoice"];tab.GroupName="AboutPages";}
            tabs.Children.Add(names);tabs.Children.Add(terms);
            header.Children.Add(new Border {Child=tabs,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Center,
                Padding=new Thickness(3),CornerRadius=new CornerRadius(7),Background=(Brush)theme["JadeTint"]});
            root.Children.Add(header);
            var card=new Border {Style=(Style)theme["Card"],Padding=new Thickness(15,4,8,10),Margin=new Thickness(),Child=article};
            Grid.SetRow(card,1);root.Children.Add(card);
            var surface=new Grid {Background=Background};surface.Children.Add(root);
            Content=surface;
            article.Loaded+=delegate {
                var host=article.Template.FindName("PART_ContentHost",article) as ScrollViewer;
                if(host!=null && host.Tag==null){host.Tag=new ReaderScroll(host);}
            };
            foreach(var doc in new[]{credits,licenses}){doc.PagePadding=new Thickness();doc.FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI");}
            AddCredits();
            names.Checked+=delegate {SetPage(credits);};
            terms.Checked+=delegate {if(licenses.Blocks.Count==0)AddLicenses();SetPage(licenses);};
            names.IsChecked=true;
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;Close();}};
        }
        void SetPage(FlowDocument page)
        {
            article.Document=page;article.ScrollToHome();
            if(IsLoaded && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast)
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
            parent.Blocks.Add(new Paragraph(new Run(value)) {FontSize=17,FontWeight=FontWeights.SemiBold,
                Foreground=(Brush)FindResource("Ink"),Margin=new Thickness(0,12,5,7),KeepWithNext=true});
        }
        Paragraph Paragraph(FlowDocument parent)
        {
            var text=new Paragraph {FontSize=13,LineHeight=21,
                Foreground=(Brush)FindResource("Ink"),Margin=new Thickness(0,0,7,8)};
            parent.Blocks.Add(text);return text;
        }
    }
}
