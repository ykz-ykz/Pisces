using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        enum StudyModeKind { Flashcard, Quiz, Spelling }

        sealed class StudyUndoRecord
        {
            internal StudySessionCard Card;
            internal VocabEntry PreviousEntry;
            internal bool WasStarred;
            internal string PlanId;
            internal bool RequeuedAdded;
            internal bool CompletedAdded;
            internal bool FirstPassCounted;
        }

        readonly List<StudySessionCard> studyQueue = new List<StudySessionCard>();
        readonly List<StudySessionCard> studyCompleted = new List<StudySessionCard>();
        readonly Stack<StudyUndoRecord> studyUndo = new Stack<StudyUndoRecord>();
        StudySessionCard activeCard;
        bool studyRevealed;
        bool studyIncludeAll;
        StudyModeKind studyMode = StudyModeKind.Flashcard;
        int studyTotalPlanned;
        int studyFirstPassCorrect;
        bool studyAutoSpeak = true;
        bool studyAutoAiEnrich = true;

        // Quiz state for current card
        string[] quizChoices;
        int quizCorrectIndex = -1;
        int quizPickedIndex = -1;
        readonly List<Button> quizOptionButtons = new List<Button>();

        // Vocab book state
        string vocabFilter = "all";
        int vocabSortMode; // 0=Recent, 1=RetentionAsc, 2=Alpha
        string expandedVocabKey;
        CancellationTokenSource studyAiOp;
        MorphIndex studyMorphIndex;
        bool studyMorphChecked;

        // Cloud wordbook & plan archive state
        WordbookCatalog wordbookCatalog;
        string wordbookCategory = "all";
        readonly HashSet<string> selectedBookIds = new HashSet<string>(StringComparer.Ordinal);
        readonly HashSet<string> downloadingBookIds = new HashSet<string>(StringComparer.Ordinal);
        string pendingDeletePlanId;
        CancellationTokenSource wordbookOp;

        static readonly int[] GoalPresets = { 10, 20, 30, 50 };
        static readonly Brush StudyGreenInk = Frozen(Color.FromRgb(43, 114, 83));
        static readonly Brush StudyGreenBg = Frozen(Color.FromRgb(238, 247, 242));
        static readonly Brush StudyGreenBorder = Frozen(Color.FromRgb(203, 229, 215));
        static readonly Brush StudyAmberInk = Frozen(Color.FromRgb(143, 98, 27));
        static readonly Brush StudyAmberBg = Frozen(Color.FromRgb(253, 248, 238));
        static readonly Brush StudyCoralInk = Frozen(Color.FromRgb(169, 66, 51));
        static readonly Brush StudyCoralBg = Frozen(Color.FromRgb(253, 243, 241));
        static readonly Brush StudyCoralBorder = Frozen(Color.FromRgb(238, 210, 204));
        static readonly Brush StudyHighlightBg = Frozen(Color.FromRgb(235, 228, 247));
        static readonly Brush StudySoftRowBg = Frozen(Color.FromRgb(249, 248, 252));

        bool StudyOpen { get { return view != null && Part<Grid>("StudyPanel").Visibility == Visibility.Visible; } }
        bool StudySessionOpen { get { return StudyOpen && Part<Grid>("StudySession").Visibility == Visibility.Visible; } }
        bool StudyVocabOpen { get { return StudyOpen && Part<Grid>("StudyVocab").Visibility == Visibility.Visible; } }
        bool StudySummaryOpen { get { return StudyOpen && Part<Grid>("StudySummary").Visibility == Visibility.Visible; } }
        bool StudyBooksOpen { get { return StudyOpen && Part<Grid>("StudyBooks").Visibility == Visibility.Visible; } }

        void WireStudy()
        {
            var initStats = VocabStore.Local.GetStats();
            studyAutoSpeak = initStats.AutoSpeakEnabled;
            studyAutoAiEnrich = initStats.AutoAiEnrichEnabled;
            UpdateAutoSpeakIcon();
            UpdateAutoAiButton();

            Click("OpenStudy", OpenStudy);
            Click("OpenWordbooks", () => OpenWordbooks(false));
            Click("SwitchPlanBtn", () => OpenWordbooks(WordbookStore.Local.ListSavedPlans().Length > 0));
            Click("EmptyChooseBook", () => OpenWordbooks(false));
            Click("OpenVocabBook", () => OpenVocabBook(false, false));
            Click("OpenVocabBook2", () => OpenVocabBook(false, false));
            Click("QuickAddWord", () => OpenVocabBook(true, false));
            Click("EmptyAddWord", () => OpenVocabBook(true, false));
            Click("EmptyBatchImport", () => OpenVocabBook(false, true));
            Click("StudyGoalBtn", CycleDailyGoal);

            Click("StartStudyCards", () => StartStudySession(StudyModeKind.Flashcard, false));
            Click("StartStudyQuiz", () => StartStudySession(StudyModeKind.Quiz, false));
            Click("StartStudySpell", () => StartStudySession(StudyModeKind.Spelling, false));
            Click("StartStudyReviewAll", () => StartStudySession(StudyModeKind.Flashcard, true));

            Click("ExitStudySession", ExitStudyToDashboard);
            Click("StudyUndoBtn", UndoLastGrade);
            Click("StudyAutoSpeakBtn", ToggleAutoSpeak);
            Click("StudyAutoAiBtn", ToggleAutoAiEnrich);
            Click("StudyCardStarBtn", ToggleActiveCardStar);
            Click("SummaryContinue", () => StartStudySession(studyMode, studyIncludeAll));
            Click("SummaryBack", ExitStudyToDashboard);
            Click("BackFromVocab", ExitStudyToDashboard);
            Click("BackFromBooks", ExitStudyToDashboard);
            Click("RefreshWordbooks", () => LoadWordbookCatalogAsync(true));
            Click("CreateWordbookPlan", CreatePlanFromSelection);
            Click("UseVocabOnlyPlan", () => { WordbookStore.Local.ActivatePlan(null); RefreshSavedPlansList(); });
            Click("GoChooseNewBook", () => SwitchBooksTab(false));

            Part<RadioButton>("TabWordbookCatalog").Checked += delegate { SwitchBooksTab(false); };
            Part<RadioButton>("TabSavedPlans").Checked += delegate { SwitchBooksTab(true); };
            Part<RadioButton>("CatAll").Checked += delegate { wordbookCategory = "all"; RenderWordbookCatalog(); };
            Part<RadioButton>("CatExam").Checked += delegate { wordbookCategory = "通用考试"; RenderWordbookCatalog(); };
            Part<RadioButton>("CatNuclear").Checked += delegate { wordbookCategory = "核电工程"; RenderWordbookCatalog(); };
            Part<RadioButton>("CatThermal").Checked += delegate { wordbookCategory = "热工水力"; RenderWordbookCatalog(); };

            Click("ToggleAddWord", ToggleAddWordBox);
            Click("ToggleBatchImport", ToggleBatchImportBox);
            Click("RunBatchImport", RunBatchImport);
            Click("ExportVocabCsv", ExportVocabToCsv);
            Click("SaveNewWord", SaveManualVocabWord);
            Click("VocabSortBtn", CycleVocabSort);

            Click("StudySpeakBtn", () => SpeakStudyEntry(activeCard == null ? null : activeCard.Entry));
            Click("StudySpellSpeakBtn", () => SpeakStudyEntry(activeCard == null ? null : activeCard.Entry));
            Click("StudySpeakContextBtn", () => SpeakStudyContext(activeCard == null ? null : activeCard.Entry));
            Click("StudySpellCheckBtn", CheckSpellingInput);
            Click("StudySpellHintBtn", HintNextSpellingLetter);
            Click("StudyGenDict", GenerateStudyDictionary);
            Click("StudyGenExample", GenerateStudyExample);

            Click("StudyRecallForgot", () => RevealStudyCard(1));
            Click("StudyRecallVague", () => RevealStudyCard(2));
            Click("StudyRecallKnow", () => RevealStudyCard(3));
            Click("StudyRateAgain", () => GradeStudyCard(1));
            Click("StudyRateHard", () => GradeStudyCard(2));
            Click("StudyRateGood", () => GradeStudyCard(3));
            Click("StudyRateEasy", () => GradeStudyCard(4));

            Part<RadioButton>("ModeFlashcard").Checked += delegate { SwitchStudyMode(StudyModeKind.Flashcard); };
            Part<RadioButton>("ModeQuiz").Checked += delegate { SwitchStudyMode(StudyModeKind.Quiz); };
            Part<RadioButton>("ModeSpelling").Checked += delegate { SwitchStudyMode(StudyModeKind.Spelling); };

            Part<RadioButton>("FilterAll").Checked += delegate { vocabFilter = "all"; RefreshVocabList(); };
            Part<RadioButton>("FilterDue").Checked += delegate { vocabFilter = "due"; RefreshVocabList(); };
            Part<RadioButton>("FilterNew").Checked += delegate { vocabFilter = "new"; RefreshVocabList(); };
            Part<RadioButton>("FilterMastered").Checked += delegate { vocabFilter = "mastered"; RefreshVocabList(); };

            var search = Part<TextBox>("VocabSearch");
            search.TextChanged += delegate {
                Part<TextBlock>("VocabSearchPlaceholder").Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                RefreshVocabList();
            };

            var spellInput = Part<TextBox>("StudySpellInput");
            spellInput.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Tab && !studyRevealed)
                {
                    e.Handled = true;
                    HintNextSpellingLetter();
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    if (!studyRevealed) CheckSpellingInput();
                    else GradeStudyCard(3);
                }
            };

            var addWord = Part<TextBox>("AddWordInput");
            var addMeaning = Part<TextBox>("AddMeaningInput");
            var addCtx = Part<TextBox>("AddContextInput");
            KeyEventHandler submitAdd = delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { e.Handled = true; SaveManualVocabWord(); }
            };
            addWord.KeyDown += submitAdd;
            addMeaning.KeyDown += submitAdd;
            addCtx.KeyDown += submitAdd;

            foreach (var name in new[] { "StudyDashScroll", "StudyCardScroll", "VocabListScroll", "WordbookCatalogScroll", "SavedPlansScroll" })
                new ReaderScroll(Part<ScrollViewer>(name));

            VocabStore.Local.Changed += OnVocabChanged;
            WordbookStore.Local.Changed += OnVocabChanged;
            UpdateStudyBadge();
        }

        void OnVocabChanged()
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(delegate {
                if (view == null || quitting) return;
                UpdateStudyBadge();
                if (!StudyOpen) return;
                if (Part<Grid>("StudyDashboard").Visibility == Visibility.Visible) RefreshStudyDashboard();
                else if (StudyVocabOpen) RefreshVocabList();
                else if (StudyBooksOpen) { RenderWordbookCatalog(); RefreshSavedPlansList(); }
            }));
        }

        void UpdateStudyBadge()
        {
            if (view == null) return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var stats = VocabStore.Local.GetStats();
            int pending = VocabStore.Local.DueAndNewCount();
            var plan = WordbookStore.Local.ActivePlan();
            if (plan != null)
            {
                pending += plan.DueCount(now, k => VocabStore.Local.Contains(k));
                int unseen = plan.UnseenCount(k => VocabStore.Local.Contains(k));
                int remainToday = Math.Max(0, stats.DailyGoal - stats.TodayCount(DateTime.Now));
                pending += Math.Min(unseen, remainToday);
            }
            bool expandedSidebar = Part<TextBlock>("BrandText").Visibility == Visibility.Visible;
            var badge = Part<Border>("StudyNavBadge");
            badge.Visibility = pending > 0 && expandedSidebar ? Visibility.Visible : Visibility.Collapsed;
            Part<TextBlock>("StudyNavCount").Text = pending > 99 ? "99+" : pending.ToString(CultureInfo.InvariantCulture);
        }

        void ToggleAutoAiEnrich()
        {
            studyAutoAiEnrich = !studyAutoAiEnrich;
            VocabStore.Local.SetAutoAiEnrich(studyAutoAiEnrich);
            UpdateAutoAiButton();
        }

        void UpdateAutoAiButton()
        {
            if (view == null) return;
            var btn = Part<Button>("StudyAutoAiBtn");
            btn.Foreground = studyAutoAiEnrich ? Accent : Muted;
            btn.Background = studyAutoAiEnrich ? StudyHighlightBg : Brushes.Transparent;
            btn.Content = studyAutoAiEnrich ? "✦ AI详释" : "AI详释";
            btn.ToolTip = studyAutoAiEnrich
                ? "翻开卡片时自动由 AI 补充完整释义与例句并本地缓存（点击关闭）"
                : "自动 AI 详释已关闭（仍可手动点击按钮生成）";
        }

        void ToggleActiveCardStar()
        {
            if (activeCard == null) return;
            bool nowStarred = VocabStore.Local.ToggleFromEntry(activeCard.Entry);
            activeCard.IsStarred = nowStarred;
            if (nowStarred)
                activeCard.SourceLabel = "★ 收藏优先 · 已加入生词本";
            else
            {
                var plan = WordbookStore.Local.ActivePlan();
                activeCard.SourceLabel = plan != null ? "词书 · " + plan.Name : "生词本";
            }
            UpdateCardSourceAndStarUi();
        }

        void UpdateCardSourceAndStarUi()
        {
            if (activeCard == null || view == null) return;
            bool starred = VocabStore.Local.Contains(activeCard.Entry.Word);
            activeCard.IsStarred = starred;
            var badge = Part<Border>("StudySourceBadge");
            var label = Part<TextBlock>("StudySourceText");
            var btn = Part<Button>("StudyCardStarBtn");

            badge.Background = starred ? StudyAmberBg : StudyHighlightBg;
            label.Foreground = starred ? StudyAmberInk : Accent;
            label.Text = String.IsNullOrWhiteSpace(activeCard.SourceLabel) ? (starred ? "★ 收藏优先" : "词书学习") : activeCard.SourceLabel;

            btn.Content = starred ? "★ 已收藏置顶" : "☆ 收藏置顶";
            btn.Foreground = starred ? StudyAmberInk : Muted;
            btn.ToolTip = starred ? "已加入生词本并置顶优先学习（点击取消收藏）" : "收藏到生词本（收藏词将始终置顶优先学习）";
        }

        void CycleDailyGoal()
        {
            int cur = VocabStore.Local.GetStats().DailyGoal;
            int idx = Array.IndexOf(GoalPresets, cur);
            int next = GoalPresets[(idx + 1) % GoalPresets.Length];
            VocabStore.Local.SetDailyGoal(next);
        }

        void ToggleAutoSpeak()
        {
            studyAutoSpeak = !studyAutoSpeak;
            VocabStore.Local.SetAutoSpeak(studyAutoSpeak);
            UpdateAutoSpeakIcon();
        }

        void UpdateAutoSpeakIcon()
        {
            if (view == null) return;
            var btn = Part<Button>("StudyAutoSpeakBtn");
            btn.Content = studyAutoSpeak ? "\uE767" : "\uE74F";
            btn.Foreground = studyAutoSpeak ? Accent : Muted;
            btn.ToolTip = studyAutoSpeak ? "切卡自动朗读：已开启（点击静音）" : "切卡自动朗读：已关闭（点击开启）";
        }

        void OpenStudy()
        {
            SuspendSettings();
            CloseRecent();
            CloseUsageHistory();
            RequestOpen(false);
            if (StudyOpen)
            {
                if (StudySessionOpen || StudyVocabOpen || StudySummaryOpen || StudyBooksOpen) ExitStudyToDashboard();
                return;
            }
            Part<Grid>("StudyPanel").Visibility = Visibility.Visible;
            ShowStudySubpage("StudyDashboard", 0);
            RefreshStudyDashboard();
            TryLoadCachedMorphIndex();
        }

        void TryLoadCachedMorphIndex()
        {
            if (studyMorphChecked) return;
            studyMorphChecked = true;
            if (!File.Exists(MorphIndex.Cache)) return;
            Task.Run(async () => {
                try { studyMorphIndex = await MorphIndex.Open().ConfigureAwait(false); }
                catch { }
            });
        }

        void CloseStudy()
        {
            if (!StudyOpen) return;
            CancelStudyAi();
            var wop = wordbookOp;
            wordbookOp = null;
            if (wop != null) { wop.Cancel(); wop.Dispose(); }
            speech.StopFor(Part<Grid>("StudyPanel"));
            Part<Grid>("StudyPanel").Visibility = Visibility.Collapsed;
            ShowStudySubpage("StudyDashboard", 0);
            UpdateWorkspace();
        }

        void ShowStudySubpage(string activeName, double slideX)
        {
            foreach (var name in new[] { "StudyDashboard", "StudySession", "StudySummary", "StudyVocab", "StudyBooks" })
                Part<Grid>(name).Visibility = name == activeName ? Visibility.Visible : Visibility.Collapsed;
            if (slideX != 0) RevealWorkspace(Part<Grid>(activeName), slideX, 0);
        }

        void ExitStudyToDashboard()
        {
            CancelStudyAi();
            speech.StopFor(Part<Grid>("StudyPanel"));
            activeCard = null;
            studyUndo.Clear();
            ShowStudySubpage("StudyDashboard", -DepthShift);
            RefreshStudyDashboard();
        }

        /* ==================== 1. Dashboard ==================== */
        void RefreshStudyDashboard()
        {
            var all = VocabStore.Local.All();
            var stats = VocabStore.Local.GetStats();
            var plan = WordbookStore.Local.ActivePlan();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var localNow = DateTime.Now;
            var starredKeys = new HashSet<string>(all.Select(w => w.Key), StringComparer.Ordinal);

            int starredDue = all.Count(w => w.IsDue(now));
            int starredNew = all.Count(w => w.IsNew);
            int planDue = plan == null ? 0 : plan.DueCount(now, k => starredKeys.Contains(k));
            int planUnseen = plan == null ? 0 : plan.UnseenCount(k => starredKeys.Contains(k));
            int planMastered = plan == null || plan.Progress == null ? 0 : plan.Progress.Values.Count(v => v != null && !starredKeys.Contains(v.Key) && v.Mastered);

            int dueCount = starredDue + planDue;
            int newCount = starredNew + planUnseen;
            int masteredCount = all.Count(w => w.Mastered) + planMastered;
            int today = stats.TodayCount(localNow);
            int goal = Math.Max(1, stats.DailyGoal);
            int streak = stats.EffectiveStreak(localNow);

            if (plan != null)
            {
                Part<TextBlock>("StudyActivePlanTitle").Text = "当前词书：" + plan.Name + (plan.Shuffled ? "（随机打乱）" : "");
                Part<TextBlock>("StudyActivePlanSub").Text = "已学 " + plan.LearnedCount() + " / " + plan.TotalCount + " 词 · 已掌握 " + plan.MasteredCount() + " 词 · 收藏词自动置顶";
                Part<TextBlock>("StudyNewMetricLabel").Text = "待新学";
            }
            else
            {
                int savedPlans = WordbookStore.Local.ListSavedPlans().Length;
                Part<TextBlock>("StudyActivePlanTitle").Text = "当前模式：仅学习生词本收藏词";
                Part<TextBlock>("StudyActivePlanSub").Text = savedPlans > 0
                    ? "已存档 " + savedPlans + " 个历史词书计划，可随时切回恢复进度"
                    : "收藏词始终置顶优先 · 点击右侧挑选云端词书（四六级 / 专四专八 / 核电 / 热工等）";
                Part<TextBlock>("StudyNewMetricLabel").Text = "新收藏";
            }

            Part<TextBlock>("StudyDueMetric").Text = dueCount.ToString(CultureInfo.InvariantCulture);
            Part<TextBlock>("StudyNewMetric").Text = newCount.ToString(CultureInfo.InvariantCulture);
            Part<TextBlock>("StudyMasteredMetric").Text = masteredCount.ToString(CultureInfo.InvariantCulture);
            Part<TextBlock>("StudyTodayText").Text = today >= goal ? "今日目标已达成 (" + today + "/" + goal + ")" : "今日已学 " + today + " / " + goal + " 词";
            Part<Button>("StudyGoalBtn").Content = "目标 " + goal + " 词";
            Part<TextBlock>("StudyStreakText").Text = streak > 0 ? "连续学习 " + streak + " 天" : (today > 0 ? "今日已打卡" : "今日待开启");

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate {
                if (!StudyOpen) return;
                var bar = Part<Border>("StudyTodayBar");
                var host = bar.Parent as FrameworkElement;
                if (host == null || host.ActualWidth <= 0) return;
                bar.Background = today >= goal ? StudyGreenInk : Accent;
                AnimateBarWidth(bar, host.ActualWidth * Math.Min(1.0, (double)today / goal));
            }));

            int readyCount = dueCount + newCount;
            var startBtn = Part<Button>("StartStudyCards");
            var quizBtn = Part<Button>("StartStudyQuiz");
            var spellBtn = Part<Button>("StartStudySpell");
            var reviewAllBtn = Part<Button>("StartStudyReviewAll");
            bool hasAny = all.Length > 0 || (plan != null && plan.TotalCount > 0);
            startBtn.IsEnabled = hasAny;
            quizBtn.IsEnabled = hasAny;
            spellBtn.IsEnabled = hasAny;
            reviewAllBtn.IsEnabled = hasAny;
            startBtn.Content = !hasAny ? "开始今日学习"
                : readyCount > 0 ? "开始今日学习（" + Math.Min(goal, readyCount) + " 词）"
                : "今日已完成 · 自由温习";

            RenderEbbinghausBars(all, plan, starredKeys);
            RenderForecastBars(VocabStore.Local.ForecastDays(7, plan), localNow);
            RenderWeekStrip(stats, localNow);
            RenderDashboardPreview(all, plan, starredKeys, now);
            UpdateStudyBadge();
        }

        void AnimateBarWidth(Border bar, double targetWidth)
        {
            targetWidth = Math.Max(0, targetWidth);
            if (!WorkspaceMotion) { bar.BeginAnimation(WidthProperty, null); bar.Width = targetWidth; return; }
            double from = double.IsNaN(bar.Width) ? 0 : bar.Width;
            bar.Width = targetWidth;
            bar.BeginAnimation(WidthProperty, Transition(from, targetWidth, 260));
        }

        void RenderEbbinghausBars(VocabEntry[] all, StudyPlan plan, HashSet<string> starredKeys)
        {
            var host = Part<StackPanel>("StudyCurveBars");
            host.Children.Clear();
            var combined = new List<VocabEntry>(all);
            int extraUnseen = 0;
            if (plan != null)
            {
                if (plan.Progress != null)
                {
                    foreach (var kv in plan.Progress)
                    {
                        if (kv.Value != null && !starredKeys.Contains(kv.Key) && !kv.Value.IsNew)
                            combined.Add(kv.Value);
                    }
                }
                extraUnseen = plan.UnseenCount(k => starredKeys.Contains(k));
            }
            int bNew = combined.Count(w => w.IsNew) + extraUnseen;
            int bEarly = combined.Count(w => !w.Mastered && !w.IsNew && w.Stage <= 2);
            int bMid = combined.Count(w => !w.Mastered && !w.IsNew && w.Stage >= 3 && w.Stage <= 4);
            int bLong = combined.Count(w => !w.Mastered && !w.IsNew && w.Stage >= 5);
            int bMaster = combined.Count(w => w.Mastered);
            int total = Math.Max(1, bNew + bEarly + bMid + bLong + bMaster);

            var rows = new[] {
                Tuple.Create("新词待首学", bNew, Frozen(Color.FromRgb(149, 134, 196))),
                Tuple.Create("初记（1~2天）", bEarly, Frozen(Color.FromRgb(118, 97, 178))),
                Tuple.Create("巩固（4~7天）", bMid, Frozen(Color.FromRgb(93, 76, 146))),
                Tuple.Create("熟悉（15天+）", bLong, Frozen(Color.FromRgb(76, 126, 147))),
                Tuple.Create("已掌握", bMaster, StudyGreenInk)
            };

            foreach (var r in rows)
            {
                var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });

                grid.Children.Add(new TextBlock { Text = r.Item1, FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });

                var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
                track.Children.Add(new Border { Background = Frozen(Color.FromRgb(240, 237, 246)), CornerRadius = new CornerRadius(3) });
                if (r.Item2 > 0)
                {
                    double ratio = Math.Max(0.04, (double)r.Item2 / total);
                    var fillGrid = new Grid();
                    fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1.0 - ratio), GridUnitType.Star) });
                    fillGrid.Children.Add(new Border { Background = r.Item3, CornerRadius = new CornerRadius(3) });
                    track.Children.Add(fillGrid);
                }
                Grid.SetColumn(track, 1);
                grid.Children.Add(track);

                var num = new TextBlock { Text = r.Item2 + " 词", FontSize = 12, Foreground = (Brush)view.FindResource("Ink"), TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(num, 2);
                grid.Children.Add(num);

                host.Children.Add(grid);
            }
        }

        void RenderForecastBars(int[] forecast, DateTime localNow)
        {
            var host = Part<System.Windows.Controls.Primitives.UniformGrid>("StudyForecastBars");
            host.Children.Clear();
            int peak = Math.Max(1, forecast.Max());
            string[] dayShort = { "日", "一", "二", "三", "四", "五", "六" };
            for (int i = 0; i < forecast.Length; i++)
            {
                int val = forecast[i];
                var d = localNow.Date.AddDays(i);
                string label = i == 0 ? "今" : i == 1 ? "明" : dayShort[(int)d.DayOfWeek];
                double barH = val == 0 ? 4 : Math.Max(8, Math.Round(42.0 * val / peak));

                var col = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, ToolTip = d.ToString("MM-dd") + " · 预计 " + val + " 词待复习" };
                col.Children.Add(new TextBlock { Text = val > 0 ? val.ToString(CultureInfo.InvariantCulture) : "", FontSize = 10, Foreground = i == 0 ? Accent : Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
                col.Children.Add(new Border
                {
                    Width = 14, Height = barH,
                    CornerRadius = new CornerRadius(4, 4, 2, 2),
                    Background = val == 0 ? Frozen(Color.FromRgb(239, 236, 246)) : (i == 0 ? Accent : Frozen(Color.FromRgb(166, 152, 206))),
                    HorizontalAlignment = HorizontalAlignment.Center
                });
                col.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = i == 0 ? Accent : Muted, FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
                host.Children.Add(col);
            }
        }

        void RenderWeekStrip(StudyStats stats, DateTime localNow)
        {
            var strip = Part<System.Windows.Controls.Primitives.UniformGrid>("StudyWeekStrip");
            strip.Children.Clear();
            string[] dayNames = { "日", "一", "二", "三", "四", "五", "六" };
            for (int offset = -6; offset <= 0; offset++)
            {
                var d = localNow.Date.AddDays(offset);
                string key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                int count = 0;
                bool studied = stats.DailyCounts != null && stats.DailyCounts.TryGetValue(key, out count) && count > 0;
                bool isToday = offset == 0;
                var pill = new Border
                {
                    Width = 22, Height = 22,
                    CornerRadius = new CornerRadius(11),
                    Margin = new Thickness(3, 0, 0, 0),
                    Background = studied ? Accent : Frozen(Color.FromRgb(240, 237, 246)),
                    BorderBrush = isToday ? Accent : Brushes.Transparent,
                    BorderThickness = new Thickness(isToday && !studied ? 1.5 : 0),
                    ToolTip = d.ToString("MM-dd") + (studied ? " · 已复习 " + count + " 词" : " · 未打卡"),
                    Child = new TextBlock
                    {
                        Text = dayNames[(int)d.DayOfWeek],
                        FontSize = 10.5,
                        FontWeight = isToday || studied ? FontWeights.SemiBold : FontWeights.Normal,
                        Foreground = studied ? Brushes.White : (isToday ? Accent : Muted),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    }
                };
                strip.Children.Add(pill);
            }
        }

        void RenderDashboardPreview(VocabEntry[] all, StudyPlan plan, HashSet<string> starredKeys, long now)
        {
            var list = Part<StackPanel>("StudyPreviewList");
            list.Children.Clear();
            var empty = Part<StackPanel>("StudyEmptyState");
            if (all.Length == 0 && (plan == null || plan.TotalCount == 0)) { empty.Visibility = Visibility.Visible; return; }
            empty.Visibility = Visibility.Collapsed;

            var previewCards = new List<StudySessionCard>();
            var topStarred = all.OrderBy(w => w.IsDue(now) ? 0 : w.IsNew ? 1 : w.Mastered ? 3 : 2)
                .ThenByDescending(w => w.AddedAt)
                .Take(6);
            foreach (var w in topStarred)
                previewCards.Add(new StudySessionCard { Entry = w, IsStarred = true, PlanId = plan == null ? null : plan.Id, SourceLabel = "★ 收藏优先" });

            if (previewCards.Count < 6 && plan != null && plan.Words != null)
            {
                var added = new HashSet<string>(previewCards.Select(c => c.Entry.Key), StringComparer.Ordinal);
                foreach (var pw in plan.Words)
                {
                    if (previewCards.Count >= 6) break;
                    if (pw == null || added.Contains(pw.Key)) continue;
                    var entry = plan.EntryFor(pw);
                    if (entry.Mastered) continue;
                    added.Add(pw.Key);
                    previewCards.Add(new StudySessionCard { Entry = entry, IsStarred = false, PlanId = plan.Id, SourceLabel = "词书 · " + plan.Name });
                }
            }

            for (int i = 0; i < previewCards.Count; i++)
                list.Children.Add(BuildPreviewRow(previewCards[i], now, i + 1 < previewCards.Count));
        }

        FrameworkElement BuildPreviewRow(StudySessionCard card, long now, bool divider)
        {
            var entry = card.Entry;
            var row = new DockPanel { Margin = new Thickness(0, 7, 0, 7) };

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(right, Dock.Right);
            right.Children.Add(BuildStatusPill(entry, now));

            var speak = new Button
            {
                Content = "\uE767", Style = (Style)view.FindResource("IconButton"),
                Width = 28, Height = 28, FontSize = 13, Foreground = Muted,
                Margin = new Thickness(6, 0, 0, 0), ToolTip = "朗读 " + entry.Word
            };
            speak.Click += delegate(object s, RoutedEventArgs e) { e.Handled = true; SpeakStudyEntry(entry); };
            right.Children.Add(speak);

            var practice = new Button
            {
                Content = "\uE768", Style = (Style)view.FindResource("IconButton"),
                Width = 28, Height = 28, FontSize = 11.5, Foreground = Accent,
                ToolTip = "立即练习此词"
            };
            practice.Click += delegate(object s, RoutedEventArgs e) { e.Handled = true; StartSingleCardStudy(card); };
            right.Children.Add(practice);
            row.Children.Add(right);

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            if (card.IsStarred)
                head.Children.Add(new TextBlock { Text = "★ ", FontSize = 13, Foreground = StudyAmberInk, VerticalAlignment = VerticalAlignment.Center });
            head.Children.Add(new TextBlock { Text = entry.Word, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = (Brush)view.FindResource("Ink") });
            string ipa = entry.DisplayIpa();
            if (!String.IsNullOrEmpty(ipa))
                head.Children.Add(new TextBlock { Text = ipa, FontSize = 12.5, Foreground = Muted, Margin = new Thickness(8, 2, 0, 0) });
            left.Children.Add(head);
            string meaning = entry.PrimaryMeaning();
            if (!String.IsNullOrEmpty(meaning))
                left.Children.Add(new TextBlock { Text = meaning, FontSize = 12.5, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 10, 0) });
            row.Children.Add(left);

            return new Border
            {
                Child = row,
                BorderBrush = divider ? Frozen(Color.FromRgb(239, 236, 245)) : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, divider ? 1 : 0)
            };
        }

        Border BuildStatusPill(VocabEntry entry, long now)
        {
            string label;
            Brush bg, fg;
            if (entry.Mastered) { label = "已掌握"; bg = StudyGreenBg; fg = StudyGreenInk; }
            else if (entry.IsNew) { label = "新词"; bg = StudyHighlightBg; fg = Accent; }
            else if (entry.IsDue(now)) { label = "待复习 · " + entry.RetentionPercent(now) + "%"; bg = StudyAmberBg; fg = StudyAmberInk; }
            else { label = entry.DueLabel(now) + " · " + entry.RetentionPercent(now) + "%"; bg = StudySoftRowBg; fg = Muted; }

            return new Border
            {
                Background = bg, CornerRadius = new CornerRadius(10),
                Padding = new Thickness(8, 2, 8, 2), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = label, FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = fg }
            };
        }

        /* ==================== 2. Study Session (Flashcard / Quiz / Spelling) ==================== */
        void StartStudySession(StudyModeKind mode, bool includeAll)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            int cap = Math.Max(10, VocabStore.Local.GetStats().DailyGoal);
            var cards = WordbookStore.Local.BuildPrioritySession(VocabStore.Local, includeAll, cap, now);
            if (cards.Length == 0 && !includeAll)
                cards = WordbookStore.Local.BuildPrioritySession(VocabStore.Local, true, cap, now);
            if (cards.Length == 0) { OpenWordbooks(false); return; }

            LaunchQueue(cards, mode, includeAll);
        }

        void StartSingleWordStudy(VocabEntry single)
        {
            if (single == null) return;
            var plan = WordbookStore.Local.ActivePlan();
            StartSingleCardStudy(new StudySessionCard
            {
                Entry = single.Clone(),
                IsStarred = VocabStore.Local.Contains(single.Word),
                PlanId = plan == null ? null : plan.Id,
                SourceLabel = VocabStore.Local.Contains(single.Word) ? "★ 收藏优先" : (plan == null ? "生词本" : "词书 · " + plan.Name)
            });
        }

        void StartSingleCardStudy(StudySessionCard card)
        {
            if (card == null || card.Entry == null) return;
            LaunchQueue(new[] { new StudySessionCard { Entry = card.Entry.Clone(), IsStarred = card.IsStarred, PlanId = card.PlanId, SourceLabel = card.SourceLabel } }, studyMode, false);
        }

        void LaunchQueue(StudySessionCard[] cards, StudyModeKind mode, bool includeAll)
        {
            TryLoadCachedMorphIndex();
            studyQueue.Clear();
            studyCompleted.Clear();
            studyUndo.Clear();
            foreach (var c in cards) studyQueue.Add(c);
            studyTotalPlanned = cards.Length;
            studyFirstPassCorrect = 0;
            studyMode = mode;
            studyIncludeAll = includeAll;

            Part<RadioButton>("ModeFlashcard").IsChecked = mode == StudyModeKind.Flashcard;
            Part<RadioButton>("ModeQuiz").IsChecked = mode == StudyModeKind.Quiz;
            Part<RadioButton>("ModeSpelling").IsChecked = mode == StudyModeKind.Spelling;
            Part<Button>("StudyUndoBtn").IsEnabled = false;
            UpdateAutoSpeakIcon();
            UpdateAutoAiButton();
            ShowStudySubpage("StudySession", DepthShift);
            PresentNextStudyCard();
        }

        void SwitchStudyMode(StudyModeKind mode)
        {
            if (studyMode == mode) return;
            studyMode = mode;
            if (StudySessionOpen && activeCard != null) RenderActiveStudyCard(false);
        }

        void PresentNextStudyCard()
        {
            CancelStudyAi();
            if (studyQueue.Count == 0) { ShowStudySummary(); return; }
            activeCard = studyQueue[0];
            studyQueue.RemoveAt(0);
            studyRevealed = false;
            quizPickedIndex = -1;
            RenderActiveStudyCard(true);
            if (studyAutoSpeak) SpeakStudyEntry(activeCard.Entry);
        }

        void RenderActiveStudyCard(bool animateCard)
        {
            if (activeCard == null) return;
            var entry = activeCard.Entry;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            int done = studyCompleted.Count;
            int total = Math.Max(1, studyTotalPlanned);
            Part<TextBlock>("StudyProgressText").Text = Math.Min(done + 1, total) + " / " + total + (activeCard.Requeued ? " · 巩固中" : "");
            Part<TextBlock>("StudyCardTag").Text = activeCard.Requeued
                ? "错词重现巩固"
                : entry.IsNew ? "新词首次学习" : entry.StageLabel() + " · 记忆保持 " + entry.RetentionPercent(now) + "%";
            Part<Button>("StudyUndoBtn").IsEnabled = studyUndo.Count > 0;
            UpdateCardSourceAndStarUi();

            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate {
                if (!StudySessionOpen) return;
                var bar = Part<Border>("StudySessionBar");
                var host = bar.Parent as FrameworkElement;
                if (host == null || host.ActualWidth <= 0) return;
                AnimateBarWidth(bar, host.ActualWidth * Math.Min(1.0, (double)done / total));
            }));

            bool isSpell = studyMode == StudyModeKind.Spelling;
            bool isQuiz = studyMode == StudyModeKind.Quiz;
            bool isFlash = studyMode == StudyModeKind.Flashcard;

            Part<StackPanel>("StudyFlashHeader").Visibility = isSpell ? Visibility.Collapsed : Visibility.Visible;
            Part<StackPanel>("StudySpellHeader").Visibility = isSpell ? Visibility.Visible : Visibility.Collapsed;

            Part<TextBlock>("StudyHeroWord").Text = entry.Word;
            Part<TextBlock>("StudyHeroIpa").Text = entry.DisplayIpa();

            Part<TextBlock>("StudySpellPrompt").Text = entry.PrimaryMeaning();
            Part<TextBlock>("StudySpellIpa").Text = entry.DisplayIpa();
            var spellInput = Part<TextBox>("StudySpellInput");
            spellInput.Text = "";
            spellInput.IsEnabled = !studyRevealed;
            Part<Button>("StudySpellHintBtn").IsEnabled = !studyRevealed;
            Part<Button>("StudySpellCheckBtn").IsEnabled = !studyRevealed;
            if (!studyRevealed) Part<TextBlock>("StudySpellFeedback").Visibility = Visibility.Collapsed;

            RenderStudyContext(entry, isSpell && !studyRevealed);

            // Quiz options
            var quizArea = Part<StackPanel>("StudyQuizArea");
            if (isQuiz && !studyRevealed)
            {
                BuildQuizOptions(entry);
                quizArea.Visibility = Visibility.Visible;
            }
            else if (isQuiz && studyRevealed)
            {
                quizArea.Visibility = quizOptionButtons.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                quizArea.Visibility = Visibility.Collapsed;
            }

            Part<TextBlock>("StudyRecallPrompt").Visibility = isFlash && !studyRevealed ? Visibility.Visible : Visibility.Collapsed;
            Part<StackPanel>("StudyRevealArea").Visibility = studyRevealed ? Visibility.Visible : Visibility.Collapsed;
            Part<System.Windows.Controls.Primitives.UniformGrid>("StudyRecallRow").Visibility = isFlash && !studyRevealed ? Visibility.Visible : Visibility.Collapsed;
            Part<System.Windows.Controls.Primitives.UniformGrid>("StudyRateRow").Visibility = studyRevealed ? Visibility.Visible : Visibility.Collapsed;
            Part<TextBlock>("StudyExampleStatus").Text = "";

            PopulateStudyMeaning(entry);
            PopulateOfflineMorph(entry);
            UpdateRateButtonLabels(entry);
            Part<ScrollViewer>("StudyCardScroll").ScrollToTop();

            if (animateCard) RevealWorkspace(Part<StackPanel>("StudyCardRoot"), PeerShift, 0);
            if (isSpell && !studyRevealed)
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => spellInput.Focus()));
        }

        void BuildQuizOptions(VocabEntry entry)
        {
            var host = Part<StackPanel>("StudyQuizOptions");
            host.Children.Clear();
            quizOptionButtons.Clear();
            quizPickedIndex = -1;

            string correct = entry.PrimaryMeaning();
            if (String.IsNullOrWhiteSpace(correct)) correct = entry.Word;
            var plan = WordbookStore.Local.ActivePlan();
            var distractors = VocabStore.Local.DistractorMeanings(entry.Key, correct, 3, plan == null ? null : plan.Words);
            var list = new List<string> { correct };
            list.AddRange(distractors);

            var rng = new Random(Environment.TickCount ^ entry.Key.GetHashCode() ^ studyCompleted.Count);
            for (int i = list.Count - 1; i > 0; i--)
            {
                int j = rng.Next(i + 1);
                string tmp = list[i]; list[i] = list[j]; list[j] = tmp;
            }
            quizChoices = list.ToArray();
            quizCorrectIndex = Array.IndexOf(quizChoices, correct);

            for (int i = 0; i < quizChoices.Length; i++)
            {
                int idx = i;
                var row = new DockPanel();
                var keycap = new Border
                {
                    Width = 22, Height = 22, CornerRadius = new CornerRadius(6),
                    Background = Frozen(Color.FromRgb(240, 237, 246)),
                    Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Accent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                DockPanel.SetDock(keycap, Dock.Left);
                row.Children.Add(keycap);
                row.Children.Add(new TextBlock { Text = quizChoices[i], FontSize = 14.5, Foreground = (Brush)view.FindResource("Ink"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });

                var btn = new Button
                {
                    Content = row,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(13, 10, 13, 10),
                    Margin = new Thickness(0, 0, 0, 8),
                    Background = Brushes.White,
                    BorderBrush = (Brush)view.FindResource("Line")
                };
                btn.Click += delegate { PickQuizOption(idx); };
                quizOptionButtons.Add(btn);
                host.Children.Add(btn);
            }
        }

        void PickQuizOption(int idx)
        {
            if (activeCard == null || studyRevealed || idx < 0 || idx >= quizOptionButtons.Count) return;
            quizPickedIndex = idx;
            bool right = idx == quizCorrectIndex;

            for (int i = 0; i < quizOptionButtons.Count; i++)
            {
                var btn = quizOptionButtons[i];
                if (i == quizCorrectIndex)
                {
                    btn.Background = StudyGreenBg;
                    btn.BorderBrush = StudyGreenBorder;
                }
                else if (i == idx && !right)
                {
                    btn.Background = StudyCoralBg;
                    btn.BorderBrush = StudyCoralBorder;
                }
                else
                {
                    btn.Opacity = 0.55;
                }
            }
            if (!right && !activeCard.Requeued) activeCard.MissedFirst = true;
            RevealStudyCard(right ? 3 : 1);
        }

        void RenderStudyContext(VocabEntry entry, bool maskWord)
        {
            var box = Part<Border>("StudyContextBox");
            var textBlock = Part<TextBlock>("StudyContextText");
            var zhBlock = Part<TextBlock>("StudyContextZh");
            var labelBlock = Part<TextBlock>("StudyContextLabel");

            string sentence = !String.IsNullOrWhiteSpace(entry.ExampleEn) ? entry.ExampleEn : entry.Context;
            string zh = !String.IsNullOrWhiteSpace(entry.ExampleEn) ? entry.ExampleZh : null;
            if (String.IsNullOrWhiteSpace(sentence)) { box.Visibility = Visibility.Collapsed; return; }

            box.Visibility = Visibility.Visible;
            labelBlock.Text = !String.IsNullOrWhiteSpace(entry.ExampleEn) ? "语境例句" : "收藏原句";
            textBlock.Inlines.Clear();

            var regex = new Regex(@"\b" + Regex.Escape(entry.Word) + @"(?:s|es|ed|ing)?\b", RegexOptions.IgnoreCase);
            int pos = 0;
            foreach (Match m in regex.Matches(sentence))
            {
                if (m.Index > pos) textBlock.Inlines.Add(new Run(sentence.Substring(pos, m.Index - pos)));
                if (maskWord)
                    textBlock.Inlines.Add(new Run(" ____ ") { Foreground = Accent, FontWeight = FontWeights.SemiBold });
                else
                    textBlock.Inlines.Add(new Run(m.Value) { Foreground = Accent, Background = SystemParameters.HighContrast ? Brushes.Transparent : StudyHighlightBg, FontWeight = FontWeights.SemiBold });
                pos = m.Index + m.Length;
            }
            if (pos < sentence.Length) textBlock.Inlines.Add(new Run(sentence.Substring(pos)));

            if (!String.IsNullOrWhiteSpace(zh) && studyRevealed) { zhBlock.Text = zh; zhBlock.Visibility = Visibility.Visible; }
            else zhBlock.Visibility = Visibility.Collapsed;
        }

        void PopulateStudyMeaning(VocabEntry entry)
        {
            var list = Part<StackPanel>("StudyMeaningList");
            list.Children.Clear();
            bool hasSenses = entry.Senses != null && entry.Senses.Length > 0;
            if (hasSenses)
            {
                foreach (var s in entry.Senses)
                {
                    if (s == null || String.IsNullOrWhiteSpace(s.Meaning)) continue;
                    var p = new TextBlock { FontSize = 15.5, LineHeight = 25, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
                    if (!String.IsNullOrWhiteSpace(s.Pos))
                        p.Inlines.Add(new Run(s.Pos + "  ") { FontStyle = FontStyles.Italic, Foreground = Accent, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
                    p.Inlines.Add(new Run(s.Meaning) { Foreground = (Brush)view.FindResource("Ink") });
                    list.Children.Add(p);
                }
            }
            else if (!String.IsNullOrWhiteSpace(entry.Translation))
            {
                list.Children.Add(new TextBlock { Text = entry.Translation, FontSize = 17, LineHeight = 26, Foreground = (Brush)view.FindResource("Ink"), TextWrapping = TextWrapping.Wrap });
            }

            if (!String.IsNullOrWhiteSpace(entry.ExampleEn) && !String.IsNullOrWhiteSpace(entry.Context) && entry.Context != entry.ExampleEn)
                list.Children.Add(new TextBlock { Text = "原摘录：" + entry.Context, FontSize = 12.5, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });

            Part<Button>("StudyGenDict").Visibility = !hasSenses && LanguageRouting.DictionaryTerm(entry.Word, "en") != null ? Visibility.Visible : Visibility.Collapsed;
            Part<Button>("StudyGenExample").Content = String.IsNullOrWhiteSpace(entry.ExampleEn) ? "✦ AI 生成语境例句" : "✦ 换一条 AI 例句";
        }

        void PopulateOfflineMorph(VocabEntry entry)
        {
            var box = Part<Border>("StudyMorphBox");
            var chips = Part<WrapPanel>("StudyMorphChips");
            chips.Children.Clear();
            MorphLesson lesson = null;
            try { lesson = Morphology.English.Analyze(studyMorphIndex, entry.Word); } catch { }
            if (lesson == null || ((lesson.Parts == null || lesson.Parts.Length == 0) && (lesson.Roots == null || lesson.Roots.Length == 0)))
            {
                box.Visibility = Visibility.Collapsed;
                return;
            }
            box.Visibility = Visibility.Visible;
            if (lesson.Parts != null)
            {
                for (int i = 0; i < lesson.Parts.Length; i++)
                {
                    if (i > 0) chips.Children.Add(new TextBlock { Text = "+", Foreground = Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 6, 4) });
                    chips.Children.Add(BuildMorphChip(lesson.Parts[i]));
                }
            }
            if (lesson.Roots != null)
            {
                foreach (var root in lesson.Roots)
                    chips.Children.Add(BuildMorphChip(root));
            }
        }

        Border BuildMorphChip(MorphPart part)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = part.Form, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Accent });
            if (!String.IsNullOrWhiteSpace(part.Hint))
                sp.Children.Add(new TextBlock { Text = " " + part.Hint, FontSize = 12, Foreground = Muted });
            return new Border
            {
                Background = StudyHighlightBg, CornerRadius = new CornerRadius(7),
                Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 4),
                Child = sp
            };
        }

        void UpdateRateButtonLabels(VocabEntry entry)
        {
            Part<TextBlock>("StudyRateAgainSub").Text = StudyScheduler.PreviewInterval(entry, 1);
            Part<TextBlock>("StudyRateHardSub").Text = StudyScheduler.PreviewInterval(entry, 2);
            Part<TextBlock>("StudyRateGoodSub").Text = StudyScheduler.PreviewInterval(entry, 3);
            Part<TextBlock>("StudyRateEasySub").Text = StudyScheduler.PreviewInterval(entry, 4);
        }

        void RevealStudyCard(int hintRating)
        {
            if (activeCard == null || studyRevealed) return;
            studyRevealed = true;
            RenderStudyContext(activeCard.Entry, false);
            Part<TextBlock>("StudyRecallPrompt").Visibility = Visibility.Collapsed;
            var reveal = Part<StackPanel>("StudyRevealArea");
            reveal.Visibility = Visibility.Visible;
            RevealWorkspace(reveal, 0, 10);
            Part<System.Windows.Controls.Primitives.UniformGrid>("StudyRecallRow").Visibility = Visibility.Collapsed;
            Part<System.Windows.Controls.Primitives.UniformGrid>("StudyRateRow").Visibility = Visibility.Visible;
            if (hintRating == 1 && !activeCard.Requeued) activeCard.MissedFirst = true;
            MaybeAutoEnrichActiveCard();
        }

        void MaybeAutoEnrichActiveCard()
        {
            if (!studyAutoAiEnrich || activeCard == null) return;
            var entry = activeCard.Entry;
            bool canDict = LanguageRouting.DictionaryTerm(entry.Word, "en") != null;
            bool needDict = canDict && (entry.Senses == null || entry.Senses.Length == 0);
            bool needExample = String.IsNullOrWhiteSpace(entry.ExampleEn);
            if (!needDict && !needExample) return;
            var profile = preferences.Active;
            if (profile == null || !profile.HasCredentials()) return;
            AutoEnrichActiveCardAsync(activeCard, needDict, needExample, profile);
        }

        async void AutoEnrichActiveCardAsync(StudySessionCard card, bool needDict, bool needExample, ApiProfile profile)
        {
            var entry = card.Entry;
            CancelStudyAi();
            var op = new CancellationTokenSource();
            studyAiOp = op;
            var statusLabel = Part<TextBlock>("StudyExampleStatus");
            statusLabel.Text = "✦ AI 正在补充词典详释与例句…";
            try
            {
                var dummy = new Reading { Selection = entry.Word, FirstLanguage = "zh", SecondLanguage = "en" };
                dummy.Result = Translation.Single(dummy, "en-zh", entry.PrimaryMeaning(), entry.Ipa);
                VocabSense[] newSenses = null;
                string newIpa = null;
                if (needDict)
                {
                    var dict = await Gemini.Define(dummy, profile, op.Token);
                    if (op.IsCancellationRequested || activeCard == null || activeCard.Entry.Key != entry.Key) return;
                    if (dict != null && dict.senses != null && dict.senses.Length > 0)
                    {
                        newSenses = dict.senses.Where(s => s != null && !String.IsNullOrWhiteSpace(s.meaning))
                            .Select(s => new VocabSense { Pos = s.pos ?? "", Meaning = s.meaning.Trim() }).ToArray();
                        entry.Senses = newSenses;
                        if (!String.IsNullOrWhiteSpace(dict.ipa)) { entry.Ipa = dict.ipa; newIpa = dict.ipa; }
                        if (VocabStore.Local.Contains(entry.Word)) VocabStore.Local.EnrichFromDictionary(entry.Word, dict);
                        if (!String.IsNullOrWhiteSpace(card.PlanId)) WordbookStore.Local.EnrichPlanEntry(card.PlanId, entry.Key, newIpa, newSenses, null, null);
                        Part<TextBlock>("StudyHeroIpa").Text = entry.DisplayIpa();
                        PopulateStudyMeaning(entry);
                    }
                }
                if (needExample && !op.IsCancellationRequested && activeCard != null && activeCard.Entry.Key == entry.Key)
                {
                    string pos = entry.Senses != null && entry.Senses.Length > 0 ? (entry.Senses[0].Pos ?? "") : "";
                    string meaning = entry.PrimaryMeaning();
                    var res = await Gemini.Examples(dummy, entry.Word, pos, meaning, 1, profile, op.Token);
                    if (op.IsCancellationRequested || activeCard == null || activeCard.Entry.Key != entry.Key) return;
                    if (res != null && res.Items != null && res.Items.Length > 0)
                    {
                        entry.ExampleEn = res.Items[0].Sentence;
                        entry.ExampleZh = res.Items[0].Translation;
                        if (VocabStore.Local.Contains(entry.Word)) VocabStore.Local.EnrichExample(entry.Word, entry.ExampleEn, entry.ExampleZh);
                        if (!String.IsNullOrWhiteSpace(card.PlanId)) WordbookStore.Local.EnrichPlanEntry(card.PlanId, entry.Key, null, null, entry.ExampleEn, entry.ExampleZh);
                        RenderStudyContext(entry, false);
                        PopulateStudyMeaning(entry);
                    }
                }
                if (!op.IsCancellationRequested && activeCard != null && activeCard.Entry.Key == entry.Key)
                    statusLabel.Text = "✦ AI 详释与例句已缓存";
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!op.IsCancellationRequested && activeCard != null && activeCard.Entry.Key == entry.Key)
                    statusLabel.Text = "";
            }
            finally { if (studyAiOp == op) studyAiOp = null; }
        }

        void HintNextSpellingLetter()
        {
            if (activeCard == null || studyRevealed) return;
            string expected = activeCard.Entry.Word.Trim();
            var input = Part<TextBox>("StudySpellInput");
            string cur = input.Text ?? "";
            int match = 0;
            while (match < cur.Length && match < expected.Length && Char.ToLowerInvariant(cur[match]) == Char.ToLowerInvariant(expected[match]))
                match++;
            int nextLen = Math.Min(expected.Length, match + 1);
            input.Text = expected.Substring(0, nextLen);
            input.CaretIndex = input.Text.Length;
            input.Focus();
        }

        void CheckSpellingInput()
        {
            if (activeCard == null) return;
            var input = Part<TextBox>("StudySpellInput");
            string typed = (input.Text ?? "").Trim();
            string expected = activeCard.Entry.Word.Trim();
            bool correct = String.Equals(typed, expected, StringComparison.OrdinalIgnoreCase);

            var fb = Part<TextBlock>("StudySpellFeedback");
            fb.Inlines.Clear();
            fb.Visibility = Visibility.Visible;
            if (correct)
            {
                fb.Inlines.Add(new Run("✓ 拼写完全正确：") { Foreground = StudyGreenInk, FontWeight = FontWeights.SemiBold });
                fb.Inlines.Add(new Run(expected) { Foreground = StudyGreenInk, FontWeight = FontWeights.Bold });
            }
            else
            {
                fb.Inlines.Add(new Run("正确拼写：") { Foreground = Muted, FontSize = 13 });
                for (int i = 0; i < expected.Length; i++)
                {
                    bool ok = i < typed.Length && Char.ToLowerInvariant(typed[i]) == Char.ToLowerInvariant(expected[i]);
                    fb.Inlines.Add(new Run(expected[i].ToString())
                    {
                        Foreground = ok ? StudyGreenInk : StudyCoralInk,
                        FontWeight = FontWeights.Bold,
                        TextDecorations = ok ? null : TextDecorations.Underline
                    });
                }
                if (typed.Length > 0)
                    fb.Inlines.Add(new Run("   （输入：" + typed + "）") { Foreground = Muted, FontSize = 12.5 });
                if (!activeCard.Requeued) activeCard.MissedFirst = true;
            }
            input.IsEnabled = false;
            Part<Button>("StudySpellHintBtn").IsEnabled = false;
            Part<Button>("StudySpellCheckBtn").IsEnabled = false;
            RevealStudyCard(correct ? 3 : 1);
        }

        void GradeStudyCard(int rating)
        {
            if (activeCard == null) return;
            var card = activeCard;
            bool isStarredNow = VocabStore.Local.Contains(card.Entry.Word);
            var snapshot = new StudyUndoRecord
            {
                Card = card,
                PreviousEntry = card.Entry.Clone(),
                WasStarred = isStarredNow,
                PlanId = card.PlanId
            };

            VocabEntry updated = null;
            if (isStarredNow)
            {
                updated = VocabStore.Local.RecordReview(card.Entry.Word, rating);
                if (!String.IsNullOrWhiteSpace(card.PlanId))
                    WordbookStore.Local.RecordPlanReview(card.PlanId, card.Entry, rating);
            }
            else if (!String.IsNullOrWhiteSpace(card.PlanId))
            {
                updated = WordbookStore.Local.RecordPlanReview(card.PlanId, card.Entry, rating);
                VocabStore.Local.RecordDailyActivity();
            }
            else
            {
                updated = VocabStore.Local.RecordReview(card.Entry.Word, rating);
            }
            if (updated != null) card.Entry = updated;

            if (rating <= 1)
            {
                card.MissedFirst = true;
                var retry = new StudySessionCard
                {
                    Entry = card.Entry.Clone(),
                    IsStarred = isStarredNow,
                    PlanId = card.PlanId,
                    SourceLabel = card.SourceLabel,
                    Requeued = true,
                    MissedFirst = true
                };
                int insertAt = Math.Min(studyQueue.Count, 2);
                studyQueue.Insert(insertAt, retry);
                snapshot.RequeuedAdded = true;
            }
            else
            {
                if (!card.Requeued && !card.MissedFirst)
                {
                    studyFirstPassCorrect++;
                    snapshot.FirstPassCounted = true;
                }
                if (!studyCompleted.Any(c => c.Entry.Key == card.Entry.Key))
                {
                    studyCompleted.Add(card);
                    snapshot.CompletedAdded = true;
                }
            }
            studyUndo.Push(snapshot);
            PresentNextStudyCard();
        }

        void UndoLastGrade()
        {
            if (!StudySessionOpen || studyUndo.Count == 0) return;
            var rec = studyUndo.Pop();
            if (activeCard != null) studyQueue.Insert(0, activeCard);
            if (rec.RequeuedAdded)
            {
                int idx = studyQueue.FindIndex(c => c.Requeued && c.Entry.Key == rec.Card.Entry.Key);
                if (idx >= 0) studyQueue.RemoveAt(idx);
            }
            if (rec.CompletedAdded && studyCompleted.Count > 0 && studyCompleted[studyCompleted.Count - 1].Entry.Key == rec.Card.Entry.Key)
                studyCompleted.RemoveAt(studyCompleted.Count - 1);
            if (rec.FirstPassCounted && studyFirstPassCorrect > 0)
                studyFirstPassCorrect--;

            rec.Card.Entry = rec.PreviousEntry.Clone();
            if (rec.WasStarred)
            {
                VocabStore.Local.RestoreSnapshot(rec.PreviousEntry, true);
                if (!String.IsNullOrWhiteSpace(rec.PlanId))
                    WordbookStore.Local.RestorePlanSnapshot(rec.PlanId, rec.PreviousEntry);
            }
            else if (!String.IsNullOrWhiteSpace(rec.PlanId))
            {
                WordbookStore.Local.RestorePlanSnapshot(rec.PlanId, rec.PreviousEntry);
                VocabStore.Local.RevertDailyActivity();
            }
            else
            {
                VocabStore.Local.RestoreSnapshot(rec.PreviousEntry, true);
            }

            activeCard = rec.Card;
            studyRevealed = false;
            quizPickedIndex = -1;
            RenderActiveStudyCard(true);
        }

        void ShowStudySummary()
        {
            activeCard = null;
            int count = studyCompleted.Count;
            int accuracy = count > 0 ? (int)Math.Round(100.0 * studyFirstPassCorrect / count) : 100;
            var stats = VocabStore.Local.GetStats();
            int streak = stats.EffectiveStreak(DateTime.Now);

            Part<TextBlock>("SummaryCount").Text = count + " 词";
            Part<TextBlock>("SummaryAccuracy").Text = accuracy + "%";
            Part<TextBlock>("SummaryStreak").Text = streak + " 天";
            Part<TextBlock>("StudySummarySubtitle").Text = "艾宾浩斯复习计划已自动更新，下次遗忘临界点前会提醒你巩固。";

            var chips = Part<WrapPanel>("SummaryWordChips");
            chips.Children.Clear();
            foreach (var item in studyCompleted)
            {
                chips.Children.Add(new Border
                {
                    Background = item.MissedFirst ? StudyAmberBg : StudyHighlightBg,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(4),
                    Child = new TextBlock { Text = item.Entry.Word, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = item.MissedFirst ? StudyAmberInk : Accent }
                });
            }
            ShowStudySubpage("StudySummary", DepthShift);
            UpdateStudyBadge();
        }

        void SpeakStudyEntry(VocabEntry entry)
        {
            if (entry == null || String.IsNullOrWhiteSpace(entry.Word)) return;
            var dummy = new Reading { Selection = entry.Word, FirstLanguage = "zh", SecondLanguage = "en" };
            dummy.Result = Translation.Single(dummy, "en-zh", entry.PrimaryMeaning().Length > 0 ? entry.PrimaryMeaning() : entry.Word, entry.Ipa);
            var _ = speech.Toggle(dummy, Part<Grid>("StudyPanel"));
        }

        void SpeakStudyContext(VocabEntry entry)
        {
            if (entry == null) return;
            string sentence = !String.IsNullOrWhiteSpace(entry.ExampleEn) ? entry.ExampleEn : entry.Context;
            if (String.IsNullOrWhiteSpace(sentence)) return;
            var dummy = new Reading { Selection = sentence, FirstLanguage = "zh", SecondLanguage = "en" };
            dummy.Result = Translation.Single(dummy, "en-zh", sentence, null);
            var _ = speech.Toggle(dummy, Part<Grid>("StudyPanel"));
        }

        void CancelStudyAi()
        {
            var op = studyAiOp;
            studyAiOp = null;
            if (op != null) { op.Cancel(); op.Dispose(); }
        }

        async void GenerateStudyDictionary()
        {
            if (activeCard == null) return;
            var entry = activeCard.Entry;
            var profile = preferences.Active;
            if (profile == null || !profile.HasCredentials()) { Part<TextBlock>("StudyExampleStatus").Text = ApiHint(); return; }
            CancelStudyAi();
            var op = new CancellationTokenSource();
            studyAiOp = op;
            var statusLabel = Part<TextBlock>("StudyExampleStatus");
            var btn = Part<Button>("StudyGenDict");
            btn.IsEnabled = false;
            statusLabel.Text = "正在补全完整词典释义…";
            try
            {
                var dummy = new Reading { Selection = entry.Word, FirstLanguage = "zh", SecondLanguage = "en" };
                dummy.Result = Translation.Single(dummy, "en-zh", entry.PrimaryMeaning(), entry.Ipa);
                var dict = await Gemini.Define(dummy, profile, op.Token);
                if (op.IsCancellationRequested || activeCard == null || activeCard.Entry.Key != entry.Key) return;
                if (dict != null && dict.senses != null && dict.senses.Length > 0)
                {
                    var newSenses = dict.senses.Where(s => s != null && !String.IsNullOrWhiteSpace(s.meaning))
                        .Select(s => new VocabSense { Pos = s.pos ?? "", Meaning = s.meaning.Trim() }).ToArray();
                    entry.Senses = newSenses;
                    if (!String.IsNullOrWhiteSpace(dict.ipa)) entry.Ipa = dict.ipa;
                    if (VocabStore.Local.Contains(entry.Word)) VocabStore.Local.EnrichFromDictionary(entry.Word, dict);
                    if (!String.IsNullOrWhiteSpace(activeCard.PlanId)) WordbookStore.Local.EnrichPlanEntry(activeCard.PlanId, entry.Key, dict.ipa, newSenses, null, null);
                    Part<TextBlock>("StudyHeroIpa").Text = entry.DisplayIpa();
                    PopulateStudyMeaning(entry);
                    statusLabel.Text = "词典释义已补全并缓存";
                }
                else statusLabel.Text = "未获取到词典释义。";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!op.IsCancellationRequested) statusLabel.Text = "补全失败：" + ex.Message; }
            finally { if (studyAiOp == op) { studyAiOp = null; btn.IsEnabled = true; } }
        }

        async void GenerateStudyExample()
        {
            if (activeCard == null) return;
            var entry = activeCard.Entry;
            var profile = preferences.Active;
            if (profile == null || !profile.HasCredentials()) { Part<TextBlock>("StudyExampleStatus").Text = ApiHint(); return; }
            CancelStudyAi();
            var op = new CancellationTokenSource();
            studyAiOp = op;
            var statusLabel = Part<TextBlock>("StudyExampleStatus");
            var btn = Part<Button>("StudyGenExample");
            btn.IsEnabled = false;
            statusLabel.Text = "正在生成地道语境例句…";
            try
            {
                string pos = entry.Senses != null && entry.Senses.Length > 0 ? (entry.Senses[0].Pos ?? "") : "";
                string meaning = entry.PrimaryMeaning();
                var dummy = new Reading { Selection = entry.Word, FirstLanguage = "zh", SecondLanguage = "en" };
                var result = await Gemini.Examples(dummy, entry.Word, pos, meaning, 1, profile, op.Token);
                if (op.IsCancellationRequested || activeCard == null || activeCard.Entry.Key != entry.Key) return;
                if (result != null && result.Items != null && result.Items.Length > 0)
                {
                    entry.ExampleEn = result.Items[0].Sentence;
                    entry.ExampleZh = result.Items[0].Translation;
                    if (VocabStore.Local.Contains(entry.Word)) VocabStore.Local.EnrichExample(entry.Word, entry.ExampleEn, entry.ExampleZh);
                    if (!String.IsNullOrWhiteSpace(activeCard.PlanId)) WordbookStore.Local.EnrichPlanEntry(activeCard.PlanId, entry.Key, null, null, entry.ExampleEn, entry.ExampleZh);
                    RenderStudyContext(entry, false);
                    PopulateStudyMeaning(entry);
                    statusLabel.Text = "例句已缓存";
                }
                else statusLabel.Text = "未生成例句，请重试。";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!op.IsCancellationRequested) statusLabel.Text = "生成失败：" + ex.Message; }
            finally { if (studyAiOp == op) { studyAiOp = null; btn.IsEnabled = true; } }
        }

        /* ==================== 3. Vocab Book Management ==================== */
        void OpenVocabBook(bool openAddForm, bool openBatchForm)
        {
            ShowStudySubpage("StudyVocab", DepthShift);
            Part<Border>("AddWordBox").Visibility = openAddForm ? Visibility.Visible : Visibility.Collapsed;
            Part<Border>("BatchImportBox").Visibility = openBatchForm ? Visibility.Visible : Visibility.Collapsed;
            expandedVocabKey = null;
            RefreshVocabList();
            if (openAddForm) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Part<TextBox>("AddWordInput").Focus()));
            else if (openBatchForm) Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => Part<TextBox>("BatchImportInput").Focus()));
        }

        void ToggleAddWordBox()
        {
            Part<Border>("BatchImportBox").Visibility = Visibility.Collapsed;
            var box = Part<Border>("AddWordBox");
            bool show = box.Visibility != Visibility.Visible;
            box.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) { RevealWorkspace(box, 0, -6); Part<TextBox>("AddWordInput").Focus(); }
        }

        void ToggleBatchImportBox()
        {
            Part<Border>("AddWordBox").Visibility = Visibility.Collapsed;
            var box = Part<Border>("BatchImportBox");
            bool show = box.Visibility != Visibility.Visible;
            box.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (show) { RevealWorkspace(box, 0, -6); Part<TextBox>("BatchImportInput").Focus(); }
        }

        void RunBatchImport()
        {
            var box = Part<TextBox>("BatchImportInput");
            var res = VocabStore.Local.ImportLines(box.Text);
            Part<TextBlock>("BatchImportStatus").Text = "导入完成：新增 " + res.Item1 + " 词" +
                (res.Item2 > 0 ? "，补全 " + res.Item2 + " 词" : "") +
                (res.Item3 > 0 ? "，跳过 " + res.Item3 + " 项" : "") + "。";
            if (res.Item1 > 0 || res.Item2 > 0) box.Clear();
            RefreshVocabList();
        }

        void ExportVocabToCsv()
        {
            if (VocabStore.Local.All().Length == 0) { status.Text = "生词本为空，暂无可导出的单词。"; return; }
            var dialog = new SaveFileDialog
            {
                Title = "导出生词本为 CSV",
                Filter = "CSV 文件 (*.csv)|*.csv",
                FileName = "Pisces-生词本-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".csv"
            };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(dialog.FileName, VocabStore.Local.ExportCsv(), new UTF8Encoding(true));
                status.Text = "已导出生词本：" + Path.GetFileName(dialog.FileName);
            }
            catch (Exception ex) { status.Text = "导出失败：" + ex.Message; }
        }

        void CycleVocabSort()
        {
            vocabSortMode = (vocabSortMode + 1) % 3;
            string[] names = { "排序：最近收藏", "排序：最易遗忘", "排序：字母 A-Z" };
            Part<Button>("VocabSortBtn").Content = names[vocabSortMode];
            RefreshVocabList();
        }

        void SaveManualVocabWord()
        {
            var wBox = Part<TextBox>("AddWordInput");
            var mBox = Part<TextBox>("AddMeaningInput");
            var cBox = Part<TextBox>("AddContextInput");
            var hint = Part<TextBlock>("AddWordHint");

            string w = (wBox.Text ?? "").Trim();
            string m = (mBox.Text ?? "").Trim();
            string c = (cBox.Text ?? "").Trim();
            if (w.Length == 0) { hint.Text = "请填写英文单词。"; return; }
            if (m.Length == 0)
            {
                var gloss = Morphology.English.Entry(VocabStore.NormalizeKey(w));
                if (gloss != null && !String.IsNullOrWhiteSpace(gloss.Gloss)) m = gloss.Gloss;
            }
            if (m.Length == 0) { hint.Text = "本地词库未收录此词，请手动填写中文释义。"; mBox.Focus(); return; }
            VocabStore.Local.AddManual(w, m, null, c);
            wBox.Clear(); mBox.Clear(); cBox.Clear();
            hint.Text = "已存入「" + w + "」（" + m + "）。";
            wBox.Focus();
            RefreshVocabList();
        }

        void RefreshVocabList()
        {
            var all = VocabStore.Local.All();
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            string query = (Part<TextBox>("VocabSearch").Text ?? "").Trim();

            IEnumerable<VocabEntry> filtered = all;
            if (vocabFilter == "due") filtered = filtered.Where(w => w.IsDue(now));
            else if (vocabFilter == "new") filtered = filtered.Where(w => w.IsNew);
            else if (vocabFilter == "mastered") filtered = filtered.Where(w => w.Mastered);

            if (query.Length > 0)
            {
                filtered = filtered.Where(w =>
                    (w.Word != null && w.Word.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (w.Translation != null && w.Translation.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (w.Senses != null && w.Senses.Any(s => s != null && s.Meaning != null && s.Meaning.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)));
            }

            if (vocabSortMode == 1) filtered = filtered.OrderBy(w => w.Mastered ? 1 : 0).ThenBy(w => w.RetentionPercent(now)).ThenBy(w => w.DueAt);
            else if (vocabSortMode == 2) filtered = filtered.OrderBy(w => w.Word, StringComparer.OrdinalIgnoreCase);
            else filtered = filtered.OrderByDescending(w => w.AddedAt);

            var items = filtered.ToArray();
            Part<TextBlock>("VocabTotalLabel").Text = "共 " + all.Length + " 词" + (items.Length != all.Length ? " · 当前显示 " + items.Length + " 词" : "");

            var body = Part<StackPanel>("VocabListBody");
            body.Children.Clear();
            var empty = Part<TextBlock>("VocabListEmpty");
            if (items.Length == 0) { empty.Text = all.Length == 0 ? "还没有收藏任何单词" : "没有符合筛选条件的单词"; return; }
            empty.Text = "";

            for (int i = 0; i < items.Length; i++)
                body.Children.Add(BuildVocabRow(items[i], now, i + 1 < items.Length));
        }

        FrameworkElement BuildVocabRow(VocabEntry entry, long now, bool divider)
        {
            var outer = new StackPanel();
            bool isExpanded = expandedVocabKey == entry.Key;

            var row = new DockPanel { Margin = new Thickness(4, 9, 4, 9), Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(tools, Dock.Right);
            tools.Children.Add(BuildStatusPill(entry, now));

            var speak = new Button { Content = "\uE767", Style = (Style)view.FindResource("IconButton"), Width = 28, Height = 28, FontSize = 13, Foreground = Muted, Margin = new Thickness(6, 0, 0, 0), ToolTip = "朗读发音" };
            speak.Click += delegate(object s, RoutedEventArgs e) { e.Handled = true; SpeakStudyEntry(entry); };
            tools.Children.Add(speak);

            var practice = new Button { Content = "\uE768", Style = (Style)view.FindResource("IconButton"), Width = 28, Height = 28, FontSize = 11.5, Foreground = Accent, ToolTip = "单独练习此词" };
            practice.Click += delegate(object s, RoutedEventArgs e) { e.Handled = true; StartSingleWordStudy(entry); };
            tools.Children.Add(practice);

            var toggleMaster = new Button { Content = entry.Mastered ? "\uE72C" : "\uE73E", Style = (Style)view.FindResource("IconButton"), Width = 28, Height = 28, FontSize = 12.5, Foreground = entry.Mastered ? Muted : StudyGreenInk, ToolTip = entry.Mastered ? "重置为待学习" : "标为已掌握" };
            toggleMaster.Click += delegate(object s, RoutedEventArgs e) { e.Handled = true; VocabStore.Local.SetMastered(entry.Word, !entry.Mastered); };
            tools.Children.Add(toggleMaster);

            var del = new Button { Content = "\uE74D", Style = (Style)view.FindResource("IconButton"), Width = 28, Height = 28, FontSize = 12.5, Foreground = Muted, ToolTip = "移出生词本" };
            del.Click += delegate(object s, RoutedEventArgs e) { e.Handled = true; VocabStore.Local.Remove(entry.Word); };
            tools.Children.Add(del);
            row.Children.Add(tools);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            var head = new StackPanel { Orientation = Orientation.Horizontal };
            head.Children.Add(new TextBlock { Text = entry.Word, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)view.FindResource("Ink") });
            string ipa = entry.DisplayIpa();
            if (!String.IsNullOrEmpty(ipa))
                head.Children.Add(new TextBlock { Text = ipa, FontSize = 12.5, Foreground = Muted, Margin = new Thickness(8, 2, 0, 0) });
            info.Children.Add(head);
            string meaning = entry.PrimaryMeaning();
            if (!String.IsNullOrEmpty(meaning))
                info.Children.Add(new TextBlock { Text = meaning, FontSize = 13, Foreground = (Brush)view.FindResource("Ink"), Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) });
            string ctx = !String.IsNullOrWhiteSpace(entry.ExampleEn) ? entry.ExampleEn : entry.Context;
            if (!String.IsNullOrWhiteSpace(ctx))
                info.Children.Add(new TextBlock { Text = ctx, FontSize = 12, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            row.Children.Add(info);

            row.MouseLeftButtonUp += delegate {
                expandedVocabKey = isExpanded ? null : entry.Key;
                RefreshVocabList();
            };
            outer.Children.Add(row);

            if (isExpanded) outer.Children.Add(BuildVocabInlineEditor(entry, now));

            return new Border
            {
                Child = outer,
                BorderBrush = divider ? Frozen(Color.FromRgb(239, 236, 245)) : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, divider ? 1 : 0)
            };
        }

        FrameworkElement BuildVocabInlineEditor(VocabEntry entry, long now)
        {
            var stack = new StackPanel();
            stack.Children.Add(new TextBlock
            {
                Text = "记忆状态：" + entry.StageLabel() + " · 复习 " + entry.ReviewCount + " 次 · 遗忘 " + entry.LapseCount + " 次 · 下次复习：" + entry.DueLabel(now),
                FontSize = 12, Foreground = Accent, Margin = new Thickness(0, 0, 0, 8)
            });

            var g1 = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
            g1.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var meaningBox = new TextBox { Text = entry.Translation ?? "", ToolTip = "中文释义", Margin = new Thickness(0, 0, 8, 0) };
            var ipaBox = new TextBox { Text = entry.Ipa ?? "", ToolTip = "音标（如 /.../）" };
            g1.Children.Add(meaningBox); Grid.SetColumn(ipaBox, 1); g1.Children.Add(ipaBox);
            stack.Children.Add(g1);

            var ctxBox = new TextBox { Text = entry.Context ?? "", ToolTip = "收藏原句上下文", Margin = new Thickness(0, 0, 0, 6) };
            var exEnBox = new TextBox { Text = entry.ExampleEn ?? "", ToolTip = "英文例句", Margin = new Thickness(0, 0, 0, 6) };
            var exZhBox = new TextBox { Text = entry.ExampleZh ?? "", ToolTip = "例句中文翻译", Margin = new Thickness(0, 0, 0, 8) };
            stack.Children.Add(ctxBox);
            stack.Children.Add(exEnBox);
            stack.Children.Add(exZhBox);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var saveBtn = new Button { Content = "保存修改", Style = (Style)view.FindResource("Primary"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 0) };
            saveBtn.Click += delegate {
                VocabStore.Local.UpdateEntry(entry.Key, meaningBox.Text, ipaBox.Text, ctxBox.Text, exEnBox.Text, exZhBox.Text);
                expandedVocabKey = null;
            };
            var closeBtn = new Button { Content = "收起", Padding = new Thickness(10, 5, 10, 5) };
            closeBtn.Click += delegate { expandedVocabKey = null; RefreshVocabList(); };
            actions.Children.Add(saveBtn);
            actions.Children.Add(closeBtn);
            stack.Children.Add(actions);

            var card = new Border
            {
                Child = stack,
                Background = StudySoftRowBg,
                BorderBrush = Frozen(Color.FromRgb(231, 226, 241)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(4, 0, 4, 10)
            };
            RevealWorkspace(card, 0, -4);
            return card;
        }

        /* ==================== 4. Cloud Wordbook Library & Plan Archives ==================== */
        void OpenWordbooks(bool openPlansTab)
        {
            pendingDeletePlanId = null;
            ShowStudySubpage("StudyBooks", DepthShift);
            SwitchBooksTab(openPlansTab);
            if (wordbookCatalog == null) wordbookCatalog = WordbookStore.Local.LoadCachedCatalog();
            RenderWordbookCatalog();
            RefreshSavedPlansList();
            LoadWordbookCatalogAsync(false);
        }

        void SwitchBooksTab(bool showPlans)
        {
            pendingDeletePlanId = null;
            Part<RadioButton>("TabWordbookCatalog").IsChecked = !showPlans;
            Part<RadioButton>("TabSavedPlans").IsChecked = showPlans;
            Part<Grid>("WordbookCatalogView").Visibility = showPlans ? Visibility.Collapsed : Visibility.Visible;
            Part<Grid>("SavedPlansView").Visibility = showPlans ? Visibility.Visible : Visibility.Collapsed;
            Part<Border>("WordbookCatFilterBar").Visibility = showPlans ? Visibility.Collapsed : Visibility.Visible;
            if (showPlans) RefreshSavedPlansList();
            else RenderWordbookCatalog();
        }

        async void LoadWordbookCatalogAsync(bool forceToast)
        {
            var prev = wordbookOp;
            wordbookOp = new CancellationTokenSource();
            if (prev != null) { prev.Cancel(); prev.Dispose(); }
            var op = wordbookOp;

            var statusText = Part<TextBlock>("WordbookCatalogStatus");
            var refreshBtn = Part<Button>("RefreshWordbooks");
            refreshBtn.IsEnabled = false;
            if (wordbookCatalog == null || wordbookCatalog.books == null || wordbookCatalog.books.Length == 0)
                statusText.Text = "正在从云端获取词书目录…";
            try
            {
                var cat = await WordbookStore.Local.FetchCatalog(op.Token);
                if (op.IsCancellationRequested) return;
                wordbookCatalog = cat;
                statusText.Text = "";
                RenderWordbookCatalog();
                if (forceToast) Part<TextBlock>("StudyBooksHint").Text = "已同步云端最新词书目录（共 " + cat.books.Length + " 本词书）。";
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!op.IsCancellationRequested && (wordbookCatalog == null || wordbookCatalog.books == null || wordbookCatalog.books.Length == 0))
                    statusText.Text = "无法连接云端词书库：" + ex.Message + "\n请检查网络后点击「刷新书库」。";
            }
            finally
            {
                if (wordbookOp == op) refreshBtn.IsEnabled = true;
            }
        }

        void RenderWordbookCatalog()
        {
            if (view == null) return;
            var host = Part<StackPanel>("WordbookCatalogList");
            host.Children.Clear();
            var statusText = Part<TextBlock>("WordbookCatalogStatus");

            if (wordbookCatalog == null || wordbookCatalog.books == null || wordbookCatalog.books.Length == 0)
            {
                UpdateWordbookMergeBar();
                return;
            }
            statusText.Text = "";

            IEnumerable<WordbookInfo> items = wordbookCatalog.books;
            if (wordbookCategory != "all")
                items = items.Where(b => b != null && String.Equals(b.category, wordbookCategory, StringComparison.Ordinal));
            var list = items.ToArray();

            if (list.Length == 0)
            {
                statusText.Text = "该分类下暂无词书。";
                UpdateWordbookMergeBar();
                return;
            }

            for (int i = 0; i < list.Length; i++)
                host.Children.Add(BuildWordbookRow(list[i], i + 1 < list.Length));

            UpdateWordbookMergeBar();
        }

        FrameworkElement BuildWordbookRow(WordbookInfo book, bool divider)
        {
            bool downloaded = WordbookStore.Local.IsBookDownloaded(book);
            bool downloading = downloadingBookIds.Contains(book.id);
            if (!downloaded && selectedBookIds.Contains(book.id)) selectedBookIds.Remove(book.id);

            var row = new DockPanel { Margin = new Thickness(4, 10, 4, 10) };

            // Left checkbox for multi-select (enabled once downloaded)
            var check = new CheckBox
            {
                IsChecked = downloaded && selectedBookIds.Contains(book.id),
                IsEnabled = downloaded && !downloading,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 12, 0),
                ToolTip = downloaded ? "勾选以加入新学习计划（可多选随机打乱合并）" : "请先点击右侧下载词书"
            };
            check.Checked += delegate { selectedBookIds.Add(book.id); UpdateWordbookMergeBar(); };
            check.Unchecked += delegate { selectedBookIds.Remove(book.id); UpdateWordbookMergeBar(); };
            DockPanel.SetDock(check, Dock.Left);
            row.Children.Add(check);

            // Right download / status buttons
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);
            if (downloading)
            {
                actions.Children.Add(new Border
                {
                    Background = StudyHighlightBg, CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(10, 4, 10, 4), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "下载中…", FontSize = 12, Foreground = Accent, FontWeight = FontWeights.SemiBold }
                });
            }
            else if (downloaded)
            {
                actions.Children.Add(new Border
                {
                    Background = StudyGreenBg, CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(9, 3, 9, 3), VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 4, 0),
                    Child = new TextBlock { Text = "已下载", FontSize = 11.5, Foreground = StudyGreenInk, FontWeight = FontWeights.SemiBold }
                });
                var delCache = new Button
                {
                    Content = "\uE74D", Style = (Style)view.FindResource("IconButton"),
                    Width = 28, Height = 28, FontSize = 12, Foreground = Muted,
                    ToolTip = "移除本地词书缓存（不会影响已创建的学习计划）"
                };
                delCache.Click += delegate {
                    selectedBookIds.Remove(book.id);
                    WordbookStore.Local.DeleteDownloadedBook(book.id);
                };
                actions.Children.Add(delCache);
            }
            else
            {
                var dlBtn = new Button
                {
                    Content = "下载 (" + FormatBytes(book.size) + ")",
                    Padding = new Thickness(11, 5, 11, 5),
                    FontSize = 12,
                    Background = Brushes.White,
                    BorderBrush = (Brush)view.FindResource("Line"),
                    Foreground = Accent
                };
                dlBtn.Click += delegate { DownloadWordbookAsync(book); };
                actions.Children.Add(dlBtn);
            }
            row.Children.Add(actions);

            // Center metadata
            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), Background = Brushes.Transparent, Cursor = downloaded ? Cursors.Hand : Cursors.Arrow };
            var titleRow = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new TextBlock { Text = book.name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)view.FindResource("Ink"), VerticalAlignment = VerticalAlignment.Center });

            Brush catBg = book.category == "核电工程" ? StudyAmberBg : book.category == "热工水力" ? StudyGreenBg : StudyHighlightBg;
            Brush catFg = book.category == "核电工程" ? StudyAmberInk : book.category == "热工水力" ? StudyGreenInk : Accent;
            titleRow.Children.Add(new Border
            {
                Background = catBg, CornerRadius = new CornerRadius(8),
                Padding = new Thickness(7, 1.5, 7, 1.5), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = book.category ?? "词书", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = catFg }
            });
            titleRow.Children.Add(new TextBlock
            {
                Text = book.count.ToString("N0", CultureInfo.InvariantCulture) + " 词 · " + FormatBytes(book.size),
                FontSize = 11.5, Foreground = Muted, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center
            });
            info.Children.Add(titleRow);
            if (!String.IsNullOrWhiteSpace(book.description))
                info.Children.Add(new TextBlock { Text = book.description, FontSize = 12.5, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

            info.MouseLeftButtonUp += delegate {
                if (!downloaded || downloading) return;
                check.IsChecked = !(check.IsChecked == true);
            };
            row.Children.Add(info);

            return new Border
            {
                Child = row,
                BorderBrush = divider ? Frozen(Color.FromRgb(239, 236, 245)) : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, divider ? 1 : 0)
            };
        }

        async void DownloadWordbookAsync(WordbookInfo book)
        {
            if (book == null || downloadingBookIds.Contains(book.id)) return;
            downloadingBookIds.Add(book.id);
            RenderWordbookCatalog();
            try
            {
                await WordbookStore.Local.DownloadBook(book, CancellationToken.None);
                selectedBookIds.Add(book.id);
                Part<TextBlock>("StudyBooksHint").Text = "已下载「" + book.name + "」并自动勾选，可继续多选或直接创建学习计划。";
            }
            catch (Exception ex)
            {
                Part<TextBlock>("StudyBooksHint").Text = "下载「" + book.name + "」失败：" + ex.Message;
            }
            finally
            {
                downloadingBookIds.Remove(book.id);
                RenderWordbookCatalog();
            }
        }

        void UpdateWordbookMergeBar()
        {
            if (view == null) return;
            var books = wordbookCatalog != null && wordbookCatalog.books != null
                ? wordbookCatalog.books.Where(b => b != null && selectedBookIds.Contains(b.id) && WordbookStore.Local.IsBookDownloaded(b)).ToArray()
                : new WordbookInfo[0];

            var summary = Part<TextBlock>("WordbookSelectSummary");
            var shuffleCheck = Part<CheckBox>("WordbookShuffleCheck");
            var shuffleNote = Part<TextBlock>("WordbookShuffleNote");
            var createBtn = Part<Button>("CreateWordbookPlan");

            if (books.Length == 0)
            {
                summary.Text = "请先下载并勾选 1 本或多本词书";
                shuffleCheck.IsEnabled = true;
                shuffleNote.Text = "勾选 2 本及以上将自动去重并随机打乱汇成一本";
                createBtn.IsEnabled = false;
                createBtn.Content = "创建计划并开始学习";
            }
            else if (books.Length == 1)
            {
                summary.Text = "已选 1 本：" + books[0].name + "（" + books[0].count.ToString("N0", CultureInfo.InvariantCulture) + " 词）";
                shuffleCheck.IsEnabled = true;
                shuffleNote.Text = "可勾选左侧打乱词序，或保持原书顺序学习";
                createBtn.IsEnabled = true;
                createBtn.Content = "创建计划并开始学习";
            }
            else
            {
                int rawSum = books.Sum(b => b.count);
                summary.Text = "已选 " + books.Length + " 本词书（约 " + rawSum.ToString("N0", CultureInfo.InvariantCulture) + " 词）";
                shuffleCheck.IsChecked = true;
                shuffleCheck.IsEnabled = false;
                shuffleNote.Text = "多本词书将自动去重并随机打乱合并成一本新计划（旧计划保留）";
                createBtn.IsEnabled = true;
                createBtn.Content = "合并打乱并开始学习";
            }
        }

        void CreatePlanFromSelection()
        {
            if (wordbookCatalog == null || wordbookCatalog.books == null) return;
            var books = wordbookCatalog.books
                .Where(b => b != null && selectedBookIds.Contains(b.id) && WordbookStore.Local.IsBookDownloaded(b))
                .ToArray();
            if (books.Length == 0) return;

            bool forceShuffle = books.Length > 1 || Part<CheckBox>("WordbookShuffleCheck").IsChecked == true;
            try
            {
                var plan = WordbookStore.Local.CreatePlan(books, forceShuffle);
                selectedBookIds.Clear();
                Part<TextBlock>("StudyBooksHint").Text = "已创建新计划「" + plan.Name + "」（" + plan.TotalCount + " 词），历史计划已自动存档。";
                StartStudySession(studyMode, false);
            }
            catch (Exception ex)
            {
                Part<TextBlock>("StudyBooksHint").Text = "创建计划失败：" + ex.Message;
            }
        }

        void RefreshSavedPlansList()
        {
            if (view == null) return;
            var plans = WordbookStore.Local.ListSavedPlans();
            string activeId = VocabStore.Local.GetStats().ActivePlanId;

            Part<RadioButton>("TabSavedPlans").Content = plans.Length > 0 ? "我的计划存档 (" + plans.Length + ")" : "我的计划存档";
            var host = Part<StackPanel>("SavedPlansList");
            host.Children.Clear();
            var empty = Part<TextBlock>("SavedPlansEmpty");
            if (plans.Length == 0)
            {
                empty.Text = "还没有创建过词书学习计划。\n前往「云端词书库」下载并选择词书即可创建。";
                return;
            }
            empty.Text = "";
            for (int i = 0; i < plans.Length; i++)
                host.Children.Add(BuildSavedPlanRow(plans[i], plans[i].Id == activeId, i + 1 < plans.Length));
        }

        FrameworkElement BuildSavedPlanRow(StudyPlanSummary plan, bool isActive, bool divider)
        {
            bool confirmingDelete = pendingDeletePlanId == plan.Id;
            var row = new DockPanel { Margin = new Thickness(4, 11, 4, 11) };

            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(actions, Dock.Right);

            if (confirmingDelete)
            {
                var confirmDel = new Button
                {
                    Content = "确认永久删除",
                    Padding = new Thickness(11, 5, 11, 5),
                    Margin = new Thickness(0, 0, 6, 0),
                    Background = StudyCoralBg, BorderBrush = StudyCoralBorder, Foreground = StudyCoralInk,
                    FontWeight = FontWeights.SemiBold, FontSize = 12
                };
                confirmDel.Click += delegate {
                    pendingDeletePlanId = null;
                    WordbookStore.Local.DeletePlanPermanently(plan.Id);
                    RefreshSavedPlansList();
                };
                var cancelDel = new Button { Content = "取消", Padding = new Thickness(10, 5, 10, 5), FontSize = 12 };
                cancelDel.Click += delegate { pendingDeletePlanId = null; RefreshSavedPlansList(); };
                actions.Children.Add(confirmDel);
                actions.Children.Add(cancelDel);
            }
            else
            {
                var mainBtn = new Button
                {
                    Content = isActive ? "继续学习" : "切回此计划",
                    Style = (Style)view.FindResource("Primary"),
                    Padding = new Thickness(12, 5, 12, 5),
                    Margin = new Thickness(0, 0, 6, 0),
                    FontSize = 12
                };
                mainBtn.Click += delegate {
                    if (!isActive) WordbookStore.Local.ActivatePlan(plan.Id);
                    StartStudySession(studyMode, false);
                };
                var delBtn = new Button
                {
                    Content = "永久删除",
                    Padding = new Thickness(10, 5, 10, 5),
                    FontSize = 12,
                    Foreground = StudyCoralInk,
                    Background = Brushes.White,
                    BorderBrush = StudyCoralBorder
                };
                delBtn.Click += delegate { pendingDeletePlanId = plan.Id; RefreshSavedPlansList(); };
                actions.Children.Add(mainBtn);
                actions.Children.Add(delBtn);
            }
            row.Children.Add(actions);

            var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
            var head = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(new TextBlock { Text = plan.Name, FontSize = 14.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)view.FindResource("Ink"), VerticalAlignment = VerticalAlignment.Center });
            if (isActive)
            {
                head.Children.Add(new Border
                {
                    Background = StudyGreenBg, CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7, 1.5, 7, 1.5), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "当前进行中", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = StudyGreenInk }
                });
            }
            if (plan.Shuffled)
            {
                head.Children.Add(new Border
                {
                    Background = StudyHighlightBg, CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(7, 1.5, 7, 1.5), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "随机打乱", FontSize = 11, Foreground = Accent }
                });
            }
            info.Children.Add(head);

            if (plan.BookNames != null && plan.BookNames.Length > 0)
            {
                info.Children.Add(new TextBlock
                {
                    Text = "包含词书：" + String.Join(" · ", plan.BookNames),
                    FontSize = 12, Foreground = Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0)
                });
            }

            // Progress bar
            int total = Math.Max(1, plan.TotalCount);
            double ratio = Math.Min(1.0, (double)plan.LearnedCount / total);
            var barGrid = new Grid { Height = 5, Margin = new Thickness(0, 6, 0, 4), MaxWidth = 280, HorizontalAlignment = HorizontalAlignment.Left, Width = 220 };
            barGrid.Children.Add(new Border { Background = Frozen(Color.FromRgb(238, 234, 246)), CornerRadius = new CornerRadius(2.5) });
            if (ratio > 0)
            {
                var fill = new Grid();
                fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.03, ratio), GridUnitType.Star) });
                fill.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1.0 - Math.Max(0.03, ratio)), GridUnitType.Star) });
                fill.Children.Add(new Border { Background = isActive ? Accent : StudyGreenInk, CornerRadius = new CornerRadius(2.5) });
                barGrid.Children.Add(fill);
            }
            info.Children.Add(barGrid);

            info.Children.Add(new TextBlock
            {
                Text = "已学 " + plan.LearnedCount + " / " + plan.TotalCount + " 词 · 已掌握 " + plan.MasteredCount + " 词 · 最近学习 " + FormatPlanTime(plan.LastStudiedAt),
                FontSize = 11.5, Foreground = Muted
            });
            row.Children.Add(info);

            return new Border
            {
                Child = row,
                BorderBrush = divider ? Frozen(Color.FromRgb(239, 236, 245)) : Brushes.Transparent,
                BorderThickness = new Thickness(0, 0, 0, divider ? 1 : 0)
            };
        }

        static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return Math.Max(1, (int)Math.Round(bytes / 1024.0)) + " KB";
            return (bytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        static string FormatPlanTime(long unixSec)
        {
            if (unixSec <= 0) return "未开始";
            var dt = DateTimeOffset.FromUnixTimeSeconds(unixSec).LocalDateTime;
            var span = DateTime.Now - dt;
            if (span.TotalMinutes < 2) return "刚刚";
            if (span.TotalHours < 24) return Math.Max(1, (int)span.TotalHours) + " 小时前";
            if (span.TotalDays < 7) return Math.Max(1, (int)span.TotalDays) + " 天前";
            return dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        /* ==================== 5. Keyboard Shortcuts ==================== */
        bool HandleStudyKey(KeyEventArgs e)
        {
            if (!StudyOpen) return false;
            if (e.Key == Key.Escape)
            {
                if (StudySessionOpen || StudyVocabOpen || StudySummaryOpen || StudyBooksOpen) ExitStudyToDashboard();
                else CloseStudy();
                e.Handled = true;
                return true;
            }
            if (!StudySessionOpen || activeCard == null) return false;

            if (Keyboard.FocusedElement is TextBox)
            {
                if (e.Key == Key.R && (Keyboard.Modifiers & ModifierKeys.Control) != 0)
                {
                    SpeakStudyEntry(activeCard.Entry);
                    e.Handled = true;
                    return true;
                }
                return false;
            }

            if (e.Key == Key.Z && (Keyboard.Modifiers == ModifierKeys.None || Keyboard.Modifiers == ModifierKeys.Control))
            {
                UndoLastGrade();
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.R)
            {
                SpeakStudyEntry(activeCard.Entry);
                e.Handled = true;
                return true;
            }
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.None)
            {
                ToggleActiveCardStar();
                e.Handled = true;
                return true;
            }

            if (studyMode == StudyModeKind.Quiz && !studyRevealed)
            {
                if (e.Key == Key.D1 || e.Key == Key.NumPad1) { PickQuizOption(0); e.Handled = true; return true; }
                if (e.Key == Key.D2 || e.Key == Key.NumPad2) { PickQuizOption(1); e.Handled = true; return true; }
                if (e.Key == Key.D3 || e.Key == Key.NumPad3) { PickQuizOption(2); e.Handled = true; return true; }
                if (e.Key == Key.D4 || e.Key == Key.NumPad4) { PickQuizOption(3); e.Handled = true; return true; }
                return false;
            }

            if (!studyRevealed && studyMode == StudyModeKind.Flashcard)
            {
                if (e.Key == Key.D1 || e.Key == Key.NumPad1) { RevealStudyCard(1); e.Handled = true; return true; }
                if (e.Key == Key.D2 || e.Key == Key.NumPad2) { RevealStudyCard(2); e.Handled = true; return true; }
                if (e.Key == Key.D3 || e.Key == Key.NumPad3 || e.Key == Key.Space || e.Key == Key.Enter)
                {
                    RevealStudyCard(3); e.Handled = true; return true;
                }
            }
            else if (studyRevealed)
            {
                if (e.Key == Key.D1 || e.Key == Key.NumPad1) { GradeStudyCard(1); e.Handled = true; return true; }
                if (e.Key == Key.D2 || e.Key == Key.NumPad2) { GradeStudyCard(2); e.Handled = true; return true; }
                if (e.Key == Key.D3 || e.Key == Key.NumPad3 || e.Key == Key.Space || e.Key == Key.Enter)
                {
                    GradeStudyCard(3); e.Handled = true; return true;
                }
                if (e.Key == Key.D4 || e.Key == Key.NumPad4) { GradeStudyCard(4); e.Handled = true; return true; }
            }
            return false;
        }
    }
}
