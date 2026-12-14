using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        const int RecentBatchSize = 25;
        ObservableCollection<RecentChoice> recentRows=new ObservableCollection<RecentChoice>();
        string[] recentAllIds=new string[0];
        int recentLoadedCount;
        bool recentLoadingMore;
        RecentChoice recentChoice;
        RecentTranslation recentLoadedRow;
        int recentListRevision,recentItemRevision;
        bool RecentOpen {get{return view!=null && Part<Grid>("RecentPanel").Visibility==Visibility.Visible;}}

        void WireRecent()
        {
            WireSearch("RecentSearch",StartHistoryQuery);
            Click("OpenRecent",OpenRecent);
            Click("CloseRecent",CloseRecent);
            Click("Resume",delegate{CloseRecent();ShowReader();});
            Click("BackFromRecent",BackInRecent);
            Click("RecentCopy",CopyRecentTranslation);
            Click("RecentContinue",ContinueFromRecent);
            var list=Part<ListBox>("RecentRecords");
            list.ItemsSource=recentRows;
            list.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){
                var button=e.OriginalSource as Button;
                var choice=button==null?null:button.DataContext as RecentChoice;
                if(choice!=null && displayedHistoryRevision==recentListRevision)OpenRecentDetail(choice);
            }));
            list.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(OnRecentListScroll));
        }
        void OnRecentListScroll(object sender,ScrollChangedEventArgs e)
        {
            if(!RecentOpen || recentChoice!=null || recentLoadingMore || displayedHistoryRevision!=recentListRevision)return;
            if(e.ExtentHeight<=0)return;
            if(filteredHistory!=null){
                if(e.VerticalOffset+e.ViewportHeight>=e.ExtentHeight-140)AppendHistoryPage();
                return;
            }
            if(recentLoadedCount>=recentAllIds.Length)return;
            if(e.VerticalOffset+e.ViewportHeight>=e.ExtentHeight-140)
                LoadMoreRecent();
        }
        void OpenRecent()
        {
            SuspendSettings();
            CloseUsageHistory();CloseStudy();RequestOpen(false);
            if(RecentOpen){if(recentChoice!=null)BackInRecent();return;}
            Part<Grid>("RecentPanel").Visibility=Visibility.Visible;
            Part<Button>("Resume").Visibility=reading!=null?Visibility.Visible:Visibility.Collapsed;
            Part<TextBlock>("RecentListStatus").Text="";
            RecentStore.Local.Changed+=RecentChanged;
            RefreshRecentList();
            Part<Button>("CloseRecent").Focus();
        }
        void RecentChanged(string id)
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(delegate {
                if(!RecentOpen)return;
                if(recentChoice!=null && recentChoice.Id==id)LoadRecentDetail(recentChoice);
                InvalidateHistoryFilter();
                if(HasHistoryQuery)StartHistoryQuery();else UpdateOrInsertRecentRow(id);
            }));
        }
        async void UpdateOrInsertRecentRow(string id)
        {
            int revision=recentListRevision;
            try{
                var updated=await Task.Run(()=>RecentStore.Local.LoadChoice(id));
                if(revision!=recentListRevision || !RecentOpen || updated==null)return;
                for(int i=0;i<recentRows.Count;i++){
                    if(recentRows[i].Id==id){recentRows[i]=updated;return;}
                }
                RefreshRecentList();
            }catch(Exception ex){if(!RecentStore.ReadFailure(ex))throw;}
        }
        async void RefreshRecentList()
        {
            int revision=++recentListRevision;
            recentLoadingMore=false;
            var status=Part<TextBlock>("RecentListStatus");
            // Keep quick disk reads invisible, including when leaving mid-load.
            var delay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(160)};
            delay.Tick+=delegate {
                delay.Stop();
                if(revision==recentListRevision && RecentOpen && recentRows.Count==0){
                    status.Text="正在读取…";
                    RevealWorkspace(status,0,4);
                }
            };
            if(recentRows.Count==0)delay.Start();
            try{
                var ids=await Task.Run(()=>RecentStore.Local.Ids());
                if(revision!=recentListRevision || !RecentOpen)return;
                recentAllIds=ids;
                Part<TextBlock>("RecentCount").Text=ids.Length.ToString("N0")+" 条";
                if(ids.Length==0){
                    recentRows.Clear();
                    recentLoadedCount=0;
                    status.Text="暂无翻译记录";
                    return;
                }
                var firstBatch=await Task.Run(()=>RecentStore.Local.LoadBatch(ids,0,RecentBatchSize));
                if(revision!=recentListRevision || !RecentOpen)return;
                bool delayed=status.Text=="正在读取…";
                status.Text="";
                recentRows=new ObservableCollection<RecentChoice>(firstBatch);
                recentLoadedCount=Math.Min(ids.Length,RecentBatchSize);
                var list=Part<ListBox>("RecentRecords");
                list.ItemsSource=recentRows;
                if(recentRows.Count>0)list.ScrollIntoView(recentRows[0]);
                if(RhineActive)RevealRhineItems(list);
                else if(delayed && list.IsVisible)RevealWorkspace(list,0,6);
                PublishHistoryRows(revision);
            }catch(Exception ex){
                if(!RecentStore.ReadFailure(ex))throw;
                if(revision==recentListRevision)status.Text="暂时无法读取翻译记录。";
            }finally{delay.Stop();}
        }
        async void LoadMoreRecent()
        {
            if(recentLoadingMore || recentLoadedCount>=recentAllIds.Length)return;
            recentLoadingMore=true;
            int revision=recentListRevision;
            int offset=recentLoadedCount;
            var ids=recentAllIds;
            try{
                var batch=await Task.Run(()=>RecentStore.Local.LoadBatch(ids,offset,RecentBatchSize));
                if(revision!=recentListRevision || !RecentOpen)return;
                foreach(var item in batch)recentRows.Add(item);
                recentLoadedCount=Math.Min(ids.Length,offset+RecentBatchSize);
            }catch(Exception ex){
                if(!RecentStore.ReadFailure(ex))throw;
            }finally{
                if(revision==recentListRevision)recentLoadingMore=false;
            }
        }
        void OpenRecentDetail(RecentChoice choice)
        {
            recentChoice=choice;
            Part<Grid>("RecentOverview").Visibility=Visibility.Collapsed;
            var detail=Part<Grid>("RecentDetail");
            detail.Visibility=Visibility.Visible;
            Part<TextBlock>("RecentDetailTitle").Text=choice.Title;
            Part<TextBlock>("RecentDetailStatus").Text="正在读取…";
            Part<Button>("RecentCopy").IsEnabled=false;
            Part<Button>("RecentContinue").IsEnabled=false;
            Part<Button>("BackFromRecent").Focus();
            if(!RhineActive)RevealWorkspace(detail,DepthShift,0);
            LoadRecentDetail(choice);
        }
        async void LoadRecentDetail(RecentChoice choice)
        {
            int revision=++recentItemRevision;
            try{
                bool memoryOnly=false;
                var row=await Task.Run(()=>RecentStore.Local.Load(choice.Id,out memoryOnly));
                if(revision!=recentItemRevision || recentChoice!=choice)return;
                if(row==null || row.Blocks==null || row.Blocks.Any(b=>b==null)){
                    ClearRecentContent();Part<TextBlock>("RecentDetailStatus").Text="这条记录不完整。";return;
                }
                recentLoadedRow=row;
                var positions=Part<ListBox>("RecentPositions");
                bool showPositions=row.CaptureArea!=null || row.Blocks.Any(b=>b.Moved!=null);
                positions.ItemsSource=showPositions?row.Blocks:null;
                Part<Expander>("RecentLocations").Visibility=showPositions?Visibility.Visible:Visibility.Collapsed;
                string location=row.CaptureArea!=null?"  ·  范围 "+RecentBlock.Position(row.CaptureArea):
                    row.Blocks.Length==1 && row.Blocks[0].Bounds!=null?"  ·  "+row.Blocks[0].LocationLabel:"";
                string turnInfo=row.Turns!=null && row.Turns.Length>0 ? "  ·  "+row.Turns.Length+" 轮追问" : "";
                Part<TextBlock>("RecentInfo").Text=row.Blocks.Length+" 个文本块"+location+turnInfo+(memoryOnly?"  ·  未写入磁盘":"");
                RenderRecentDetail(row);
            }catch(Exception ex){
                if(!RecentStore.ReadFailure(ex))throw;
                if(revision==recentItemRevision){ClearRecentContent();Part<TextBlock>("RecentDetailStatus").Text="暂时无法读取这条翻译记录。";}
            }
        }
        void RenderRecentDetail(RecentTranslation row)
        {
            var body=Part<StackPanel>("RecentDetailBody");
            body.Children.Clear();
            Part<TextBlock>("RecentDetailStatus").Text="";

            string original=String.Join(Environment.NewLine+Environment.NewLine,row.Blocks.Select(b=>b.Original).Where(s=>!String.IsNullOrWhiteSpace(s)));
            string translated=String.Join(Environment.NewLine+Environment.NewLine,row.Blocks.Select(b=>b.Translated).Where(s=>!String.IsNullOrWhiteSpace(s)));

            Part<Button>("RecentCopy").IsEnabled=!String.IsNullOrWhiteSpace(translated);
            Part<Button>("RecentContinue").IsEnabled=!String.IsNullOrWhiteSpace(original) && !String.IsNullOrWhiteSpace(translated);

            if(!String.IsNullOrWhiteSpace(original))
            {
                bool hasContext=row.Blocks.Length==1 && (!String.IsNullOrWhiteSpace(row.Before) || !String.IsNullOrWhiteSpace(row.After));
                body.Children.Add(BuildSourceCard(hasContext ? row.Before : "", original, hasContext ? row.After : ""));
            }

            if(!String.IsNullOrWhiteSpace(translated))
                TableLayout.Populate(body,translated,text=>Selectable(text,18));

            if(!String.IsNullOrWhiteSpace(row.Expansion))
                body.Children.Add(new TextBlock { Text=row.Expansion, Foreground=Muted, FontSize=14, TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,3,0,0) });

            if(!String.IsNullOrWhiteSpace(row.Ipa))
                body.Children.Add(new TextBlock { Text=row.SecondLanguage=="en" ? Pronunciation.EnglishDisplay(row.Ipa) : row.Ipa,
                    Foreground=Muted, Margin=new Thickness(0,3,0,4) });

            if(row.Turns!=null && row.Turns.Length>0)
            {
                var ink=(Brush)view.FindResource("Ink");
                var line=(Brush)view.FindResource("Line");
                for(int i=0;i<row.Turns.Length;i++)
                {
                    var t=row.Turns[i];
                    if(t==null)continue;
                    foreach(var elem in BuildTurnElements(t.Question ?? "", t.Answer ?? "", ink, line, i==0))
                        body.Children.Add(elem);
                }
            }

            if(body.Children.Count==0)
                Part<TextBlock>("RecentDetailStatus").Text="这条记录没有保存正文。";

            Part<ScrollViewer>("RecentDetailScroll").ScrollToTop();
            if(RhineActive)RevealRhineGroup(body,33);
        }
        void CopyRecentTranslation()
        {
            if(recentLoadedRow==null || recentLoadedRow.Blocks==null)return;
            string translated=String.Join(Environment.NewLine+Environment.NewLine,
                recentLoadedRow.Blocks.Select(b=>b.Translated).Where(s=>!String.IsNullOrWhiteSpace(s)));
            if(String.IsNullOrWhiteSpace(translated))return;
            status.Text=CopyText(translated);
        }
        void ContinueFromRecent()
        {
            var row=recentLoadedRow;
            if(row==null || row.Blocks==null || row.Blocks.Length==0)return;
            string original=String.Join(Environment.NewLine+Environment.NewLine,row.Blocks.Select(b=>b.Original).Where(s=>!String.IsNullOrWhiteSpace(s)));
            string translated=String.Join(Environment.NewLine+Environment.NewLine,row.Blocks.Select(b=>b.Translated).Where(s=>!String.IsNullOrWhiteSpace(s)));
            if(String.IsNullOrWhiteSpace(original) || String.IsNullOrWhiteSpace(translated))return;

            var restored=new Reading {
                Selection=original,
                Before=row.Blocks.Length==1 ? (row.Before ?? "") : "",
                After=row.Blocks.Length==1 ? (row.After ?? "") : "",
                FirstLanguage=String.IsNullOrEmpty(row.FirstLanguage) ? preferences.FirstLanguage : row.FirstLanguage,
                SecondLanguage=String.IsNullOrEmpty(row.SecondLanguage) ? preferences.SecondLanguage : row.SecondLanguage,
                Model=preferences.ActiveRoute,
                RecentId=row.Id,
                UsageActivity="继续追问"
            };
            string dir=String.IsNullOrWhiteSpace(row.Direction) ? restored.SecondLanguage+"-"+restored.FirstLanguage : row.Direction;
            var result=Translation.Single(restored,dir,translated,row.Ipa);
            result.expansion=row.Expansion;
            if(!String.IsNullOrWhiteSpace(row.Ipa))result.ipa=row.Ipa;
            restored.Result=result;
            restored.History.Add(Reading.Turn("model_output",translated));
            if(row.Turns!=null)
            {
                foreach(var t in row.Turns)
                {
                    if(t==null)continue;
                    restored.History.Add(Reading.Turn("user_input",t.Question ?? ""));
                    restored.History.Add(Reading.Turn("model_output",t.Answer ?? ""));
                }
            }
            CloseRecent();
            ReplaceReading(restored);
            ShowReader();
            question.Focus();
        }
        void ClearRecentContent()
        {
            recentLoadedRow=null;
            Part<StackPanel>("RecentDetailBody").Children.Clear();
            Part<TextBlock>("RecentDetailStatus").Text="";
            Part<TextBlock>("RecentInfo").Text="";
            Part<ListBox>("RecentPositions").ItemsSource=null;
            Part<Button>("RecentCopy").IsEnabled=false;
            Part<Button>("RecentContinue").IsEnabled=false;
            var locations=Part<Expander>("RecentLocations");
            locations.IsExpanded=false;locations.Visibility=Visibility.Collapsed;
        }
        void BackInRecent()
        {
            var previous=recentChoice;
            if(previous==null){CloseRecent();return;}
            LeaveRecentDetail();
            // Mirror the detail's entrance: the list returns from the opposite side.
            if(RhineActive)RevealRhineGroup(Part<Grid>("RecentOverview"),12);
            else RevealWorkspace(Part<Grid>("RecentOverview"),-DepthShift,0);
            var list=Part<ListBox>("RecentRecords");
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                if(!RecentOpen || recentChoice!=null || !list.IsVisible || !recentRows.Contains(previous))return;
                list.ScrollIntoView(previous);
                list.UpdateLayout();
                var item=list.ItemContainerGenerator.ContainerFromItem(previous) as ListBoxItem;
                var button=item==null?null:FindVisual<Button>(item);
                if(button!=null)button.Focus();
            }));
        }
        void LeaveRecentDetail()
        {
            recentItemRevision++;recentChoice=null;
            Part<Grid>("RecentDetail").Visibility=Visibility.Collapsed;
            Part<Grid>("RecentOverview").Visibility=Visibility.Visible;
            ClearRecentContent();
        }
        void CloseRecent()
        {
            if(!RecentOpen)return;
            CancelHistoryQuery();
            InvalidateHistoryFilter();
            Part<Grid>("RecentPanel").Visibility=Visibility.Collapsed;
            Part<TextBox>("RecentSearch").Clear();
            Part<TextBlock>("RecentCount").Text="";
            recentListRevision++;
            recentLoadingMore=false;
            RecentStore.Local.Changed-=RecentChanged;
            LeaveRecentDetail();
            recentRows.Clear();
            recentAllIds=new string[0];
            recentLoadedCount=0;
            if(!quitting)Part<Button>(editing?"Cancel":"OpenRecent").Focus();
        }
    }
}
