using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        bool updatingMonths;
        int historyRevision;
        string usageKey=UsagePeriod.Today,usageModel;
        UsagePeriod usageData;
        UsageTrend trend;
        DateTime usageHour;
        readonly DispatcherTimer usageClock=new DispatcherTimer {Interval=TimeSpan.FromSeconds(20)};
        readonly DispatcherTimer usageChanges=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(120)};
        readonly DispatcherTimer usageLoadingDelay=new DispatcherTimer {Interval=TimeSpan.FromMilliseconds(150)};
        bool UsageOpen {get{return view!=null && Part<Grid>("UsagePanel").Visibility==Visibility.Visible;}}
        bool UsageDetailsOpen {get{return Part<Grid>("UsageDrilldown").Visibility==Visibility.Visible;}}

        void WireUsage()
        {
            trend=new UsageTrend(Part<TextBlock>("TrendReadout"));
            Part<Grid>("TrendHost").Children.Add(trend);
            Click("OpenUsage",OpenUsageHistory);
            Click("BackFromUsage",BackInUsage);
            Click("UsageDetails",()=>ShowUsageDetails(null));
            Part<ItemsControl>("UsageModels").AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){
                var button=e.OriginalSource as Button;
                if(button!=null)ShowUsageDetails(button.Tag as string);
            }));
            foreach(string name in new[]{"TrendRequests","TrendTokens"})
                Part<RadioButton>(name).Checked+=delegate {if(usageData!=null)DrawUsageTrend(true);};
            foreach(string name in new[]{"RankRequests","RankTokens"})
                Part<RadioButton>(name).Checked+=delegate {if(usageData!=null)ShowUsageModels(true);};
            var picker=Part<ComboBox>("UsageMonth");
            picker.SelectionChanged+=delegate {
                var period=picker.SelectedItem as string;
                if(!UsageOpen || updatingMonths || period==null || usageKey==period)return;
                usageKey=period;RefreshUsageHistory();
            };
            usageChanges.Tick+=delegate {usageChanges.Stop();if(UsageOpen)RefreshUsageHistory();};
            usageLoadingDelay.Tick+=delegate {usageLoadingDelay.Stop();if(UsageOpen)Part<Border>("UsageLoading").Visibility=Visibility.Visible;};
            usageClock.Tick+=delegate {
                DateTime now=DateTime.Now;
                if(now.Date!=usageHour.Date || now.Hour!=usageHour.Hour)RefreshUsageHistory();
            };
        }
        void OpenUsageHistory()
        {
            SuspendSettings();CloseRecent();CloseStudy();RequestOpen(false);
            if(UsageOpen){if(UsageDetailsOpen)BackInUsage();return;}
            Part<Grid>("UsagePanel").Visibility=Visibility.Visible;
            usageModel=null;usageKey=UsagePeriod.Today;
            ShowUsageDepth(false,false);
            Part<ScrollViewer>("UsageOverview").ScrollToTop();
            UsageHistory.Local.Changed+=OnUsageChanged;
            RecentStore.Local.Changed+=OnRecentUsageChanged;
            usageClock.Start();RefreshUsageHistory();
            Part<ComboBox>("UsageMonth").Focus();
        }
        void OnRecentUsageChanged(string id){OnUsageChanged();}
        void OnUsageChanged()
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(delegate {
                if(WindowState!=WindowState.Minimized && UsageOpen && !usageChanges.IsEnabled)usageChanges.Start();
            }));
        }
        async void RefreshUsageHistory()
        {
            int revision=++historyRevision;
            string key=usageKey;
            if(usageData==null || usageData.Key!=key){
                // Most periods load within a frame or two. Only cover the old figures when
                // reading actually takes a while, so a quick switch doesn't flash.
                usageLoadingDelay.Stop();usageLoadingDelay.Start();
                Part<TextBlock>("UsageWarning").Visibility=Visibility.Collapsed;
            }
            var now=DateTime.Now;usageHour=now;
            string[] periods=null;
            var data=await Task.Run(()=>UsagePeriod.Read(key,now,out periods));
            if(!UsageOpen || revision!=historyRevision)return;
            usageLoadingDelay.Stop();
            Part<Border>("UsageLoading").Visibility=Visibility.Collapsed;
            bool animate=usageData==null || usageData.Key!=key;
            usageData=data;
            var picker=Part<ComboBox>("UsageMonth");
            updatingMonths=true;
            try {
                if(!picker.Items.Cast<string>().SequenceEqual(periods))picker.ItemsSource=periods;
                picker.SelectedItem=key;
            } finally {updatingMonths=false;}
            Part<TextBlock>("TodayTranslations").Text=data.TranslationsToday.HasValue?data.TranslationsToday.Value.ToString("N0"):"—";
            Part<TextBlock>("PeriodRequests").Text=data.Total.Requests.ToString("N0");
            var tokens=Part<TextBlock>("PeriodTokens");
            var caption=Part<TextBlock>("TokenCaption");
            tokens.Text=data.Total.Value(true).HasValue?data.Total.Tokens.ToString("N0"):"—";
            caption.Text=data.Total.Missing>0?"已知 Token":"Token 用量";
            string coverage=data.Total.Missing>0
                ? data.Total.Missing.ToString("N0")+" 次请求缺少可统计的 Token 总量"
                : null;
            tokens.ToolTip=coverage==null?tokens.Text:tokens.Text+" · "+coverage;
            caption.ToolTip=coverage;
            Part<TextBlock>("UsageWarning").Text=data.Warning;
            Part<TextBlock>("UsageWarning").Visibility=String.IsNullOrEmpty(data.Warning)?Visibility.Collapsed:Visibility.Visible;
            Part<TextBlock>("ModelEmpty").Visibility=data.Models.Length==0?Visibility.Visible:Visibility.Collapsed;
            ShowUsageModels(animate && !UsageDetailsOpen);
            ShowTokenSplit(data);
            if(UsageDetailsOpen)BindUsageRows();
            else DrawUsageTrend(animate);
        }
        void ShowUsageModels(bool animate)
        {
            var data=usageData;
            Part<ItemsControl>("UsageModels").ItemsSource=Part<RadioButton>("RankTokens").IsChecked==true?data.TokenModels:data.Models;
            if(animate && WorkspaceMotion)Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>RevealModelBars(data)));
        }
        void RevealModelBars(UsagePeriod data)
        {
            if(usageData!=data || UsageDetailsOpen || !UsageOpen)return;
            var models=Part<ItemsControl>("UsageModels");
            var slots=RhineActive?RhineOrder(Math.Min(7,models.Items.Count)):null;
            for(int i=0;i<models.Items.Count;i++){
                var item=models.ItemContainerGenerator.ContainerFromIndex(i) as ContentPresenter;
                if(item==null)continue;
                if(slots!=null && i<slots.Length)ExposeRhinePlate(item,32+slots[i]*33);
                item.ApplyTemplate();
                var progress=FindVisual<ProgressBar>(item);
                if(progress==null)continue;
                progress.ApplyTemplate();
                var bar=progress.Template.FindName("PART_Indicator",progress) as Border;
                if(bar==null)continue;
                var scale=new ScaleTransform();
                bar.RenderTransform=scale;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,Transition(0,1,280));
            }
        }
        void ShowTokenSplit(UsagePeriod data)
        {
            Part<Border>("TokenSplitCard").Visibility=data.Total.Requests==0?Visibility.Collapsed:Visibility.Visible;
            var strip=Part<Grid>("TokenSplit");
            strip.Visibility=data.Input+data.Output==0?Visibility.Collapsed:Visibility.Visible;
            // Normalize before assigning WPF star widths to accommodate large totals.
            double sum=Math.Max(1,(double)data.Input+data.Output);
            strip.ColumnDefinitions[0].Width=new GridLength(data.Input/sum,GridUnitType.Star);
            strip.ColumnDefinitions[1].Width=new GridLength(data.Output/sum,GridUnitType.Star);
            Part<TextBlock>("SplitInput").Text="输入  "+(data.WithBreakdown==0?"—":data.Input.ToString("N0"));
            Part<TextBlock>("SplitOutput").Text="输出  "+(data.WithBreakdown==0?"—":data.Output.ToString("N0"));
            string text=data.WithBreakdown==0?"此时段没有请求同时返回输入和输出数。":
                data.WithBreakdown<data.Total.Requests?"覆盖 "+data.WithBreakdown+" / "+data.Total.Requests+" 次请求":"";
            if(data.WithThought>0)text+=(text.Length>0?"   ·   ":"")+"输出中已报告的思考用量  "+data.Thought.ToString("N0");
            var note=Part<TextBlock>("SplitNote");note.Text=text;
            note.Visibility=text.Length==0?Visibility.Collapsed:Visibility.Visible;
        }
        void DrawUsageTrend(bool animate)
        {
            Part<TextBlock>("TrendUnit").Text=usageData.Hourly?"按小时":"按日";
            trend.Display(usageData,Part<RadioButton>("TrendTokens").IsChecked==true,animate);
        }
        void ShowUsageDetails(string model)
        {
            usageModel=model;
            ShowUsageDepth(true,true);
            if(usageData!=null)BindUsageRows();
            Part<Button>("BackFromUsage").Focus();
        }
        void BindUsageRows()
        {
            var rows=usageModel==null?usageData.Rows:usageData.Rows.Where(row=>UsagePeriod.ModelName(row)==usageModel).ToArray();
            Part<ListBox>("UsageRows").ItemsSource=rows;
            if(RhineActive)RevealRhineItems(Part<ListBox>("UsageRows"));
            Part<TextBlock>("UsageSummary").Text=(usageModel??"全部模型")+"   ·   "+rows.Length.ToString("N0")+" 次请求";
            Part<TextBlock>("UsageEmpty").Visibility=rows.Length==0?Visibility.Visible:Visibility.Collapsed;
        }
        void ShowUsageDepth(bool details,bool animate)
        {
            var overview=Part<ScrollViewer>("UsageOverview");
            var list=Part<Grid>("UsageDrilldown");
            overview.Visibility=details?Visibility.Collapsed:Visibility.Visible;
            list.Visibility=details?Visibility.Visible:Visibility.Collapsed;
            Part<Button>("BackFromUsage").Visibility=list.Visibility;
            Part<TextBlock>("UsageTitle").Text=details?"请求明细":"用量记录";
            if(animate && RhineActive){if(!details)RevealRhineGroup(overview.Content as Panel,19);}
            else if(animate)RevealWorkspace(details?(FrameworkElement)list:overview,details?DepthShift:-DepthShift,0);
        }
        void BackInUsage()
        {
            if(!UsageDetailsOpen){CloseUsageHistory();return;}
            ShowUsageDepth(false,true);
            if(usageData!=null)DrawUsageTrend(false);
            var models=Part<ItemsControl>("UsageModels");
            var row=usageModel==null?null:models.Items.OfType<UsageModel>().FirstOrDefault(m=>m.Name==usageModel);
            var item=row==null?null:models.ItemContainerGenerator.ContainerFromItem(row) as ContentPresenter;
            if(item!=null && item.MoveFocus(new System.Windows.Input.TraversalRequest(System.Windows.Input.FocusNavigationDirection.First)))return;
            Part<Button>("UsageDetails").Focus();
        }
        void CloseUsageHistory()
        {
            if(!UsageOpen)return;
            historyRevision++;usageClock.Stop();usageChanges.Stop();usageLoadingDelay.Stop();
            Part<Border>("UsageLoading").Visibility=Visibility.Collapsed;
            UsageHistory.Local.Changed-=OnUsageChanged;
            RecentStore.Local.Changed-=OnRecentUsageChanged;
            Part<Grid>("UsagePanel").Visibility=Visibility.Collapsed;
            Part<ListBox>("UsageRows").ItemsSource=null;
            Part<ItemsControl>("UsageModels").ItemsSource=null;
            trend.Clear();
            usageData=null;
            if(!quitting)Part<Button>(editing?"Cancel":"OpenUsage").Focus();
        }
    }
}
