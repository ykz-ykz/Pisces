using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Markup;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        UpdateWindow updateWindow;
        bool checkingUpdate,manualUpdate;
        string updateHint;
        Version skippedUpdate;
        readonly CancellationTokenSource updateLifetime=new CancellationTokenSource();
        void WireUpdates()
        {
            if(updateHint!=null)Part<TextBlock>("UpdateHint").Text=updateHint;
            Part<Image>("AboutIcon").Source=(System.Windows.Media.ImageSource)view.Resources["BrandSymbol"];
            Part<TextBlock>("AboutVersion").Text="Windows x64  ·  版本 "+GitHubUpdate.Current;
            ((Hyperlink)view.FindName("ProjectLink")).Click+=delegate {ReleaseHtml.OpenLink(new Uri(GitHubUpdate.Repository));};
            Click("CheckUpdate",()=>CheckUpdates(true));
            Click("AboutCredits",()=>OpenAbout(false));
            Click("AboutLicense",()=>OpenAbout(true));
        }
        void SetUpdateHint(string text)
        {
            updateHint=text;
            if(view!=null)Part<TextBlock>("UpdateHint").Text=text;
        }
        internal async void CheckUpdates(bool manual,System.Threading.Tasks.Task<GitHubRelease> lookup=null)
        {
            if(quitting)return;
            if(updateWindow!=null){if(manual)updateWindow.Activate();return;}
            manualUpdate|=manual;
            if(manual)SetUpdateHint("正在检查更新…");
            if(checkingUpdate)return;
            checkingUpdate=true;
            try {
                var release=await (lookup ?? GitHubUpdate.Latest(updateLifetime.Token));
                if(quitting)return;
                if(release==null || release.Version<=GitHubUpdate.Current){
                    SetUpdateHint(release==null?"暂无公开发布版本。":"已是最新版本 "+GitHubUpdate.Current);return;
                }
                SetUpdateHint("可更新至 "+release.Version);
                if(!manualUpdate && (Equals(release.Version,skippedUpdate) || GitHubUpdate.Ignored(release.Version)))return;
                EnsureWorkspace();
                var dialog=new UpdateWindow(this,view.Resources,release,GitHubUpdate.Current);
                updateWindow=dialog;
                dialog.Closed+=delegate {skippedUpdate=release.Version;updateWindow=null;};
                dialog.Installed+=delegate {quitting=true;Close();Application.Current.Shutdown();};
                dialog.Show();
            }catch(Exception ex){
                if(!quitting)SetUpdateHint(ex is OperationCanceledException?"检查更新超时，可稍后重试。":"暂时无法检查更新，可在项目发布页查看。");
            }finally{checkingUpdate=false;manualUpdate=false;}
        }
    }

    internal sealed class UpdateWindow : Window
    {
        readonly Grid root;
        readonly GitHubRelease release;
        bool installing,finished;
        internal event Action Installed;
        T Find<T>(string name) where T:class{return (T)root.FindName(name);}
        internal UpdateWindow(Window owner,ResourceDictionary theme,GitHubRelease release,Version current)
        {
            this.release=release;
            Title="Pisces · 软件更新";Icon=owner.Icon;
            if(owner.IsVisible){Owner=owner;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;}
            else WindowStartupLocation=WindowStartupLocation.CenterScreen;
            var area=SystemParameters.WorkArea;
            Width=Math.Min(564,area.Width);Height=Math.Min(472,area.Height);
            MinWidth=Math.Min(400,area.Width);MinHeight=Math.Min(320,area.Height);
            Resources.MergedDictionaries.Add(theme);
            UiFonts.Apply(this);
            UseLayoutRounding=true;
            using(var stream=typeof(UpdateWindow).Assembly.GetManifestResourceStream("Pisces.Update.xaml"))root=(Grid)XamlReader.Load(stream);
            Content=root;
            DateTimeOffset date;
            string published=DateTimeOffset.TryParse(release.published_at,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out date)?
                "   ·   "+date.ToLocalTime().ToString("yyyy-MM-dd")+" 发布":"";
            Find<TextBlock>("Versions").Text=current+"   →   "+release.Version+published;
            Find<TextBlock>("ReleaseTitle").Text=String.IsNullOrWhiteSpace(release.name)?"更新说明":release.name;
            Find<Hyperlink>("ReleaseLink").Click+=delegate {ReleaseHtml.OpenLink(new Uri(release.Page));};
            var notes=Find<RichTextBox>("Notes");
            notes.Document=ReleaseNotes.Render(release);
            notes.Loaded+=delegate {
                var host=notes.Template.FindName("PART_ContentHost",notes) as ScrollViewer;
                if(host!=null && host.Tag==null)host.Tag=new ReaderScroll(host);
            };
            Find<Button>("SkipOnce").Click+=delegate {Close();};
            Find<Button>("SkipVersion").Click+=delegate {
                try{GitHubUpdate.Ignore(release.Version);Close();}
                catch(IOException){Status("无法保存忽略设置，可以选择忽略本次。");}
                catch(UnauthorizedAccessException){Status("无法保存忽略设置，可以选择忽略本次。");}
            };
            Find<Button>("Install").Click+=async delegate {await Install();};
            if(release.Asset==null){
                Find<Button>("Install").IsEnabled=false;Status("此版本没有可校验的 Windows 安装包，请在 GitHub 查看。");
            }
            PreviewKeyDown+=delegate(object sender,System.Windows.Input.KeyEventArgs e){
                if(!installing && e.Key==System.Windows.Input.Key.Escape){Close();e.Handled=true;}
            };
        }
        void Status(string value){Find<TextBlock>("Status").Text=value;}
        async Task Install()
        {
            if(installing)return;
            installing=true;
            foreach(string name in new[]{"SkipOnce","SkipVersion","Install"})Find<Button>(name).IsEnabled=false;
            try {
                Status("正在下载安装包…");
                using(var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3)))
                    await UpdateInstall.Prepare(release,new Progress<int>(p=>Status(p==100?"正在校验并准备重启…":"正在下载  "+p+"%")),timeout.Token);
                finished=true;
                if(Installed!=null)Installed();
            }catch(Exception ex){
                Status(ex is InvalidDataException?ex.Message:ex is UnauthorizedAccessException?"当前目录不可写。可从 GitHub 下载新版到可写目录。":
                    ex is IOException?"无法写入或替换程序，请检查安装目录后重试。":"下载未完成，请检查网络后重试。");
            }finally{
                if(!finished){installing=false;foreach(string name in new[]{"SkipOnce","SkipVersion","Install"})Find<Button>(name).IsEnabled=true;}
            }
        }
        protected override void OnClosing(CancelEventArgs e){if(installing && !finished)e.Cancel=true;base.OnClosing(e);}
    }
}
