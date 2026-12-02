using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        bool updatingRecent;
        int recentListRevision,recentItemRevision;
        bool RecentOpen {get{return view!=null && Part<Grid>("RecentPanel").Visibility==Visibility.Visible;}}

        void OpenRecent()
        {
            SuspendSettings();
            CloseUsageHistory();RequestOpen(false);
            if(RecentOpen)return;
            Part<Grid>("RecentPanel").Visibility=Visibility.Visible;
            Part<Button>("Resume").Visibility=reading!=null?Visibility.Visible:Visibility.Collapsed;
            RecentStore.Local.Changed+=RecentChanged;
            RefreshRecent(true);
            Part<Button>("CloseRecent").Focus();
        }
        void RecentChanged()
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(delegate{if(RecentOpen)RefreshRecent(false);}));
        }
        async void RefreshRecent(bool newest)
        {
            int revision=++recentListRevision;
            var picker=Part<ComboBox>("RecentPicker");
            try{
                var choices=await Task.Run(()=>RecentStore.Local.Choices());
                if(!RecentOpen || revision!=recentListRevision)return;
                var previous=!newest && picker.SelectedIndex>0 ? picker.SelectedItem as RecentChoice : null;
                updatingRecent=true;
                try{
                    picker.ItemsSource=choices;
                    picker.SelectedItem=(previous==null?null:choices.FirstOrDefault(c=>c.Id==previous.Id)) ?? choices.FirstOrDefault();
                }finally{updatingRecent=false;}
                LoadRecent();
            }catch(System.IO.IOException){if(revision==recentListRevision)Part<TextBlock>("RecentInfo").Text="暂时无法读取翻译记录。";}
            catch(UnauthorizedAccessException){if(revision==recentListRevision)Part<TextBlock>("RecentInfo").Text="无法读取翻译记录目录。";}
        }
        async void LoadRecent()
        {
            int revision=++recentItemRevision;
            var choice=Part<ComboBox>("RecentPicker").SelectedItem as RecentChoice;
            Part<ListBox>("RecentBlocks").ItemsSource=null;
            var info=Part<TextBlock>("RecentInfo");
            if(choice==null){info.Text="暂无翻译记录";return;}
            info.Text="正在读取…";
            try{
                bool memoryOnly=false;
                var row=await Task.Run(()=>RecentStore.Local.Load(choice.Id,out memoryOnly));
                if(!RecentOpen || revision!=recentItemRevision)return;
                if(row==null || row.Blocks==null){info.Text="这条记录不完整。";return;}
                info.Text=row.Blocks.Length+" 个文本块"+(row.CaptureArea==null?"":"  ·  范围 "+RecentBlock.Position(row.CaptureArea))+
                    (memoryOnly?"  ·  未写入磁盘":"");
                Part<ListBox>("RecentBlocks").ItemsSource=row.Blocks;
            }catch(Exception ex){
                if(!(ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException || ex is FormatException || ex is OverflowException))throw;
                if(revision==recentItemRevision)info.Text="暂时无法读取这条翻译记录。";
            }
        }
        void CloseRecent()
        {
            if(!RecentOpen)return;
            recentListRevision++;recentItemRevision++;
            RecentStore.Local.Changed-=RecentChanged;
            Part<Grid>("RecentPanel").Visibility=Visibility.Collapsed;
            if(!quitting)Part<Button>(editing?"Cancel":"OpenRecent").Focus();
        }
    }
}
