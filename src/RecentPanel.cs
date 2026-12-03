using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        ObservableCollection<RecentChoice> recentRows=new ObservableCollection<RecentChoice>();
        RecentChoice recentChoice;
        RecentBlock[] recentBlocks;
        int recentListRevision,recentItemRevision;
        bool RecentOpen {get{return view!=null && Part<Grid>("RecentPanel").Visibility==Visibility.Visible;}}

        void WireRecent()
        {
            Click("OpenRecent",OpenRecent);
            Click("CloseRecent",CloseRecent);
            Click("Resume",delegate{CloseRecent();ShowReader();});
            Click("BackFromRecent",BackInRecent);
            var list=Part<ListBox>("RecentRecords");
            list.ItemsSource=recentRows;
            list.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(delegate(object sender,RoutedEventArgs e){
                var button=e.OriginalSource as Button;
                var choice=button==null?null:button.DataContext as RecentChoice;
                if(choice!=null)OpenRecentDetail(choice);
            }));
            Part<RadioButton>("RecentOriginalTab").Checked+=delegate {ShowRecentText(true);};
            Part<RadioButton>("RecentTranslationTab").Checked+=delegate {ShowRecentText(true);};
        }
        void OpenRecent()
        {
            SuspendSettings();
            CloseUsageHistory();RequestOpen(false);
            if(RecentOpen){if(recentChoice!=null)BackInRecent();return;}
            Part<Grid>("RecentPanel").Visibility=Visibility.Visible;
            Part<Button>("Resume").Visibility=reading!=null?Visibility.Visible:Visibility.Collapsed;
            Part<TextBlock>("RecentListStatus").Text="正在读取…";
            RecentStore.Local.Changed+=RecentChanged;
            RefreshRecentList();
            Part<Button>("CloseRecent").Focus();
        }
        void RecentChanged(string id)
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(delegate {
                if(!RecentOpen)return;
                if(recentChoice!=null && recentChoice.Id==id)LoadRecentDetail(recentChoice);
                if(!recentRows.Any(r=>r.Id==id))RefreshRecentList();
            }));
        }
        async void RefreshRecentList()
        {
            int revision=++recentListRevision;
            var status=Part<TextBlock>("RecentListStatus");
            try{
                var choices=await Task.Run(()=>RecentStore.Local.Choices());
                if(revision!=recentListRevision || !RecentOpen)return;
                status.Text=choices.Length==0?"暂无翻译记录":"";
                if(recentRows.Count==0){
                    recentRows=new ObservableCollection<RecentChoice>(choices);
                    Part<ListBox>("RecentRecords").ItemsSource=recentRows;
                    return;
                }
                // Both lists are newest first. Keep existing row containers under the pointer.
                int index=0;
                foreach(var choice in choices){
                    while(index<recentRows.Count && String.CompareOrdinal(recentRows[index].Id,choice.Id)>0)
                        recentRows.RemoveAt(index);
                    if(index==recentRows.Count || recentRows[index].Id!=choice.Id)recentRows.Insert(index,choice);
                    index++;
                }
                while(recentRows.Count>index)recentRows.RemoveAt(recentRows.Count-1);
            }catch(Exception ex){
                if(!RecentStore.ReadFailure(ex))throw;
                if(revision==recentListRevision)status.Text="暂时无法读取翻译记录。";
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
            Part<RadioButton>("RecentTranslationTab").IsChecked=true;
            Part<Button>("BackFromRecent").Focus();
            RevealWorkspace(detail,DepthShift,0);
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
                recentBlocks=row.Blocks;
                var positions=Part<ListBox>("RecentPositions");
                bool showPositions=row.CaptureArea!=null || row.Blocks.Any(b=>b.Moved!=null);
                positions.ItemsSource=showPositions?row.Blocks:null;
                Part<Expander>("RecentLocations").Visibility=showPositions?Visibility.Visible:Visibility.Collapsed;
                string location=row.CaptureArea!=null?"  ·  范围 "+RecentBlock.Position(row.CaptureArea):
                    row.Blocks.Length==1 && row.Blocks[0].Bounds!=null?"  ·  "+row.Blocks[0].LocationLabel:"";
                Part<TextBlock>("RecentInfo").Text=row.Blocks.Length+" 个文本块"+location+(memoryOnly?"  ·  未写入磁盘":"");
                ShowRecentText(false);
            }catch(Exception ex){
                if(!RecentStore.ReadFailure(ex))throw;
                if(revision==recentItemRevision){ClearRecentContent();Part<TextBlock>("RecentDetailStatus").Text="暂时无法读取这条翻译记录。";}
            }
        }
        void ShowRecentText(bool resetPosition)
        {
            bool original=Part<RadioButton>("RecentOriginalTab").IsChecked==true;
            var field=Part<TextBox>("RecentDetailText");
            AutomationProperties.SetName(field,original?"原文":"译文");
            if(recentBlocks==null)return;
            string text=String.Join(Environment.NewLine+Environment.NewLine,recentBlocks.Select(b=>original?b.Original:b.Translated));
            if(field.Text!=text)field.Text=text;
            if(resetPosition){field.Select(0,0);field.ScrollToHome();}
            Part<TextBlock>("RecentDetailStatus").Text=String.IsNullOrWhiteSpace(text)?(original?"这条记录没有保存原文。":"这条记录没有保存译文。"):"";
        }
        void ClearRecentContent()
        {
            recentBlocks=null;
            Part<TextBox>("RecentDetailText").Clear();
            Part<TextBlock>("RecentDetailStatus").Text="";
            Part<TextBlock>("RecentInfo").Text="";
            Part<ListBox>("RecentPositions").ItemsSource=null;
            var locations=Part<Expander>("RecentLocations");
            locations.IsExpanded=false;locations.Visibility=Visibility.Collapsed;
        }
        void BackInRecent()
        {
            var previous=recentChoice;
            if(previous==null){CloseRecent();return;}
            LeaveRecentDetail();
            // Mirror the detail's entrance: the list returns from the opposite side.
            RevealWorkspace(Part<Grid>("RecentOverview"),-DepthShift,0);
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
            recentListRevision++;
            RecentStore.Local.Changed-=RecentChanged;
            Part<Grid>("RecentPanel").Visibility=Visibility.Collapsed;
            LeaveRecentDetail();
            recentRows.Clear();
            if(!quitting)Part<Button>(editing?"Cancel":"OpenRecent").Focus();
        }
    }
}
