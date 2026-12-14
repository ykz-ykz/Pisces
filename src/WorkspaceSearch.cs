using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        readonly DispatcherTimer vocabSearchDelay=new DispatcherTimer(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(115)};
        CancellationTokenSource historySearch;
        int displayedHistoryRevision=-1,openHistoryRevision=-1;
        string completedQuery;
        List<RecentChoice> filteredHistory;
        void AppendHistoryPage()
        {
            if(filteredHistory==null)return;
            int limit=Math.Min(filteredHistory.Count,recentRows.Count+RecentBatchSize);
            while(recentRows.Count<limit)recentRows.Add(filteredHistory[recentRows.Count]);
        }
        VocabEntry[] vocabSnapshot;
        void InvalidateHistoryFilter()
        {
            completedQuery=null;
            filteredHistory=null;
        }
        bool HasHistoryQuery {get{return !String.IsNullOrWhiteSpace(Part<TextBox>("RecentSearch").Text);}}

        void WireSearch(string name,Action change)
        {
            var box=Part<TextBox>(name);
            var clear=Part<Button>(name+"Clear");
            var hint=Part<TextBlock>(name+"Placeholder");
            clear.Click+=delegate {box.Clear();box.Focus();};
            if(name=="RecentSearch"){
                box.LostKeyboardFocus+=delegate {openHistoryRevision=-1;};
                box.KeyDown+=delegate(object sender,KeyEventArgs e){
                    if(e.Key!=Key.Enter || Keyboard.Modifiers!=ModifierKeys.None || composing)return;
                    e.Handled=true;
                    if(!e.IsRepeat)OpenFirstHistoryResult();
                };
            }
            box.TextChanged+=delegate {
                clear.Visibility=box.Text.Length==0?Visibility.Collapsed:Visibility.Visible;
                hint.Visibility=box.Text.Length==0?Visibility.Visible:Visibility.Collapsed;
                change();
            };
        }

        // The previous list stays painted while the next query is pending.
        // Enter belongs to the query that was on screen when it was pressed.
        void OpenFirstHistoryResult()
        {
            openHistoryRevision=recentListRevision;
            TryOpenHistoryResult();
        }
        void TryOpenHistoryResult()
        {
            if(openHistoryRevision!=recentListRevision || displayedHistoryRevision!=recentListRevision)return;
            openHistoryRevision=-1;
            if(RecentOpen && recentChoice==null && recentRows.Count>0 && Part<TextBox>("RecentSearch").IsKeyboardFocusWithin)
                OpenRecentDetail(recentRows[0]);
        }
        void PublishHistoryRows(int revision)
        {
            displayedHistoryRevision=revision;
            TryOpenHistoryResult();
        }

        bool HandleSearchKey(KeyEventArgs e)
        {
            if(composing || (e.Key!=Key.F && e.Key!=Key.Escape))return false;
            string name=StudyVocabOpen?"VocabSearch":RecentOpen && recentChoice==null?"RecentSearch":null;
            if(name==null)return false;
            if(StudyVocabOpen && vocabForm!=null){
                if(e.Key==Key.Escape){
                    if(!e.IsRepeat){ShowVocabForm(null);Part<Grid>("StudyVocab").Focus();}
                    return true;
                }
                if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control)ShowVocabForm(null);
            }
            var box=Part<TextBox>(name);
            if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.Control){
                box.Focus();box.SelectAll();return true;
            }
            if(e.Key==Key.Escape && box.Text.Length>0 && Keyboard.Modifiers==ModifierKeys.None){
                if(!e.IsRepeat){box.Clear();box.Focus();}
                return true;
            }
            return false;
        }

        static bool MatchesSearch(string source,string query)
        {
            return source!=null && source.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
        }
        void CancelHistoryQuery()
        {
            if(historySearch!=null)historySearch.Cancel();
            historySearch=null;
        }
        async void StartHistoryQuery()
        {
            CancelHistoryQuery();
            if(!RecentOpen)return;
            int revision=++recentListRevision;
            recentLoadingMore=false;
            recentAllIds=new string[0];
            recentLoadedCount=0;
            var query=Part<TextBox>("RecentSearch").Text.Trim();
            var count=Part<TextBlock>("RecentCount");
            var status=Part<TextBlock>("RecentListStatus");
            var list=Part<ListBox>("RecentRecords");
            status.Text="";
            // A longer query can only narrow an already completed result set.
            string[] candidates=completedQuery!=null && MatchesSearch(query,completedQuery)
                ? filteredHistory.Select(r=>r.Id).ToArray():null;
            InvalidateHistoryFilter();
            if(query.Length==0){count.Text="";RefreshRecentList();return;}
            var operation=historySearch=new CancellationTokenSource();
            var token=operation.Token;
            try {
                await Task.Delay(165,token);
                if(revision!=recentListRevision)return;
                count.Text="搜索中…";
                var store=RecentStore.Local;
                var ids=candidates ?? await Task.Run(()=>store.Ids(),token);
                var results=new List<RecentChoice>();
                bool published=false;
                for(int offset=0;offset<ids.Length;offset+=96){
                    token.ThrowIfCancellationRequested();
                    int start=offset;
                    var batch=await Task.Run(()=>SearchHistoryBatch(store,ids,start,96,query,token),token);
                    if(revision!=recentListRevision)return;
                    results.AddRange(batch);
                    if(results.Count>0 && !published){
                        filteredHistory=results;
                        list.ItemsSource=recentRows=new ObservableCollection<RecentChoice>(results.Take(RecentBatchSize));
                        list.ScrollIntoView(results[0]);
                        published=true;
                        PublishHistoryRows(revision);
                    }else if(published && recentRows.Count<RecentBatchSize){
                        AppendHistoryPage();
                    }
                }
                if(revision!=recentListRevision)return;
                filteredHistory=results;
                if(!published){list.ItemsSource=recentRows=new ObservableCollection<RecentChoice>();status.Text="未找到匹配的原文或译文";}
                completedQuery=query;
                count.Text=results.Count.ToString("N0")+" 条";
            }catch(OperationCanceledException){}catch(Exception ex){
                if(!RecentStore.ReadFailure(ex))throw;
                if(revision==recentListRevision){count.Text="读取失败";status.Text=""; }
            }finally{
                if(historySearch==operation)historySearch=null;
                operation.Dispose();
            }
        }

        internal static List<RecentChoice> SearchHistoryBatch(RecentStore store,string[] ids,int start,int limit,string query,CancellationToken token)
        {
            var matches=new List<RecentChoice>();
            for(int i=start;i<Math.Min(ids.Length,start+limit);i++){
                token.ThrowIfCancellationRequested();
                try{
                    bool pending;
                    var row=store.Load(ids[i],out pending);
                    if(row==null || row.Blocks==null)continue;
                    foreach(var block in row.Blocks){
                        if(block==null || (!MatchesSearch(block.Original,query) && !MatchesSearch(block.Translated,query)))continue;
                        var parts=ids[i].Split(new[]{'-'},3);
                        DateTime stamp;
                        if(parts.Length!=3 || !RecentStore.TryUtcTime(parts[0],out stamp))break;
                        string original=SearchExcerpt(block.Original,query);
                        string translated=SearchExcerpt(block.Translated,query);
                        matches.Add(new RecentChoice(ids[i],stamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm")+"   "+parts[2],
                            original.Length>0?original:translated,original.Length>0?translated:"",query));
                        break;
                    }
                }catch(Exception ex){if(!RecentStore.ReadFailure(ex))throw;}
            }
            return matches;
        }
        static string SearchExcerpt(string text,string query)
        {
            if(String.IsNullOrWhiteSpace(text))return "";
            int start=Math.Max(0,text.IndexOf(query,StringComparison.OrdinalIgnoreCase)-9);
            if(start>0 && Char.IsLowSurrogate(text[start]))start--;
            int length=Math.Min(144,text.Length-start);
            if(length>0 && Char.IsHighSurrogate(text[start+length-1]))length--;
            return (start>0?"…":"")+System.Text.RegularExpressions.Regex.Replace(text.Substring(start,length),@"\s+"," ").Trim()+
                (start+length<text.Length?"…":"");
        }
    }
}
