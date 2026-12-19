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
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
            internal VocabEntry PreviousStar, PreviousPlan;
            internal StudyStats PreviousActivity;
            internal long PreviousPlanTime;
            internal string PlanId;
            internal bool Extra;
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
        string studyPage = "StudyDashboard";
        Grid fadingStudyPage;
        bool studyDetailsOpen, studyDetailsChosen, studyChartsPaired, studyRecordsQueued;
        bool studyRecordsReady;
        bool changingStudyCard;
        int studyCardMotion;
        ReaderScroll studyCardScroll;

        // Quiz state for current card
        string[] quizChoices;
        int quizCorrectIndex = -1;
        readonly List<Button> quizOptionButtons = new List<Button>();

        // Vocab book state
        string vocabFilter = "all";
        int vocabSortMode; // 0=Recent, 1=RetentionAsc, 2=Alpha
        string expandedVocabKey;
        CancellationTokenSource studyAiOp;
        MorphIndex studyMorphIndex;
        bool studyMorphChecked;
        MorphLesson studyLocalMorph;
        readonly Dictionary<string, MorphLesson> studyGeneratedMorphs = new Dictionary<string, MorphLesson>(StringComparer.Ordinal);
        CancellationTokenSource studyMorphOp;
        bool studyShowAiMorph;
        TranslationBubble studyAtlas;
        MorphPart studyPinnedPart;
        int studyFamilyVersion;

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
        static readonly Brush StudyHighlightBg = Frozen(Color.FromRgb(220, 236, 228));
        static readonly Brush StudySoftRowBg = Frozen(Color.FromRgb(246, 250, 247));

        bool StudyOpen { get { return view != null && Part<Grid>("StudyPanel").Visibility == Visibility.Visible; } }
        bool StudySessionOpen { get { return StudyOpen && studyPage == "StudySession"; } }
        bool StudyVocabOpen { get { return StudyOpen && studyPage == "StudyVocab"; } }
        bool StudySummaryOpen { get { return StudyOpen && studyPage == "StudySummary"; } }
        bool StudyBooksOpen { get { return StudyOpen && studyPage == "StudyBooks"; } }

        void WireStudy()
        {
            WirePractice();
            InitializeVocabViewport();
            Part<Grid>("StudyVocab").SizeChanged+=delegate {FitVocabForms();};
            StudyStats initStats;
            try { initStats = VocabStore.Local.GetStats(); }
            catch (StudyStorageException ex) { initStats = new StudyStats(); status.Text = ex.Message; }
            studyAutoSpeak = initStats.AutoSpeakEnabled;
            studyAutoAiEnrich = initStats.AutoAiEnrichEnabled;
            UpdateAutoSpeakIcon();
            UpdateAutoAiButton();

            Click("OpenStudy", OpenStudy);
            Click("OpenWordbooks", () => OpenWordbooks(false));
            Click("SwitchPlanBtn", () => OpenWordbooks(WordbookStore.Local.ListSavedPlans().Length > 0));
            Click("OpenVocabBook", OpenVocabBook);
            Click("StudyGoalBtn", CycleDailyGoal);
            Click("StudyDetailsToggle", ToggleStudyDetails);

            Click("StartStudyCards", () => StartStudySession(StudyModeKind.Flashcard, false));
            Click("StartStudyQuiz", () => StartStudySession(StudyModeKind.Quiz, false));
            Click("StartStudySpell", () => StartStudySession(StudyModeKind.Spelling, false));
            Click("StartStudyReviewAll", () => StartStudySession(StudyModeKind.Flashcard, true));

            Click("ExitStudySession", ExitStudyToDashboard);
            Click("StudyUndoBtn", UndoLastGrade);
            Click("StudyAutoSpeakBtn", ToggleAutoSpeak);
            Click("StudyAutoAiBtn", ToggleAutoAiEnrich);
            Click("StudyCardStarBtn", ToggleActiveCardStar);
            Click("SummaryContinue", ContinueStudy);
            Click("SummaryBack", ExitStudyToDashboard);
            Click("BackFromVocab", ExitStudyToDashboard);
            Click("BackFromBooks", ExitStudyToDashboard);
            Click("RefreshWordbooks", () => LoadWordbookCatalogAsync(true));
            Click("CreateWordbookPlan", CreatePlanFromSelection);
            WireSwitch(Part<CheckBox>("WordbookShuffleCheck"));
            Click("UseVocabOnlyPlan", () => {
                if (TryChangeWordbookPlan(() => WordbookStore.Local.ActivatePlan(null))) RefreshSavedPlansList();
            });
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
            Click("StudyMorphAiBtn", ToggleStudyMorph);
            Click("StudyAtlasBtn", OpenStudyAtlas);

            Click("StudyRevealBtn", () => RevealStudyCard(false));
            Click("StudyRateAgain", () => GradeStudyCard(1));
            Click("StudyRateHard", () => GradeStudyCard(2));
            Click("StudyRateGood", () => GradeStudyCard(3));
            Click("StudyRateEasy", () => GradeStudyCard(4));

            Part<RadioButton>("FilterAll").Checked += delegate { vocabFilter = "all"; RefreshVocabList(); };
            Part<RadioButton>("FilterDue").Checked += delegate { vocabFilter = "due"; RefreshVocabList(); };
            Part<RadioButton>("FilterNew").Checked += delegate { vocabFilter = "new"; RefreshVocabList(); };
            Part<RadioButton>("FilterMastered").Checked += delegate { vocabFilter = "mastered"; RefreshVocabList(); };

            WireSearch("VocabSearch",delegate {
                vocabSearchDelay.Stop();
                if(StudyVocabOpen)vocabSearchDelay.Start();
            });
            vocabSearchDelay.Tick+=delegate {
                vocabSearchDelay.Stop();
                if(StudyVocabOpen)RefreshVocabList();
            };

            var spellInput = Part<TextBox>("StudySpellInput");
            spellInput.PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (changingStudyCard || e.IsRepeat && e.Key == Key.Enter) { e.Handled = true; return; }
                if (e.Key == Key.Right && Keyboard.Modifiers == ModifierKeys.None && !studyRevealed &&
                    spellInput.SelectionLength == 0 && spellInput.CaretIndex == spellInput.Text.Length)
                {
                    e.Handled = true;
                    HintNextSpellingLetter();
                }
                else if (e.Key == Key.Enter)
                {
                    e.Handled = true;
                    CheckSpellingInput();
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

            foreach (var name in new[] { "StudyDashScroll", "WordbookCatalogScroll", "SavedPlansScroll", "VocabFormScroll", "PracticeScroll" })
                new ReaderScroll(Part<ScrollViewer>(name));
            Part<Grid>("StudyOverview").SizeChanged += delegate(object sender, SizeChangedEventArgs e) {
                if(!e.WidthChanged)return;
                FitStudyOverview(e.NewSize.Width);
            };
            Part<ScrollViewer>("StudyDashScroll").SizeChanged+=delegate { FitStudyDashboard(); };
            // Boot can arrange this page off-screen. Showing it at the same
            // size will not raise SizeChanged again.
            Part<ScrollViewer>("StudyDashScroll").IsVisibleChanged+=delegate { QueueStudyRecords(); };
            Part<Border>("PausedLesson").IsVisibleChanged+=delegate { FitStudyDashboard(); };
            Part<StackPanel>("StudyDashBody").SizeChanged+=delegate { QueueStudyRecords(); };
            studyCardScroll = new ReaderScroll(Part<ScrollViewer>("StudyCardScroll"));
            Part<ScrollViewer>("StudyCardScroll").SizeChanged += delegate { FitStudyCard(); };
            // Crossing monitors can change the pixel grid without changing the DIP viewport.
            DpiChanged+=delegate {
                if(StudySessionOpen) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(delegate{if(!quitting && StudySessionOpen)FitStudyCard();}));
            };

            VocabStore.Local.Changed += OnVocabChanged;
            WordbookStore.Local.Changed += OnVocabChanged;
            UpdateStudyBadge();
        }

        void OnVocabChanged()
        {
            if (Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(new Action(delegate {
                if (view == null || quitting) return;
                vocabSnapshot=null;
                UpdateStudyBadge();
                if (!StudyOpen) return;
                if (studyPage == "StudyDashboard") RefreshStudyDashboard();
                else if (StudyVocabOpen) RefreshVocabList();
                else if (StudyBooksOpen) { RenderWordbookCatalog(); RefreshSavedPlansList(); }
            }));
        }

        void UpdateStudyBadge()
        {
            try { RefreshStudyBadge(); }
            catch (StudyStorageException ex) { status.Text=ex.Message; }
        }

        void RefreshStudyBadge()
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
            SetStudyBadge(pending);
        }
        void SetStudyBadge(int pending)
        {
            bool expandedSidebar = !Equals(Part<Border>("Sidebar").Tag,"compact");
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
            btn.Foreground = studyAutoAiEnrich ? CardAccent : CardMuted;
            btn.Background = studyAutoAiEnrich ? RhineActive?NightPanel:StudyHighlightBg : Brushes.Transparent;
            btn.Content = studyAutoAiEnrich ? "✦ AI详释" : "AI详释";
            btn.ToolTip = studyAutoAiEnrich
                ? "翻开卡片时自动由 AI 补充完整释义与例句并本地缓存（点击关闭）"
                : "自动 AI 详释已关闭（仍可手动点击按钮生成）";
        }

        void ToggleActiveCardStar()
        {
            if (activeCard == null) return;
            VocabStore.Local.ToggleFromEntry(activeCard.Entry);
            UpdateStudyStar(true);
            UiSound.Cue(this,activeCard.IsStarred?"pin":"unpin");
        }

        void UpdateStudyStar(bool animate = false)
        {
            if (activeCard == null || view == null) return;
            bool starred = VocabStore.Local.Contains(activeCard.Entry.Word);
            activeCard.IsStarred = starred;
            var btn = Part<Button>("StudyCardStarBtn");
            var glyph = Part<System.Windows.Shapes.Path>("StudyStarGlyph");
            var fill = starred ? Color.FromRgb(194, 222, 211) : Colors.Transparent;
            var stroke = starred ? Color.FromRgb(40, 95, 80) : Color.FromRgb(80, 99, 92);
            if(RhineActive){
                fill=starred?NightOrange.Color:Colors.Transparent;
                stroke=starred?NightOrange.Color:NightInk.Color;
            }
            var previous = (SolidColorBrush)glyph.Fill;
            var brush = new SolidColorBrush(fill);
            glyph.Fill = brush;
            glyph.Stroke = Frozen(stroke);
            btn.Background = starred && !RhineActive ? StudyHighlightBg : Brushes.Transparent;
            if (animate && WorkspaceMotion)
            {
                brush.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(previous.Color, fill, TimeSpan.FromMilliseconds(185)));
                var scale = new ScaleTransform(1,1);
                glyph.RenderTransform = scale;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty, Transition(.83,1,210));
                scale.BeginAnimation(ScaleTransform.ScaleYProperty, Transition(.83,1,210));
            }
            btn.ToolTip = starred ? "取消收藏 (S)" : "收藏到生词本 (S)";
            AutomationProperties.SetName(btn, starred ? "取消收藏" : "收藏到生词本");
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
            btn.Foreground = studyAutoSpeak ? CardAccent : CardMuted;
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
            // LaunchQueue starts the morphology index when a lesson actually needs it.
        }

        void TryLoadCachedMorphIndex()
        {
            if (studyMorphChecked) return;
            studyMorphChecked = true;
            if (!File.Exists(MorphIndex.Cache)) return;
            LoadStudyMorphIndex();
        }

        async void LoadStudyMorphIndex()
        {
            try
            {
                studyMorphIndex = await MorphIndex.Open();
                if (StudySessionOpen && studyRevealed && activeCard != null && !changingStudyCard && !ExtraPractice)
                {
                    studyLocalMorph = AnalyzeStudyMorph(activeCard.Entry.Word);
                    RenderStudyMorph(true);
                }
            }
            catch (Exception) { }
        }

        void CloseStudy()
        {
            if (!StudyOpen) return;
            PauseLesson();
            var layer=Part<Grid>("PracticeLayer");
            if(layer.IsVisible && layer.IsHitTestVisible)TogglePracticeOptions();
            CancelStudyAi();
            CloseStudyMorph();
            var wop = wordbookOp;
            wordbookOp = null;
            if (wop != null) { wop.Cancel(); wop.Dispose(); }
            speech.StopFor(Part<Grid>("StudyPanel"));
            activeCard = null;
            journey=null;retryWords=new StudySessionCard[0];studyQueue.Clear();studyCompleted.Clear();
            studyUndo.Clear();
            vocabSearchDelay.Stop();
            vocabSnapshot=null;
            vocabViewport.ItemsSource=null;
            Part<StackPanel>("SavedPlansList").Children.Clear();
            Part<StackPanel>("WordbookCatalogList").Children.Clear();
            Part<Grid>("StudyPanel").Visibility = Visibility.Collapsed;
            ShowStudySubpage("StudyDashboard", 0);
            UpdateWorkspace();
        }

        bool StudyFocusLayout { get { return StudySessionOpen || StudySummaryOpen; } }

        void ShowStudySubpage(string activeName, double slideX)
        {
            bool wasFocused = studyPage == "StudySession" || studyPage == "StudySummary";
            bool switching = studyPage != activeName;
            bool animate = switching && slideX != 0 && StudyOpen && WorkspaceMotion;
            var previous = Part<Grid>(studyPage);
            var inset=RhineActive?Part<Grid>("Workspace").Margin:new Thickness();
            bool shiftExposure=RhineActive && (studyPage=="StudySession" || activeName=="StudySession");
            var next = Part<Grid>(activeName);
            if (fadingStudyPage != null)
            {
                HideStudyPage(fadingStudyPage);
                fadingStudyPage = null;
            }
            if (switching)
            {
                changingStudyCard = false;
                studyCardMotion++;
                studyPage = activeName;
                if(RhineActive) SetRhineImmersion();
            }
            Panel.SetZIndex(next, 1);
            next.Visibility = Visibility.Visible;
            next.IsHitTestVisible = true;
            KeyboardNavigation.SetTabNavigation(next, KeyboardNavigationMode.Continue);
            if (animate)
            {
                fadingStudyPage = previous;
                Panel.SetZIndex(previous, 0);
                previous.IsHitTestVisible = false;
                KeyboardNavigation.SetTabNavigation(previous, KeyboardNavigationMode.None);
                var previousOffset = previous.RenderTransform as TranslateTransform;
                MoveStudyVisual(previous, previousOffset == null ? 0 : previousOffset.X, -slideX / 2, 0, previous.Opacity, 0, shiftExposure?105:135, delegate {
                    if (fadingStudyPage != previous) return;
                    HideStudyPage(previous);
                    fadingStudyPage = null;
                });
                // Let the bright dashboard clear before exposing the night card (and vice versa).
                MoveStudyVisual(next, shiftExposure?0:slideX, 0, 0, 0, 1, shiftExposure?198:255, delay: shiftExposure?105:40);
            }
            else if (switching)
                HideStudyPage(previous);

            if (wasFocused != StudyFocusLayout)
            {
                var header=Part<Border>("DesktopHeader");
                var sidebar=Part<Border>("Sidebar");
                if(animate)
                {
                    // The outgoing page keeps its old bounds while the workspace changes size.
                    double x=sidebar.Width*sidebar.LayoutTransform.Value.M11;
                    double caption=34*((FrameworkElement)Part<Button>("HideDesktop").Parent).LayoutTransform.Value.M11;
                    double y=header.ActualHeight*header.LayoutTransform.Value.M11-caption;
                    if(StudyFocusLayout) previous.Margin=new Thickness(x,y,0,0);
                    else
                    {
                        header.Visibility=Visibility.Visible;
                        header.Measure(new Size(ActualWidth,double.PositiveInfinity));
                        previous.Margin=new Thickness(RhineActive?-RhineRailWidth(ActualWidth):-(ActualWidth<715?66:164)*sidebar.LayoutTransform.Value.M11,
                            caption-header.DesiredSize.Height,0,0);
                    }
                    if(RhineActive){
                        var changed=Part<Grid>("Workspace").Margin;
                        var m=previous.Margin;
                        previous.Margin=new Thickness(m.Left+inset.Left-changed.Left,m.Top+inset.Top-changed.Top,
                            m.Right+inset.Right-changed.Right,m.Bottom+inset.Bottom-changed.Bottom);
                    }
                    var offset=previous.Margin;
                    previous.Margin=new Thickness(offset.Left/workspaceScale,offset.Top/workspaceScale,
                        offset.Right/workspaceScale,offset.Bottom/workspaceScale);
                }
                header.Visibility=StudyFocusLayout?Visibility.Collapsed:Visibility.Visible;
                FitStudySidebar(ActualWidth,false);
                if(!StudyFocusLayout && animate)
                {
                    MoveStudyVisual(header,0,0,-3,0,1,165);
                    MoveStudyVisual(sidebar,-4,0,0,0,1,165);
                }
            }
            if (StudyOpen && switching) next.Focus();
        }

        static void HideStudyPage(Grid page)
        {
            page.Visibility = Visibility.Collapsed;
            page.Margin=new Thickness();
            page.BeginAnimation(OpacityProperty, null);
            page.Opacity = 1;
            page.RenderTransform = Transform.Identity;
        }

        static void MoveStudyVisual(FrameworkElement element, double fromX, double toX, double fromY,
                                    double fromOpacity, double toOpacity, int duration, Action complete = null, int delay = 0)
        {
            if (!WorkspaceMotion)
            {
                element.BeginAnimation(OpacityProperty, null);
                element.Opacity = toOpacity;
                element.RenderTransform = Transform.Identity;
                if (complete != null) complete();
                return;
            }
            // WPF may render a layout pass before the first clock tick.
            // Start at the old pose and settle the base values only after the clock ends.
            var offset = new TranslateTransform(fromX,fromY);
            element.RenderTransform = offset;
            element.Opacity = fromOpacity;
            var fade = Transition(fromOpacity, toOpacity, duration);
            if(toOpacity<fromOpacity)fade.EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseInOut};
            var shift = Transition(fromX, toX, duration);
            var lift = Transition(fromY, 0, duration);
            fade.FillBehavior=shift.FillBehavior=lift.FillBehavior=FillBehavior.HoldEnd;
            if (delay > 0)
                fade.BeginTime = shift.BeginTime = lift.BeginTime = TimeSpan.FromMilliseconds(delay);
            fade.Completed += delegate {
                if(!ReferenceEquals(element.RenderTransform,offset))return;
                element.Opacity = toOpacity;
                element.BeginAnimation(OpacityProperty,null);
                element.RenderTransform=toX==0?Transform.Identity:new TranslateTransform(toX,0);
                if (complete != null) complete();
            };
            offset.BeginAnimation(TranslateTransform.XProperty, shift);
            if (fromY != 0) offset.BeginAnimation(TranslateTransform.YProperty, lift);
            element.BeginAnimation(OpacityProperty, fade);
        }

        void FitStudyDashboard()
        {
            var scroll=Part<ScrollViewer>("StudyDashScroll");
            // Use the outer viewport. Opening the charts can add a scrollbar.
            double width=scroll.ActualWidth, height=scroll.ActualHeight;
            bool paired=width>=790;
            // Reserve the resume strip before spending spare height on padding.
            double free=height-(Part<Border>("PausedLesson").Visibility==Visibility.Visible?64:0);
            double room=Math.Max(0,Math.Min(1,Math.Min((width-780)/350,(free-630)/148)));
            // Only tighten the three section gaps when a full chart row is
            // within reach. Leave the normal rhythm alone on short windows.
            double trim=paired?Math.Round(Math.Max(0,Math.Min(14,Math.Min((free-570)/3,(704-free)/4)))):0;
            Part<DockPanel>("StudyHeading").Margin=new Thickness(0,0,0,22-trim);
            Part<WrapPanel>("StudyPracticeHeading").Margin=new Thickness(0,20-trim,0,9);
            Part<Border>("StudyRecordHeading").Margin=new Thickness(0,19-trim,0,0);
            double pad=Math.Round(12*room);
            Part<ContentControl>("StudyTodayCard").Padding=new Thickness(20+pad,17+pad*.5,20+pad,17+pad*.5);
            Part<WrapPanel>("StudyDailyCount").LayoutTransform=DesktopZoom(1+.38*room);
            Part<Border>("StudyPlanInset").MinHeight=154+Math.Round(37*room);
            Part<UniformGrid>("StudyModes").MinHeight=Math.Round(86*room);
            if(studyChartsPaired!=paired){
                studyChartsPaired=paired;
                var forecast=Part<Border>("StudyForecastCard");
                var memory=Part<Border>("StudyMemoryCard");
                Grid.SetColumnSpan(forecast,paired?1:2);
                Grid.SetColumnSpan(memory,paired?1:2);
                Grid.SetColumn(memory,paired?1:0);
                Grid.SetRow(memory,paired?0:1);
                forecast.Margin=paired?new Thickness(0,0,7,0):new Thickness(0,3,0,8);
                memory.Margin=paired?new Thickness(7,0,0,0):new Thickness();
                Part<UniformGrid>("StudyForecastBars").Height=paired?137:76;
                foreach(StackPanel day in Part<UniformGrid>("StudyForecastBars").Children)
                    SizeForecastBar((Border)day.Children[1]);
            }
            QueueStudyRecords();
        }

        void QueueStudyRecords()
        {
            if(studyRecordsQueued || studyDetailsChosen || !Part<ScrollViewer>("StudyDashScroll").IsVisible)return;
            studyRecordsQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(FitStudyRecords));
        }

        void FitStudyRecords()
        {
            studyRecordsQueued=false;
            var scroll=Part<ScrollViewer>("StudyDashScroll");
            if(studyDetailsChosen || !scroll.IsVisible || studyPage!="StudyDashboard")return;
            // Leave the current lesson, weak-word shortcuts and the user's
            // manual disclosure choice intact as the available height changes.
            var body=Part<StackPanel>("StudyDashBody");
            var frame=Part<Border>("StudyDetailsFrame");
            double used=body.ActualHeight-(frame.Visibility==Visibility.Visible?frame.ActualHeight:0);
            if(used<=0)return;
            double remaining=scroll.ActualHeight-used-body.Margin.Top-body.Margin.Bottom;
            bool open=studyChartsPaired && remaining>=202;
            if(open!=studyDetailsOpen)ShowStudyDetails(open,false);
        }

        void FitStudyOverview(double width)
        {
            bool narrow=width<405;
            Part<Button>("PracticeToggle").Padding=width<490 && !narrow?new Thickness(6,5,6,5):new Thickness(10,6,10,6);
            Part<TextBlock>("PracticeLabel").Visibility=width<490 && !narrow?Visibility.Collapsed:Visibility.Visible;
            var plan=Part<Border>("StudyPlanInset");
            var daily=Part<Grid>("StudyDaily");
            Grid.SetColumnSpan(daily,narrow?2:1);
            // Keep the actions next to the count on a desk, beneath it in
            // compact windows. Reuse the controls so focus and progress survive.
            bool split=width>=888;
            var actions=Part<WrapPanel>("StudyDailyActions");
            Grid.SetColumn(actions,split?1:0);
            Grid.SetRow(actions,split?0:1);
            actions.Orientation=split?Orientation.Vertical:Orientation.Horizontal;
            actions.Margin=split?new Thickness(10,0,Math.Round(width*.024),0):new Thickness();
            double actionWidth=split?Math.Round(Math.Min(165,width*.14)):double.NaN;
            var start=Part<Button>("StartStudyCards");
            start.Width=Part<Button>("PracticeToggle").Width=actionWidth;
            start.Margin=split?new Thickness(0,0,0,9):new Thickness(0,0,7,0);
            Part<TextBlock>("StudyQueueText").Margin=new Thickness(1,0,0,split?0:12);
            Part<TextBlock>("StudyQueueText").FontSize=split?14:12;
            Part<TextBlock>("StudyActivePlanTitle").FontSize=split?17:14;
            Part<Grid>("StudyBookTrack").Width=split?Math.Round(width*.195):124;
            Grid.SetColumn(plan,narrow?0:1);
            Grid.SetRow(plan,narrow?1:0);
            Grid.SetColumnSpan(plan,narrow?2:1);
            plan.Margin=new Thickness(0,narrow?14:0,0,0);
            var modes=Part<UniformGrid>("StudyModes");
            modes.Columns=narrow?1:3;
            for(int i=0;i<modes.Children.Count;i++)
            {
                var button=(Button)modes.Children[i];
                button.Margin=narrow?new Thickness(0,0,0,7):new Thickness(i==0?0:i==1?3:7,0,i==2?0:i==1?3:7,0);
                var row=(Grid)button.Content;
                row.LayoutTransform=DesktopZoom(split?1.13:1);
                row.Children[2].Visibility=narrow || width>500 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        void FitStudyCard()
        {
            var scroll = Part<ScrollViewer>("StudyCardScroll");
            double height = scroll.ActualHeight;
            if (scroll.ActualWidth <= 0 || height <= 0) return;
            var body=(Grid)scroll.Parent;
            bool shortCard=body.ActualHeight<365;
            bool quizPrompt=!studyRevealed && studyMode==StudyModeKind.Quiz;
            bool answering=quizPrompt || (shortCard && !studyRevealed && studyMode==StudyModeKind.Spelling);
            // Reclaim the footer only while there are no actions in it. Size the
            // typography against the outer body so revealing never resizes a word.
            Grid.SetRowSpan(scroll,answering?2:1);
            double footerHeight=shortCard?62:74;
            body.RowDefinitions[1].Height=new GridLength(footerHeight);
            Part<Grid>("StudyCardFooter").Margin=shortCard?new Thickness(12,4,12,6):new Thickness(18,8,18,14);
            height=Math.Max(1,body.ActualHeight-footerHeight);
            bool compact=scroll.ActualWidth<500;
            var modeLabel=Part<TextBlock>("StudyTrainingName");
            modeLabel.Visibility=(compact && (!ExtraPractice || scroll.ActualWidth<405)) || String.IsNullOrEmpty(modeLabel.Text)?Visibility.Collapsed:Visibility.Visible;
            Part<Grid>("StudyProgressTrack").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            Part<TextBlock>("StudyProgressText").MaxWidth=compact?65:160;
            Part<Border>("StudyProgressPill").Margin=scroll.ActualWidth<405 ? new Thickness(0,0,57,0) : new Thickness();
            double room = Math.Min(scroll.ActualWidth / 16, height / 19);
            double space=Math.Max(0,Math.Min(1,Math.Min((scroll.ActualWidth-824)/484,(height-480)/244)));
            var card = Part<StackPanel>("StudyCardRoot");
            // Fractional DPI can round the arranged width past MaxWidth. WPF then
            // clips BOTH axes to the stack, cutting off the translated prompt and
            // dial. Keep the reading width with gutters; only the viewport clips.
            double limit=654+Math.Round((studyMode==StudyModeKind.Quiz?242:158)*space);
            double viewport=scroll.ActualWidth-22; // StudyScroll presenter has 11 per side
            double side=Math.Max(10,(viewport-limit)/2);
            double width=Math.Max(100,viewport-2*side);
            Part<StackPanel>("StudySpellHeader").LayoutTransform=DesktopZoom(1+.23*space);
            double wordSize = Math.Max(31, Math.Min(studyMode == StudyModeKind.Quiz ? 45+7*space : 54+9*space, 22 + room));
            var word=Part<TextBlock>("StudyHeroWord");
            double usable=Math.Max(100,width-(RhineActive?18:72));
            if(word.Text.Length>6){
                var font=new Typeface(word.FontFamily,word.FontStyle,word.FontWeight,word.FontStretch);
                var measure=new FormattedText(word.Text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                    font,wordSize,word.Foreground,VisualTreeHelper.GetDpi(word).PixelsPerDip);
                if(measure.Width>usable-4)wordSize=Math.Max(23,Math.Floor(wordSize*(usable-4)/measure.Width));
            }
            word.FontSize=wordSize;
            var ipa=Part<TextBlock>("StudyHeroIpa");
            ipa.FontSize=15+2*space;
            ipa.MaxWidth=Math.Max(60,usable-(studyInstrument!=null?68:34));
            ipa.TextWrapping=TextWrapping.Wrap;
            ipa.TextAlignment=TextAlignment.Center;
            Part<Border>("StudyMeaningFrame").MinHeight = studyMode == StudyModeKind.Flashcard ? Math.Min(84, Math.Max(12,(height-240)*.44)) : 0;
            var contextBox=Part<Border>("StudyContextBox");
            contextBox.MinHeight=shortCard?38:Math.Round(Math.Max(62,Math.Min(90,(height-150)*.32)));
            contextBox.Padding=shortCard?new Thickness(11,6,8,6):new Thickness(18,8,16,11);
            var sentence=Part<TextBlock>("StudyContextText");
            sentence.FontSize=shortCard?14.5:16.5+2*space;
            sentence.LineHeight=shortCard?21:25+4*space;
            Grid.SetRow(sentence,shortCard?0:1);
            Grid.SetColumnSpan(sentence,shortCard?1:2);
            Part<TextBlock>("StudyContextLabel").Visibility=shortCard?Visibility.Collapsed:Visibility.Visible;
            var generate=Part<Button>("StudyGenExample");
            generate.ContentTemplate=shortCard?(DataTemplate)generate.FindResource("ExampleActionIcon"):null;
            if(studyInstrument!=null)FitRhineCard(shortCard,scroll.ActualWidth);
            else sentence.Margin=new Thickness();
            FitDefinitionButton(shortCard);
            Part<TextBlock>("StudyQuizTitle").Visibility=shortCard?Visibility.Collapsed:Visibility.Visible;
            // Anchor the word above center in both flashcard states. Extra content
            // grows downward, so revealing a meaning doesn't pull the whole card up.
            double top = Math.Max(4, Math.Min(24, (height - 275) * .075));
            if (studyMode == StudyModeKind.Flashcard)
                top = Math.Min(175, 5 + Math.Max(0, height - 365) * .32);
            if (studyMode == StudyModeKind.Quiz) top=shortCard?4:10+space*44;
            double bottom=studyInstrument!=null && shortCard ? 4 : 12;
            if(quizPrompt && !shortCard)bottom=30+space*44;
            var margin = new Thickness(side, Math.Round(top), side, bottom);
            var options = Part<Grid>("StudyQuizOptions");
            int columns=scroll.ActualWidth<330?1:2;
            // Only the row containing a wrapped choice needs extra height.
            for(int i=0;i<options.Children.Count;i++){
                var option=(Button)options.Children[i];
                Grid.SetRow(option,i/columns);
                Grid.SetColumn(option,i%columns);
                Grid.SetColumnSpan(option,columns==1?2:1);
                option.MinHeight=shortCard?38:48+16*space;
                option.Padding=shortCard?new Thickness(7,4,7,4):new Thickness(12+4*space,8+3*space,12+4*space,8+3*space);
                option.Margin=new Thickness(4,0,4,shortCard?5:8);
                var content=(DockPanel)option.Content;
                ((TextBlock)content.Children[1]).FontSize=14+2*space;
                var badge=(Border)content.Children[0];
                badge.Margin=new Thickness(0,0,shortCard?6:11,0);
            }
            if (card.Margin != margin) card.Margin = margin;
            // Let the scroll presenter center the entire measured question. A render
            // offset cannot extend the scroll range when new options wrap.
            card.VerticalAlignment=quizPrompt?VerticalAlignment.Center:VerticalAlignment.Top;
            if(quizPrompt){
                PlacePrompt(Part<StackPanel>("StudyFlashHeader"),0);
                PlacePrompt(Part<Border>("StudyContextFrame"),0);
                PlacePrompt(Part<StackPanel>("StudyQuizArea"),0);
                return;
            }
            if(!studyRevealed || studyMode==StudyModeKind.Spelling)
            {
                var hero=Part<StackPanel>("StudyFlashHeader");
                var example=Part<Border>("StudyContextFrame");
                var spell=Part<StackPanel>("StudySpellHeader");
                var available=new Size(width,double.PositiveInfinity);
                var prompt=studyMode==StudyModeKind.Spelling?spell:hero;
                if(studyScope!=null){
                    // Text inlines may have changed on the same tick as the preceding card.
                    prompt.InvalidateMeasure();
                    example.InvalidateMeasure();
                }
                prompt.Measure(available);
                example.Measure(available);
                bool hasText=example.Visibility==Visibility.Visible;
                double reserved=Part<Border>("StudyMeaningFrame").MinHeight;
                double gap=hasText?Math.Min(18,reserved):0;
                double group=prompt.DesiredSize.Height+gap+(hasText?example.DesiredSize.Height:0);
                double start=Math.Max(top, Math.Round((height-group)*(hasText?.47:.43)));
                if(studyInstrument!=null)FitRhineScope(scroll.ActualWidth,height,prompt.DesiredSize.Height,
                    hasText?example.DesiredSize.Height:0,ref start,ref gap);
                if(studyMode==StudyModeKind.Spelling){
                    // Reserve real scroll extent for the centered prompt, including on short screens.
                    card.Margin=new Thickness(side,start,side,12);
                    PlacePrompt(prompt,0);
                    PlacePrompt(example,0);
                    return;
                }
                double y=Math.Round(start-top);
                double contextY=hasText ? Math.Round(y+gap-reserved) : 0;
                PlacePrompt(prompt,y);
                // Leave the reticle at its measured origin when the word lifts on reveal.
                if(studyScope!=null){
                    PlacePrompt(studyScope,y+studyAxisShift);
                    RefreshStudyFlow();
                }
                PlacePrompt(example,contextY);
            }
        }

        void PlacePrompt(FrameworkElement element,double y)
        {
            // Align resting positions, leaving the intermediate animated values continuous.
            if(y!=0){
                double pixels=VisualTreeHelper.GetDpi(element).DpiScaleY*Math.Max(1,workspaceScale);
                y=Math.Round(y*pixels)/pixels;
            }
            element.RenderTransform=y==0 ? Transform.Identity : new TranslateTransform(0,y);
        }

        static bool SettlePrompt(FrameworkElement element,int delay)
        {
            var position=element.RenderTransform as TranslateTransform;
            if(position==null || position.Y==0)return false;
            if(delay<=0 || !WorkspaceMotion){
                MoveStudyVisual(element,0,0,position.Y,1,1,225);
                return true;
            }
            // Ease out of the stationary dial and clear the definition before
            // it becomes readable. Word and example share exactly the same curve.
            var lift=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.HoldEnd};
            lift.KeyFrames.Add(new LinearDoubleKeyFrame(position.Y,TimeSpan.FromMilliseconds(delay*.5)));
            lift.KeyFrames.Add(new SplineDoubleKeyFrame(0,TimeSpan.FromMilliseconds(delay*.5+235),
                new KeySpline(.20,.15,.28,1)));
            lift.Completed+=delegate{
                if(ReferenceEquals(element.RenderTransform,position))element.RenderTransform=Transform.Identity;
            };
            position.BeginAnimation(TranslateTransform.YProperty,lift);
            return true;
        }

        void ExitStudyToDashboard()
        {
            PauseLesson();
            CancelStudyAi();
            CloseStudyMorph();
            speech.StopFor(Part<Grid>("StudyPanel"));
            activeCard = null;
            journey=null;retryWords=new StudySessionCard[0];studyQueue.Clear();studyCompleted.Clear();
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

            Part<TextBlock>("StudyActivePlanTitle").Text = plan == null ? "生词本" : plan.Name;
            Part<TextBlock>("StudyActivePlanTitle").ToolTip = plan == null ? null : plan.Name;
            var planProgress = Part<TextBlock>("StudyActivePlanProgress");
            planProgress.Visibility = plan == null ? Visibility.Collapsed : Visibility.Visible;
            double bookRatio=0;
            if (plan != null)
            {
                int learned = plan.LearnedCount();
                bookRatio=(double)learned/Math.Max(1,plan.TotalCount);
                if(rhinePlan==null)SetStudyProgress(Part<Border>("StudyBookBar"),bookRatio);
                planProgress.Text = learned.ToString(CultureInfo.InvariantCulture) + " / " + plan.TotalCount.ToString(CultureInfo.InvariantCulture);
                AutomationProperties.SetName(planProgress, "词书已学 " + learned + " 词，共 " + plan.TotalCount + " 词");
            }
            Part<TextBlock>("StudyTodayText").Text = today.ToString(CultureInfo.InvariantCulture);
            Part<TextBlock>("StudyGoalText").Text = "/ " + goal;
            Part<TextBlock>("StudyStreakText").Text = streak > 0 ? "连续学习 " + streak + " 天" : "从今天开始";
            Part<TextBlock>("StudyRecordText").Text = masteredCount > 0 ? "已掌握 " + masteredCount + " 词" : "";
            Part<Button>("StudyGoalBtn").ToolTip = "当前目标 " + goal + " 词。点击切换每日目标（10、20、30、50 词）";
            studyTodayRatio=Math.Min(1, (double)today / goal);
            studyPlanRatio=bookRatio;
            DrawStudyTodayProgress(studyTodayRatio);

            int readyCount = dueCount + newCount;
            bool hasAny = all.Length > 0 || (plan != null && plan.TotalCount > 0);
            var queueLabel = Part<TextBlock>("StudyQueueText");
            queueLabel.Text = !hasAny ? "选一本词书，或从生词本添加单词"
                : readyCount == 0 ? "当前没有到期的复习词"
                : dueCount + " 待复习 · " + newCount + " 新词";
            queueLabel.ToolTip = readyCount > 0 ? dueCount + " 词待复习 · " + newCount + " 词待新学" : null;
            Part<Button>("StartStudyCards").Content = !hasAny ? "挑选词书" : readyCount > 0 ? "开始学习" : "开始温习";
            Part<Button>("StartStudyQuiz").IsEnabled = hasAny;
            Part<Button>("StartStudySpell").IsEnabled = hasAny;
            Part<Button>("StartStudyReviewAll").IsEnabled = hasAny;
            if(rhinePlan!=null)rhinePlan.Update(studyTodayRatio,studyPlanRatio);

            ShowBookmark(plan);
            ShowWeakPractice(all,plan);
            // Reuse the dashboard snapshot. A resize should not read the
            // vocabulary and rebuild the lesson queue a second time.
            studyRecordsReady=studyDetailsOpen || (studyChartsPaired && !studyDetailsChosen);
            if (studyRecordsReady)
            {
                RenderEbbinghausBars(all, plan, starredKeys);
                RenderForecastBars(VocabStore.Local.ForecastDays(7, plan), localNow);
                RenderWeekStrip(stats, localNow);
            }
            // The overview already counted the active plan and starred entries.
            SetStudyBadge(dueCount+starredNew+Math.Min(planUnseen,Math.Max(0,stats.DailyGoal-today)));
        }

        double studyTodayRatio,studyPlanRatio;
        void DrawStudyTodayProgress(double ratio)
        {
            const double radius=22.5;
            var center=new Point(25.5,25.5);
            var arc=Part<System.Windows.Shapes.Path>("StudyTodayArc");
            Part<TextBlock>("StudyPercentText").Text=ratio.ToString("P0",CultureInfo.InvariantCulture).Replace(" ","");
            if(ratio>=1){arc.Data=new EllipseGeometry(center,radius,radius);return;}
            if(ratio<=0){arc.Data=null;return;}
            double angle=2*Math.PI*ratio;
            var end=new Point(center.X+Math.Sin(angle)*radius,center.Y-Math.Cos(angle)*radius);
            var shape=new PathFigure {StartPoint=new Point(center.X,center.Y-radius),IsFilled=false};
            shape.Segments.Add(new ArcSegment(end,new Size(radius,radius),0,ratio>.5,SweepDirection.Clockwise,true));
            var geometry=new PathGeometry();
            geometry.Figures.Add(shape);
            arc.Data=geometry;
        }

        static void SetStudyProgress(Border bar, double ratio, bool animate = true)
        {
            var scale = (ScaleTransform)bar.RenderTransform;
            if (scale.IsFrozen)
            {
                scale = scale.Clone();
                bar.RenderTransform = scale;
            }
            double target = Math.Max(0, Math.Min(1, ratio));
            if (animate && WorkspaceMotion && target == (double)scale.GetAnimationBaseValue(ScaleTransform.ScaleXProperty)) return;
            double from = scale.ScaleX;
            scale.ScaleX = target;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animate && WorkspaceMotion ? Transition(from, target, 310) : null);
        }

        void ToggleStudyDetails()
        {
            studyDetailsChosen=true;
            UiSound.Cue(this,studyDetailsOpen?"close":"open");
            ShowStudyDetails(!studyDetailsOpen,true);
        }

        void ShowStudyDetails(bool open,bool animate)
        {
            studyDetailsOpen=open;
            var frame = Part<Border>("StudyDetailsFrame");
            var body = Part<Grid>("StudyDetails");
            Disclose(Part<System.Windows.Shapes.Path>("StudyDetailsChevron"), null, studyDetailsOpen, animate);
            AutomationProperties.SetName(Part<Button>("StudyDetailsToggle"), studyDetailsOpen ? "收起学习记录" : "展开学习记录");

            double from = frame.Visibility == Visibility.Visible ? frame.ActualHeight : 0;
            frame.IsHitTestVisible = studyDetailsOpen;
            if (studyDetailsOpen)
            {
                if(!studyRecordsReady || animate)RefreshStudyDashboard();
                frame.Visibility = Visibility.Visible;
            }
            if (!animate || !WorkspaceMotion)
            {
                Fade(body,open?1:0,false);
                frame.BeginAnimation(HeightProperty, null);
                frame.Height = double.NaN;
                frame.Visibility = studyDetailsOpen ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            body.Measure(new Size(Math.Max(1,Part<StackPanel>("StudyDashBody").ActualWidth),double.PositiveInfinity));
            double to = studyDetailsOpen ? body.DesiredSize.Height : 0;
            var height = Transition(from, to, 260);
            height.Completed += delegate {
                frame.Visibility = studyDetailsOpen ? Visibility.Visible : Visibility.Collapsed;
                frame.Height = double.NaN;
                frame.BeginAnimation(HeightProperty,null);
            };
            frame.Height = from;
            height.FillBehavior=FillBehavior.HoldEnd;
            frame.BeginAnimation(HeightProperty, height);
            Fade(body, studyDetailsOpen ? 1 : 0, true);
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
                Tuple.Create("新词待首学", bNew, Frozen(Color.FromRgb(139, 177, 161))),
                Tuple.Create("初记（1~2天）", bEarly, Frozen(Color.FromRgb(91, 151, 136))),
                Tuple.Create("巩固（4~7天）", bMid, Frozen(Color.FromRgb(40, 95, 80))),
                Tuple.Create("熟悉（15天+）", bLong, Frozen(Color.FromRgb(53, 110, 102))),
                Tuple.Create("已掌握", bMaster, StudyGreenInk)
            };

            foreach (var r in rows)
            {
                var grid = new Grid { Margin = new Thickness(0, 4, 0, 4) };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth=40 });

                grid.Children.Add(new TextBlock { Text = r.Item1, FontSize = 12, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center });

                var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
                track.Children.Add(new Border { Background = RhineActive ? RhineArt.Ink("#E7E6DF") : Frozen(Color.FromRgb(233, 242, 235)), CornerRadius = new CornerRadius(RhineActive?0:3) });
                if (r.Item2 > 0)
                {
                    double ratio = Math.Max(0.04, (double)r.Item2 / total);
                    var fillGrid = new Grid();
                    fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ratio, GridUnitType.Star) });
                    fillGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, 1.0 - ratio), GridUnitType.Star) });
                    fillGrid.Children.Add(new Border { Background = RhineActive ? RhineArt.Ink(r==rows[rows.Length-1]?"#E47C1C":"#20221E") : r.Item3, CornerRadius = new CornerRadius(RhineActive?0:3) });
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

        void SizeForecastBar(Border bar)
        {
            double fraction=(double)bar.Tag;
            bar.Width=studyChartsPaired?23:14;
            bar.Height=fraction==0?4:Math.Max(8,Math.Round((studyChartsPaired?96:42)*fraction));
        }

        void RenderForecastBars(int[] forecast, DateTime localNow)
        {
            var host = Part<UniformGrid>("StudyForecastBars");
            host.Children.Clear();
            int peak = Math.Max(1, forecast.Max());
            string[] dayShort = { "日", "一", "二", "三", "四", "五", "六" };
            for (int i = 0; i < forecast.Length; i++)
            {
                int val = forecast[i];
                var d = localNow.Date.AddDays(i);
                string label = i == 0 ? "今" : i == 1 ? "明" : dayShort[(int)d.DayOfWeek];
                var col = new StackPanel { VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, ToolTip = d.ToString("MM-dd") + " · 预计 " + val + " 词待复习" };
                col.Children.Add(new TextBlock { Text = val > 0 ? val.ToString(CultureInfo.InvariantCulture) : "", FontSize = 10, Foreground = i == 0 ? Accent : Muted, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 2) });
                var bar=new Border
                {
                    Tag=(double)val/peak,
                    CornerRadius = RhineActive ? new CornerRadius() : new CornerRadius(4, 4, 2, 2),
                    Background = RhineActive ? RhineArt.Ink(val==0?"#D8D7D1":i==0?"#F28A25":"#242621") : val == 0 ? Frozen(Color.FromRgb(233, 242, 235)) : (i == 0 ? Accent : Frozen(Color.FromRgb(129, 179, 163))),
                    HorizontalAlignment = HorizontalAlignment.Center
                };
                SizeForecastBar(bar);
                col.Children.Add(bar);
                col.Children.Add(new TextBlock { Text = label, FontSize = 10.5, Foreground = i == 0 ? Accent : Muted, FontWeight = i == 0 ? FontWeights.SemiBold : FontWeights.Normal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 4, 0, 0) });
                host.Children.Add(col);
            }
        }

        void RenderWeekStrip(StudyStats stats, DateTime localNow)
        {
            var strip = Part<UniformGrid>("StudyWeekStrip");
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
                    CornerRadius = new CornerRadius(RhineActive?0:11),
                    Margin = new Thickness(3, 0, 0, 0),
                    Background = RhineActive ? RhineArt.Ink(studied?"#20221E":"#EBEAE5") : studied ? Accent : Frozen(Color.FromRgb(233, 242, 235)),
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

            StudyJourney route=null;
            if(mode==StudyModeKind.Flashcard && !includeAll){
                var options=practice.Copy();
                if(options.Mode==0)options.Group=cards.Length;
                route=new StudyJourney(cards,options,VocabStore.Local);
            }
            if(mode==StudyModeKind.Spelling){
                var listening=practice.Copy();listening.Cue=2;
                route=new StudyJourney(cards,listening,VocabStore.Local,true);
            }
            LaunchQueue(cards,mode,includeAll,route);
        }

        void StartSingleWordStudy(VocabEntry single)
        {
            if (single == null) return;
            var plan = WordbookStore.Local.ActivePlan();
            var starred = VocabStore.Local.Contains(single.Word);
            var card = new StudySessionCard
            {
                Entry = single.Clone(),
                IsStarred = starred,
                PlanId = plan != null && plan.Includes(single.Key) ? plan.Id : null,
                SourceLabel = starred || plan == null ? "生词本" : plan.Name
            };
            LaunchQueue(new[] { card }, StudyModeKind.Flashcard, false);
        }

        void LaunchQueue(StudySessionCard[] cards, StudyModeKind mode, bool includeAll,StudyJourney route=null,LessonBookmark resume=null)
        {
            TryLoadCachedMorphIndex();
            studyQueue.Clear();
            studyCompleted.Clear();
            studyUndo.Clear();
            bookmark=null;
            var plan=WordbookStore.Local.ActivePlan();
            lessonPlan=plan==null?null:plan.Id;
            lessonDay=DateTime.Today;
            journey=route;
            originMode=mode;
            if(route==null)studyQueue.AddRange(cards);

            studyTotalPlanned = route==null?cards.Length:route.Total;
            studyFirstPassCorrect = 0;
            studyMode = mode;
            studyIncludeAll = includeAll;

            Part<Button>("StudyUndoBtn").IsEnabled = false;
            UpdateAutoSpeakIcon();
            UpdateAutoAiButton();
            ShowStudySubpage("StudySession", DepthShift);
            SetStudyProgress(Part<Border>("StudySessionBar"), 0, false);
            FitStudyCard();
            if(resume==null){
                PresentNextStudyCard(false);
                if(activeCard!=null)UiSound.Cue(this,"start");
                return;
            }
            foreach(var answer in route.Answers.Where(a=>a.Step.Stage==LessonStage.Learn)){
                studyCompleted.Add(answer.Step.Card);
                if(answer.Score>=3)studyFirstPassCorrect++;
            }
            SetJourneyCard();
            studyRevealed=false;
            RenderActiveStudyCard(false,false,resume);
            if(route.SpellingNow){
                var input=Part<TextBox>("StudySpellInput");
                input.Text=resume.Draft;
                input.CaretIndex=Math.Min(input.Text.Length,resume.Caret);
                usedHint=resume.Hint;
                if(resume.Revealed)using(UiSound.Quiet())CheckSpellingInput();
            }else if(resume.Revealed){
                if(studyMode==StudyModeKind.Quiz){using(UiSound.Quiet())PickQuizOption(resume.Pick);}
                else RevealStudyCard(false,true);
            }
            if(studyAutoSpeak && !resume.Revealed && route.SpellingNow && SpellCue==2)SpeakStudyEntry(activeCard.Entry);
        }

        void ChangeStudyCard(Action present, bool backwards = false)
        {
            UiSound.Cue(this,backwards?"back":"turn");
            if (!WorkspaceMotion) { present(); return; }
            changingStudyCard = true;
            int motion = ++studyCardMotion;
            double direction = backwards ? 1 : -1;
            var footer = Part<Grid>("StudyCardFooter");
            footer.IsHitTestVisible=false;
            MoveStudyVisual(footer,0,0,0,footer.Opacity,0,85);
            var card = Part<StackPanel>("StudyCardRoot");
            card.IsHitTestVisible = false;
            var offset = card.RenderTransform as TranslateTransform;
            MoveStudyVisual(card, offset == null ? 0 : offset.X, direction * 7, 0, card.Opacity, 0, 90, delegate {
                if (motion != studyCardMotion || !StudySessionOpen) return;
                changingStudyCard = false;
                present();
            });
        }

        void PresentNextStudyCard(bool animateCard)
        {
            CancelStudyAi();
            if(journey!=null)SetJourneyCard();
            else{
                if (studyQueue.Count == 0) { ShowStudySummary(); return; }
                activeCard = studyQueue[0];
                studyQueue.RemoveAt(0);
            }
            studyRevealed = false;
            RenderActiveStudyCard(animateCard);
            if(studyAutoSpeak && (studyMode!=StudyModeKind.Spelling || SpellCue==2))SpeakStudyEntry(activeCard.Entry);
        }

        void RenderActiveStudyCard(bool animateCard, bool backwards = false,LessonBookmark resume=null)
        {
            if (activeCard == null) return;
            var entry = activeCard.Entry;

            usedHint=answerRight=false;
            Part<Button>("PracticeNext").Visibility=Visibility.Collapsed;
            Part<Border>("StudyProgressPill").ToolTip=null;
            int done = studyCompleted.Count;
            int total = Math.Max(1, studyTotalPlanned);
            Part<TextBlock>("StudyTrainingName").Text=studyMode==StudyModeKind.Quiz?"语境选义":
                studyMode==StudyModeKind.Spelling?"听音拼写":studyIncludeAll?"自由温习":"";
            Part<TextBlock>("StudyProgressText").Text = Math.Min(done + 1, total) + " / " + total + (activeCard.Requeued ? " · 巩固中" : "");
            Part<Button>("StudyAutoAiBtn").Visibility=ExtraPractice?Visibility.Collapsed:Visibility.Visible;
            Part<Button>("StudyUndoBtn").IsEnabled = studyUndo.Count > 0;
            UpdateStudyStar();

            if(journey==null)SetStudyProgress(Part<Border>("StudySessionBar"), (double)(done+(RhineActive?1:0)) / total);

            if(journey!=null)UpdateJourneyHeader();
            bool isSpell = studyMode == StudyModeKind.Spelling;
            bool isQuiz = studyMode == StudyModeKind.Quiz;
            bool isFlash = studyMode == StudyModeKind.Flashcard;

            Part<StackPanel>("StudyFlashHeader").Visibility = isSpell ? Visibility.Collapsed : Visibility.Visible;
            Part<StackPanel>("StudySpellHeader").Visibility = isSpell ? Visibility.Visible : Visibility.Collapsed;

            var heroWord=Part<TextBlock>("StudyHeroWord");
            heroWord.FontFamily=UiFonts.Heading(entry.Word);
            heroWord.Text=entry.Word;
            string pronunciation=entry.DisplayIpa();
            if(String.IsNullOrWhiteSpace(pronunciation))
                pronunciation=Pronunciation.EnglishDisplay(Pronunciation.Lookup(entry.Word) ?? "");
            Part<TextBlock>("StudyHeroIpa").Text = pronunciation;

            var prompt = Part<TextBlock>("StudySpellPrompt");
            prompt.Inlines.Clear();
            string meaning=entry.PrimaryMeaning();
            if(isSpell && SpellCue==2)prompt.Inlines.Add(new Run(studyAutoSpeak?"听发音，拼出单词":"点击发音，拼出单词"));
            else MarkdownDocument.AddInlines(prompt.Inlines, String.IsNullOrWhiteSpace(meaning)?"点击发音，拼出单词":meaning, CardAccent);
            var spellHint=Part<TextBlock>("StudySpellIpa");
            spellHint.FontFamily=isSpell?UiFonts.Text:UiFonts.Phonetic;
            spellHint.Text=isSpell?(SpellCue==2?"重听  Ctrl+R":"听发音  Ctrl+R"):pronunciation;
            var spellInput = Part<TextBox>("StudySpellInput");
            spellInput.Text = "";
            spellInput.IsEnabled = true;
            Part<Button>("StudySpellHintBtn").IsEnabled = true;
            Part<Button>("StudySpellCheckBtn").IsEnabled = true;
            Part<TextBlock>("StudySpellFeedback").Visibility = Visibility.Collapsed;
            var controls=Part<DockPanel>("StudySpellControls");
            controls.Visibility=Visibility.Visible;
            Fade(controls,1,false);
            var choices=Part<StackPanel>("StudyChoices");
            ResetStudyFrame(Part<Border>("StudyChoicesFrame"));
            choices.Visibility=Visibility.Visible;
            Fade(choices,1,false);

            var quizArea = Part<StackPanel>("StudyQuizArea");
            if (isQuiz){
                BuildQuizOptions(entry,resume);
                if(ExtraPractice && (quizChoices.Length<2 || String.IsNullOrWhiteSpace(meaning))){
                    journey.ReplaceQuizWithRecall();
                    isQuiz=false;isFlash=true;studyMode=StudyModeKind.Flashcard;
                    UpdateJourneyHeader();
                }
            }
            quizArea.Visibility = isQuiz ? Visibility.Visible : Visibility.Collapsed;

            var reveal = Part<Button>("StudyRevealBtn");
            reveal.Visibility = isFlash ? Visibility.Visible : Visibility.Collapsed;
            reveal.IsHitTestVisible = true;
            reveal.IsTabStop = true;
            Fade(reveal, 1, false);
            var meaningFrame = Part<Border>("StudyMeaningFrame");
            meaningFrame.Visibility = isFlash ? Visibility.Visible : Visibility.Collapsed;
            ResetStudyFrame(meaningFrame);
            ResetStudyFrame(Part<Border>("StudyContextFrame"));
            ResetStudyFrame(Part<Border>("StudyMorphFrame"));
            Part<StackPanel>("StudyRevealArea").Visibility = Visibility.Collapsed;
            Part<UniformGrid>("StudyRateRow").Visibility = Visibility.Collapsed;
            Part<Grid>("StudyCardFooter").Visibility = isFlash ? Visibility.Visible : Visibility.Collapsed;
            Part<Border>("StudyMorphFrame").Visibility = Visibility.Collapsed;
            studyLocalMorph = null;
            SetStudyStatus("StudyMorphStatus", null);
            SetStudyStatus("StudyExampleStatus", null);
            Part<Button>("StudyGenDict").IsEnabled = true;
            Part<Button>("StudyGenExample").IsEnabled = true;
            RenderStudyContext(entry, isSpell);
            if(isSpell && SpellCue==0 && journey!=null && journey.Current.Stage!=LessonStage.Retry && Part<Border>("StudyContextFrame").Visibility!=Visibility.Visible)
                Part<TextBlock>("StudyTrainingName").Text="看义拼写";
            Fade(Part<StackPanel>("StudyFlashHeader"),1,false);
            UpdateRateButtonLabels(entry);
            studyCardScroll.ToTop();
            ShowStudyScope(backwards);
            FitStudyCard();
            if(studyScope!=null && Part<ScrollViewer>("StudyCardScroll").ViewportHeight<=0){
                var pending=activeCard;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                    if(studyScope!=null && StudySessionOpen && activeCard==pending && !studyRevealed)FitStudyCard();
                }));
            }
            var card = Part<StackPanel>("StudyCardRoot");
            card.IsHitTestVisible = true;
            var footer = Part<Grid>("StudyCardFooter");
            footer.IsHitTestVisible=true;
            if(animateCard) MoveStudyVisual(footer,0,0,0,0,1,155);
            else Fade(footer,1,false);
            if (animateCard) MoveStudyVisual(card, backwards ? -8 : 8, 0, 0, 0, 1, 175);
            else
            {
                Fade(card, 1, false);
                card.RenderTransform = Transform.Identity;
            }
            if (isSpell)
            {
                var current = activeCard;
                Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate {
                    if (StudySessionOpen && activeCard == current && !studyRevealed) spellInput.Focus();
                }));
            }
            else if (Part<Grid>("StudySession").IsKeyboardFocusWithin)
                Part<Grid>("StudySession").Focus();
        }

        void BuildQuizOptions(VocabEntry entry,LessonBookmark resume)
        {
            var host = Part<Grid>("StudyQuizOptions");
            host.Children.Clear();
            quizOptionButtons.Clear();

            string correct = entry.PrimaryMeaning();
            if (String.IsNullOrWhiteSpace(correct)) correct = entry.Word;
            pickedChoice=-1;
            // The dictionary can be enriched after a question is generated.
            // Preserve both the original options and their answer key as one unit.
            if(resume!=null && resume.Choices!=null){
                quizChoices=resume.Choices;
                quizCorrectIndex=resume.Correct;
            }
            else
            {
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
            }

            for (int i = 0; i < quizChoices.Length; i++)
            {
                int idx = i;
                var row = new DockPanel();
                var keycap = new Border
                {
                    Width = 26, Height = 26, CornerRadius = new CornerRadius(RhineActive?0:9),
                    Background = RhineActive?NightChip:Frozen(Color.FromRgb(233, 242, 235)),
                    Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = (i + 1).ToString(CultureInfo.InvariantCulture), FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = CardAccent, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                };
                DockPanel.SetDock(keycap, Dock.Left);
                row.Children.Add(keycap);
                var choice = new TextBlock { FontSize = 14, Foreground = CardInk, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                MarkdownDocument.AddInlines(choice.Inlines, quizChoices[i], CardAccent);
                row.Children.Add(choice);

                var btn = new Button
                {
                    Content = row,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Padding = new Thickness(12, 8, 12, 8), MinHeight=48,
                    Margin = new Thickness(4,0,4,8),
                    Background = RhineActive?NightPanel:Brushes.White,
                    BorderBrush = RhineActive?NightEdge:(Brush)view.FindResource("Line")
                };
                if(studyInstrument!=null){
                    NightButton(btn,false);
                    if(WorkspaceMotion)RhineScope.Exposure(keycap,0,.22,40+i*42,.35,166+i*42,1);
                }
                AutomationProperties.SetName(btn, (i + 1) + " " + MarkdownDocument.InlineText(quizChoices[i]));
                btn.Click += delegate { PickQuizOption(idx); };
                quizOptionButtons.Add(btn);
                host.Children.Add(btn);
            }
        }

        void PickQuizOption(int idx)
        {
            if (activeCard == null || changingStudyCard || studyRevealed || idx < 0 || idx >= quizOptionButtons.Count) return;
            pickedChoice=idx;
            bool right = idx == quizCorrectIndex;
            answerRight=right;

            for (int i = 0; i < quizOptionButtons.Count; i++)
            {
                var btn = quizOptionButtons[i];
                btn.IsHitTestVisible=false;
                btn.IsTabStop=false;
                var badge=(Border)((DockPanel)btn.Content).Children[0];
                if(i==quizCorrectIndex || i==idx)
                {
                    var mark=(TextBlock)badge.Child;
                    mark.Text=i==quizCorrectIndex?"✓":"×";
                    mark.Foreground=RhineActive?NightBlack:Brushes.White;
                    mark.FontSize=15;
                    badge.Background=i==quizCorrectIndex?CardGreen:CardCoral;
                    MoveStudyVisual(mark,0,0,2,0,1,145);
                }
                if (i == quizCorrectIndex)
                {
                    btn.Background = RhineActive?NightPanel:StudyGreenBg;
                    btn.BorderBrush = RhineActive?NightGreen:StudyGreenBorder;
                }
                else if (i == idx && !right)
                {
                    btn.Background = RhineActive?NightPanel:StudyCoralBg;
                    btn.BorderBrush = RhineActive?NightCoral:StudyCoralBorder;
                }
                else
                {
                    Fade(btn,.58,WorkspaceMotion);
                }
            }
            var choices=Part<StackPanel>("StudyChoices");
            var selected=activeCard;
            MoveStudyVisual(choices,0,0,0,1,0,100,delegate {
                if(activeCard!=selected || !StudySessionOpen || changingStudyCard)return;
                ResizeStudyFrame(Part<Border>("StudyChoicesFrame"),delegate {
                    choices.Visibility=Visibility.Collapsed;
                },true);
            },delay:225);
            RevealStudyCard(!right);
        }

        static void ResetStudyFrame(Border frame)
        {
            frame.Tag = null;
            frame.BeginAnimation(HeightProperty, null);
            frame.Height = double.NaN;
        }

        static void ResizeStudyFrame(Border frame, Action update, bool animate)
        {
            double from = frame.Visibility == Visibility.Collapsed ? 0 : frame.ActualHeight;
            update();
            if (!animate || !WorkspaceMotion) { ResetStudyFrame(frame); return; }
            var host = frame.Parent as FrameworkElement;
            double width = frame.ActualWidth > 0 ? frame.ActualWidth : host == null ? 0 : host.ActualWidth;
            if (width <= 0) return;
            var content = frame.Child;
            // A nested panel may still have the previous card's DesiredSize until the next layout pass.
            content.InvalidateMeasure();
            var p=frame.Padding;
            var b=frame.BorderThickness;
            content.Measure(new Size(Math.Max(0,width-p.Left-p.Right-b.Left-b.Right), double.PositiveInfinity));
            double to = Math.Max(frame.MinHeight, content.DesiredSize.Height+p.Top+p.Bottom+b.Top+b.Bottom);
            if (Math.Abs(to - from) < 1.1)
            {
                ResetStudyFrame(frame);
                return;
            }
            var height = Transition(from, to, 195);
            frame.Tag = height;
            height.Completed += delegate {
                if (frame.Tag != height) return;
                ResetStudyFrame(frame);
            };
            frame.Height = from;
            height.FillBehavior=FillBehavior.HoldEnd;
            frame.BeginAnimation(HeightProperty, height);
        }

        void SetStudyStatus(string name, string message)
        {
            var label = Part<TextBlock>(name);
            label.Text = message ?? "";
            label.Visibility = String.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        void BeginStudyGeneration(string status)
        {
            if(studyInstrument!=null){
                LightStudyField(false);
                TraceStudySection("Sentence",22);
            }
            SetStudyExampleStatus(status);
        }

        void SetStudyExampleStatus(string message)
        {
            ResizeStudyFrame(Part<Border>("StudyContextFrame"), delegate {
                SetStudyStatus("StudyExampleStatus", message);
                var entry = activeCard == null ? null : activeCard.Entry;
                bool hasSentence = entry != null && (!String.IsNullOrWhiteSpace(entry.ExampleEn) || !String.IsNullOrWhiteSpace(entry.Context));
                Part<TextBlock>("StudyContextText").Visibility = hasSentence || String.IsNullOrWhiteSpace(message)
                    ? Visibility.Visible : Visibility.Collapsed;
            }, true);
        }

        void RenderStudyContext(VocabEntry entry, bool maskWord, bool animate = false)
        {
            var frame = Part<Border>("StudyContextFrame");
            var box = Part<Border>("StudyContextBox");
            var textBlock = Part<TextBlock>("StudyContextText");
            var translation = Part<TextBlock>("StudyContextZh");
            var label = Part<TextBlock>("StudyContextLabel");
            bool generated = !String.IsNullOrWhiteSpace(entry.ExampleEn);
            string sentence = generated ? entry.ExampleEn : entry.Context;
            bool hasSentence = !String.IsNullOrWhiteSpace(sentence);
            var changeExample = Part<Button>("StudyGenExample");
            bool hideEmpty=!hasSentence && (!studyRevealed || ExtraPractice);
            if(maskWord && !studyRevealed && (SpellCue!=0 || !hasSentence ||
                StudyWordMatches(MarkdownDocument.InlineText(sentence),entry.Word).Count==0))hideEmpty=true;
            bool wasEmpty=frame.Visibility!=Visibility.Visible;
            frame.Visibility=hideEmpty?Visibility.Collapsed:Visibility.Visible;
            if(hideEmpty)
            {
                Fade(frame,1,false);
                Fade(textBlock,1,false);
                Fade(translation,1,false);
                textBlock.Inlines.Clear();
                textBlock.Tag=translation.Tag=null;
                translation.Visibility=Visibility.Collapsed;
                textBlock.Visibility=Visibility.Collapsed;
                return;
            }
            if(wasEmpty && animate)MoveStudyVisual(frame,0,0,3,0,1,160,delay:studyScope!=null && studyScope.IsVisible?125:0);
            else if(!animate)Fade(frame,1,false);
            // TextBlock.Text may not yet reflect freshly edited Inlines. Use the
            // input to the formatter, including the spelling mask and headword.
            var source=Tuple.Create(sentence,entry.Word,maskWord);
            bool changed=!animate || !source.Equals(textBlock.Tag);
            string localized=generated && studyRevealed && !String.IsNullOrWhiteSpace(entry.ExampleZh)?entry.ExampleZh:null;
            bool translationChanged=!animate || !String.Equals(localized,translation.Tag as string,StringComparison.Ordinal);
            ResizeStudyFrame(frame, delegate {
                if(hasSentence)SetStudyStatus("StudyExampleStatus",null);
                label.Text = hasSentence && !generated ? "摘录" : "例句";
                box.ToolTip = !maskWord && generated && !String.IsNullOrWhiteSpace(entry.Context) && entry.ExampleEn != entry.Context
                    ? MarkdownDocument.InlineText(entry.Context) : null;
                changeExample.Content = generated ? "换一句" : "AI 生成例句";
                bool showAction=studyRevealed && !ExtraPractice;
                if(studyInstrument!=null && animate && showAction && changeExample.Visibility!=Visibility.Visible)
                    MoveStudyVisual(changeExample,0,0,0,0,1,135,delay:115);
                changeExample.Visibility = showAction ? Visibility.Visible : Visibility.Collapsed;
                Part<Button>("StudySpeakContextBtn").Visibility = hasSentence ? Visibility.Visible : Visibility.Collapsed;
                textBlock.Visibility = hasSentence || Part<TextBlock>("StudyExampleStatus").Visibility != Visibility.Visible
                    ? Visibility.Visible : Visibility.Collapsed;
                if(changed){
                    textBlock.Inlines.Clear();
                    textBlock.Foreground=hasSentence?CardInk:CardMuted;
                    if(hasSentence)AddStudyExampleInlines(textBlock,sentence,entry.Word,maskWord);
                    else textBlock.Inlines.Add(new Run("还没有例句"){FontSize=12});
                    textBlock.Tag=source;
                }
                if(translationChanged){
                    translation.Inlines.Clear();
                    if(localized!=null)MarkdownDocument.AddInlines(translation.Inlines,localized,CardMuted);
                    translation.Visibility=localized==null?Visibility.Collapsed:Visibility.Visible;
                    translation.Tag=localized;
                }
            }, animate);
            if(studyInstrument!=null && animate){
                if(changed && !wasEmpty)SignalStudyAudio();
                TraceStudySection("Sentence",wasEmpty?145:92);
                if(changeExample.Visibility==Visibility.Visible)SignalStudyAction(changeExample,168);
            }
            // Existing English stays steady when its translation or controls appear.
            if(animate && !wasEmpty && changed)MoveStudyVisual(textBlock,0,0,2,.18,1,170);
            else if(!animate)Fade(textBlock,1,false);
            if(animate && localized!=null && translationChanged)
                MoveStudyVisual(translation,0,0,2,0,1,165,delay:studyInstrument!=null?52:0);
            else if(!animate)Fade(translation,1,false);
        }

        static MatchCollection StudyWordMatches(string plain,string word)
        {
            return Regex.Matches(plain,@"(?<![\p{L}\p{N}])"+Regex.Escape(word)+@"(?:s|es|ed|ing)?(?![\p{L}\p{N}])",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        }

        void AddStudyExampleInlines(TextBlock target, string sentence, string word, bool mask)
        {
            string plain = MarkdownDocument.InlineText(sentence);
            var matches = StudyWordMatches(plain,word);
            int offset = 0, next = 0;
            MarkdownDocument.AddInlines(target.Inlines, sentence, CardAccent, (inlines, text) => {
                int end = offset + text.Length;
                int position = offset;
                while (next < matches.Count && matches[next].Index < end)
                {
                    var match = matches[next];
                    int start = Math.Max(position, match.Index);
                    if (start > position) inlines.Add(new Run(text.Substring(position - offset, start - position)));
                    position = Math.Min(end, match.Index + match.Length);
                    if (!mask)
                    {
                        inlines.Add(new Run(text.Substring(start - offset, position - start)) {
                            Foreground = CardAccent, FontWeight = FontWeights.SemiBold
                        });
                    }
                    else if (start == match.Index)
                    {
                        var blank = new Border { Width = 36, Height = 13, CornerRadius = new CornerRadius(RhineActive?0:6),
                            Background = RhineActive?NightChip:StudyHighlightBg, Margin = new Thickness(2, 0, 2, 0) };
                        AutomationProperties.SetName(blank, "待拼写");
                        inlines.Add(new InlineUIContainer(blank) { BaselineAlignment = BaselineAlignment.Center });
                    }
                    if (position < match.Index + match.Length) break;
                    next++;
                }
                if (position < end) inlines.Add(new Run(text.Substring(position - offset)));
                offset = end;
            });
        }

        void FitDefinitionButton(bool compact)
        {
            var button=Part<Button>("StudyGenDict");
            var list=Part<StackPanel>("StudyMeaningList");
            bool beside=compact && list.Children.Count==1 && button.Visibility==Visibility.Visible;
            Grid.SetRow(button,beside?0:1);
            button.HorizontalAlignment=beside?HorizontalAlignment.Right:HorizontalAlignment.Center;
            list.Margin=beside?new Thickness(73,0,73,0):new Thickness();
        }

        void PopulateStudyMeaning(VocabEntry entry, bool animate = false)
        {
            var list = Part<StackPanel>("StudyMeaningList");
            var frame = Part<Border>("StudyMeaningFrame");
            var senses = (entry.Senses ?? new VocabSense[0]).Where(s => s != null && !String.IsNullOrWhiteSpace(s.Meaning)).ToArray();
            bool hasSenses = senses.Length > 0;
            ResizeStudyFrame(frame, delegate {
                list.Children.Clear();
                // Keep the selected and correct meanings together above the example.
                // A long sentence must not push the result underneath the rating bar.
                string choice=null;
                if(studyMode==StudyModeKind.Quiz && studyRevealed && quizCorrectIndex>=0 && pickedChoice>=0){
                    choice=MarkdownDocument.InlineText(quizChoices[quizCorrectIndex]);
                    var feedback=new TextBlock {FontSize=16,LineHeight=24,TextWrapping=TextWrapping.Wrap,
                        TextAlignment=TextAlignment.Center,Margin=new Thickness(0,0,0,hasSenses?4:0)};
                    if(pickedChoice!=quizCorrectIndex)
                        feedback.Inlines.Add(new Run("×  "+MarkdownDocument.InlineText(quizChoices[pickedChoice])+"     "){Foreground=CardCoral});
                    feedback.Inlines.Add(new Run("✓  "+choice){Foreground=CardGreen,FontWeight=FontWeights.SemiBold});
                    list.Children.Add(feedback);
                }
                foreach (var s in senses)
                {
                    var meaning = new TextBlock { FontSize = 15, LineHeight = 23, TextWrapping = TextWrapping.Wrap,
                        TextAlignment = TextAlignment.Center, Margin = new Thickness(1, 0, 1, 3) };
                    if (!String.IsNullOrWhiteSpace(s.Pos))
                        meaning.Inlines.Add(new Run(s.Pos + "  ") { FontStyle = UiFonts.PartOfSpeech(s.Pos), Foreground = CardAccent, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
                    MarkdownDocument.AddInlines(meaning.Inlines, s.Meaning, CardAccent);
                    list.Children.Add(meaning);
                }
                if ((studyMode!=StudyModeKind.Spelling || SpellCue==2) && !hasSenses && !String.IsNullOrWhiteSpace(entry.Translation)
                    && (choice==null || !String.Equals(choice.Trim(),MarkdownDocument.InlineText(entry.Translation).Trim(),StringComparison.Ordinal)))
                {
                    var meaning = new TextBlock { FontSize = 17, LineHeight = 24, FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
                    MarkdownDocument.AddInlines(meaning.Inlines, entry.Translation, CardAccent);
                    list.Children.Add(meaning);
                }
                list.Visibility=list.Children.Count==0 ? Visibility.Collapsed : Visibility.Visible;
                list.InvalidateMeasure();
                Part<Button>("StudyGenDict").Visibility = !ExtraPractice && !hasSenses && LanguageRouting.DictionaryTerm(entry.Word, "en") != null
                    ? Visibility.Visible : Visibility.Collapsed;
                FitDefinitionButton(((Grid)Part<ScrollViewer>("StudyCardScroll").Parent).ActualHeight<365);
            }, animate);
            if(animate && studyInstrument!=null)TraceStudySection("Definition",54);
            if (animate) MoveStudyVisual(list, 0, 0, 3, .58, 1, 205);
            else Fade(list, 1, false);
        }

        MorphLesson AnalyzeStudyMorph(string word)
        {
            if (LanguageRouting.DictionaryTerm(word, "en") == null) return null;
            return Morphology.English.Analyze(studyMorphIndex, word);
        }

        MorphLesson CurrentStudyAiMorph()
        {
            MorphLesson lesson;
            return activeCard != null && studyGeneratedMorphs.TryGetValue(activeCard.Entry.Key, out lesson) ? lesson : null;
        }

        void RenderStudyMorph(bool animate)
        {
            var frame = Part<Border>("StudyMorphFrame");
            var chips = Part<WrapPanel>("StudyMorphChips");
            var generated = CurrentStudyAiMorph();
            var lesson = studyShowAiMorph ? generated ?? studyLocalMorph : studyLocalMorph ?? generated;
            bool showingAi = generated != null && generated == lesson;
            studyPinnedPart = null;
            studyFamilyVersion++;
            ResizeStudyFrame(frame, delegate {
                chips.Children.Clear();
                Part<WrapPanel>("StudyMorphFamily").Visibility = Visibility.Collapsed;
                var button = Part<Button>("StudyMorphAiBtn");
                button.IsEnabled = studyMorphOp == null && (generated == null || studyLocalMorph != null);
                button.Content = studyMorphOp != null ? "分析中…" : showingAi && studyLocalMorph != null ? "切换到本地" : "AI 构词";
                Part<TextBlock>("StudyMorphTitle").Text = showingAi ? "AI 构词" : lesson == null ? "构词" : "本地构词";
                if (lesson != null)
                    foreach (var part in lesson.Parts.Concat(lesson.Roots))
                        chips.Children.Add(BuildMorphChip(part, lesson));
            }, animate);
            if(animate && studyInstrument!=null){
                TraceStudySection("Formation",24);
                int start=68;
                foreach(UIElement chip in chips.Children){
                    var part=chip as Button;
                    if(part!=null)SignalStudyAction(part,Math.Min(280,start+=32));
                }
            }
            if (animate) MoveStudyVisual(chips, 0, 0, 3, .45, 1, 200);
            else Fade(chips, 1, false);
        }

        void ShowStudyMorph()
        {
            if (LanguageRouting.DictionaryTerm(activeCard.Entry.Word, "en") == null) return;
            studyLocalMorph = AnalyzeStudyMorph(activeCard.Entry.Word);
            studyShowAiMorph = preferences.AutoMorph != AutoMorphMode.PreferLocal || studyLocalMorph == null;
            var frame = Part<Border>("StudyMorphFrame");
            frame.Visibility = Visibility.Visible;
            RenderStudyMorph(false);
            MoveStudyVisual(frame, 0, 0, 6, 0, 1, 245, delay: studyScope!=null && studyScope.IsVisible?160:45);
            TraceStudySection("Formation",234);
            var profile = preferences.Active;
            if (CurrentStudyAiMorph() == null && profile != null && profile.HasCredentials() &&
                (preferences.AutoMorph == AutoMorphMode.Always || preferences.AutoMorph == AutoMorphMode.PreferLocal && studyLocalMorph == null))
                GenerateStudyMorph();
        }

        void ToggleStudyMorph()
        {
            if (!StudySessionOpen || !studyRevealed || activeCard == null || changingStudyCard || studyMorphOp != null) return;
            if (CurrentStudyAiMorph() != null)
            {
                studyShowAiMorph = !studyShowAiMorph;
                RenderStudyMorph(true);
            }
            else GenerateStudyMorph();
        }

        async void GenerateStudyMorph()
        {
            var card = activeCard;
            var profile = preferences.Active;
            if (profile == null || !profile.HasCredentials())
            {
                ResizeStudyFrame(Part<Border>("StudyMorphFrame"), () => SetStudyStatus("StudyMorphStatus", ApiHint()), true);
                return;
            }

            using (var operation = new CancellationTokenSource())
            {
                studyMorphOp = operation;
                if(studyInstrument!=null)LightStudyField(false);
                SetStudyStatus("StudyMorphStatus", null);
                RenderStudyMorph(true);
                try
                {
                    var lesson = await GeneratedMorphology.Generate(card.Entry.Word, profile, operation.Token);
                    if (operation.IsCancellationRequested || card != activeCard || !StudySessionOpen) return;
                    studyGeneratedMorphs[card.Entry.Key] = lesson;
                    studyShowAiMorph = true;
                    if (lesson.Parts.Length + lesson.Roots.Length == 0)
                        SetStudyStatus("StudyMorphStatus", "没有找到可靠的构词拆分");
                }
                catch (Exception ex)
                {
                    if (!operation.IsCancellationRequested && card == activeCard)
                        SetStudyStatus("StudyMorphStatus", ex is OperationCanceledException ? "构词请求超时，点击重试" : ex.Message);
                }
                finally
                {
                    if (studyMorphOp == operation)
                    {
                        studyMorphOp = null;
                        if (card == activeCard && StudySessionOpen) RenderStudyMorph(true);
                    }
                }
            }
        }

        void OpenStudyAtlas()
        {
            if (!StudySessionOpen || !studyRevealed || activeCard == null || changingStudyCard) return;
            if (studyAtlas != null && studyAtlas.IsVisible) { studyAtlas.Activate(); return; }
            var button = Part<Button>("StudyAtlasBtn");
            var point = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            var entry = activeCard.Entry;
            var generated = studyShowAiMorph || studyLocalMorph == null ? CurrentStudyAiMorph() : null;
            var atlas = OpenWordAtlas(entry.Word, MarkdownDocument.InlineText(entry.PrimaryMeaning()), studyMorphIndex, generated,
                new System.Drawing.Point((int)point.X, (int)point.Y), null);
            studyAtlas = atlas;
            atlas.Closed += delegate { if (studyAtlas == atlas) studyAtlas = null; };
        }

        void CloseStudyMorph()
        {
            studyFamilyVersion++;
            var operation = studyMorphOp;
            studyMorphOp = null;
            if (operation != null) operation.Cancel();
            if (studyAtlas != null) studyAtlas.Close();
        }

        Button BuildMorphChip(MorphPart part, MorphLesson lesson)
        {
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
            text.Inlines.Add(new Run(part.Form) { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = CardAccent });
            if (!String.IsNullOrWhiteSpace(part.Hint))
                text.Inlines.Add(new Run("  " + part.Hint) { FontSize = 12, Foreground = CardMuted });
            var button = new Button { Content = text, Style = (Style)view.FindResource("Quiet"), Background = RhineActive?NightChip:StudyHighlightBg,
                Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(0, 0, 5, 4), ToolTip = part.Kind + " · 查看同类词" };
            if(studyInstrument!=null)NightButton(button,false);
            AutomationProperties.SetName(button, part.Form + " 的同类词");
            button.Click += delegate { ShowStudyFamily(part, lesson); };
            return button;
        }

        async void ShowStudyFamily(MorphPart part, MorphLesson lesson)
        {
            if (!StudySessionOpen || !studyRevealed || changingStudyCard) return;
            var family = Part<WrapPanel>("StudyMorphFamily");
            var frame = Part<Border>("StudyMorphFrame");
            var index = studyMorphIndex;
            int version = ++studyFamilyVersion;
            if (studyPinnedPart == part)
            {
                studyPinnedPart = null;
                ResizeStudyFrame(frame, () => family.Visibility = Visibility.Collapsed, true);
                return;
            }
            studyPinnedPart = part;
            var words = part.GeneratedFamily ?? await Task.Run(() => Morphology.English.Related(index, lesson.Word, part));
            if (version != studyFamilyVersion || !StudySessionOpen) return;
            ResizeStudyFrame(frame, delegate {
                family.Children.Clear();
                foreach (var word in words)
                {
                    var button = new Button { Content = word.Word, Style = (Style)view.FindResource("Quiet"), Foreground = CardAccent,
                        FontSize = 12, Padding = new Thickness(6, 4, 6, 4), ToolTip = word.Gloss };
                    button.Click += async delegate {
                        var center = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
                        var origin = new System.Drawing.Point((int)center.X, (int)center.Y);
                        await StartTranslation(new Reading { Selection = word.Word, Anchor = origin }, origin, null, true, word, true);
                    };
                    family.Children.Add(button);
                }
                if (words.Length == 0)
                    family.Children.Add(new TextBlock { Text = "暂无相关词", FontSize = 11.5, Foreground = CardMuted });
                family.Visibility = Visibility.Visible;
            }, true);
            TraceStudySection("Formation",45);
            MoveStudyVisual(family, 0, 0, 4, 0, 1, 205);
        }

        void UpdateRateButtonLabels(VocabEntry entry)
        {
            Part<TextBlock>("StudyRateAgainSub").Text = StudyScheduler.PreviewInterval(entry, 1);
            Part<TextBlock>("StudyRateHardSub").Text = StudyScheduler.PreviewInterval(entry, 2);
            Part<TextBlock>("StudyRateGoodSub").Text = StudyScheduler.PreviewInterval(entry, 3);
            Part<TextBlock>("StudyRateEasySub").Text = StudyScheduler.PreviewInterval(entry, 4);
        }

        void RevealStudyCard(bool missed,bool resuming=false)
        {
            if (!StudySessionOpen || activeCard == null || changingStudyCard || studyRevealed) return;
            studyRevealed = true;
            if(!resuming)UiSound.Cue(this,studyMode==StudyModeKind.Flashcard?"reveal":missed?"wrong":"right");
            int lead=SettleStudyScope();
            if(studyMode==StudyModeKind.Quiz){
                // Transfer the arranged inset to the reveal animation before
                // switching back to top alignment and restoring the footer.
                var card=Part<StackPanel>("StudyCardRoot");
                double inset=Math.Max(0,VisualTreeHelper.GetOffset(card).Y-card.Margin.Top);
                PlacePrompt(Part<StackPanel>("StudyFlashHeader"),inset);
                PlacePrompt(Part<Border>("StudyContextFrame"),inset);
                PlacePrompt(Part<StackPanel>("StudyQuizArea"),inset);
            }
            bool lift=SettlePrompt(Part<StackPanel>(studyMode==StudyModeKind.Spelling?"StudySpellHeader":"StudyFlashHeader"),lead);
            SettlePrompt(Part<Border>("StudyContextFrame"),lead);
            SettlePrompt(Part<StackPanel>("StudyQuizArea"),lead);
            var answer = Part<StackPanel>("StudyRevealArea");
            var meaningFrame = Part<Border>("StudyMeaningFrame");
            ResizeStudyFrame(meaningFrame, delegate {
                meaningFrame.Visibility = Visibility.Visible;
                answer.Visibility = Visibility.Visible;
                PopulateStudyMeaning(activeCard.Entry);
            }, true);
            MoveStudyVisual(answer, 0, 0, 3, 0, 1, 175, delay: lift?95+lead/2:0);
            RenderStudyContext(activeCard.Entry, false, true);
            FitStudyCard();

            var revealButton = Part<Button>("StudyRevealBtn");
            if (revealButton.Visibility == Visibility.Visible)
            {
                revealButton.IsHitTestVisible = false;
                revealButton.IsTabStop = false;
                MoveStudyVisual(revealButton, 0, 0, 0, 1, 0, 100, delegate {
                    if (studyRevealed) revealButton.Visibility = Visibility.Collapsed;
                });
            }
            var ratings = Part<UniformGrid>("StudyRateRow");
            Part<Grid>("StudyCardFooter").Visibility = Visibility.Visible;
            if(ExtraPractice){
                ShowPracticeNext();
            }else{
                ratings.Visibility = Visibility.Visible;
                MoveStudyVisual(ratings, 0, 0, 3, 0, 1, 155, delay: studyInstrument==null?55:92);
            }
            SignalStudyAnswer();
            Part<Grid>("StudySession").Focus();
            if(!ExtraPractice)ShowStudyMorph();
            var revealedCard = activeCard;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate {
                if (!StudySessionOpen || activeCard != revealedCard || !studyRevealed || changingStudyCard) return;
                var scroll = Part<ScrollViewer>("StudyCardScroll");
                double top = answer.TranslatePoint(new Point(), scroll).Y;
                double belowViewport = top + Math.Min(52, answer.ActualHeight) - scroll.ViewportHeight;
                if (belowViewport > 0)
                    studyCardScroll.ToOffset(scroll.VerticalOffset + belowViewport + 12);
            }));
            if(ExtraPractice)return;
            if (missed && !activeCard.Requeued) activeCard.MissedFirst = true;
            if(!resuming)MaybeAutoEnrichActiveCard();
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
            if (needExample) BeginStudyGeneration("正在生成例句…");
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
                        UpdateStudyIpa(entry);
                        PopulateStudyMeaning(entry, true);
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
                        RenderStudyContext(entry, false, true);
                    }
                }
                if (!op.IsCancellationRequested && activeCard != null && activeCard.Entry.Key == entry.Key)
                    SetStudyExampleStatus(null);
            }
            catch (OperationCanceledException) { }
            catch
            {
                if (!op.IsCancellationRequested && activeCard != null && activeCard.Entry.Key == entry.Key)
                    SetStudyExampleStatus(null);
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
            if(match<expected.Length || cur.Length!=expected.Length)usedHint=true;
            int nextLen = Math.Min(expected.Length, match + 1);
            if(input.Text!=expected.Substring(0,nextLen))UiSound.Cue(this,"hint");
            input.Text = expected.Substring(0, nextLen);
            input.CaretIndex = input.Text.Length;
            input.Focus();
        }

        void CheckSpellingInput()
        {
            if (!StudySessionOpen || activeCard == null || studyMode != StudyModeKind.Spelling || studyRevealed || changingStudyCard) return;
            var input = Part<TextBox>("StudySpellInput");
            string typed = (input.Text ?? "").Trim();
            string expected = activeCard.Entry.Word.Trim();
            var diff=new SpellingDiff(typed,expected);
            bool correct=answerRight=diff.Correct;
            var spellHint=Part<TextBlock>("StudySpellIpa");
            spellHint.FontFamily=UiFonts.Phonetic;
            spellHint.Text=Part<TextBlock>("StudyHeroIpa").Text;

            var fb = Part<TextBlock>("StudySpellFeedback");
            fb.Inlines.Clear();
            fb.Visibility = Visibility.Visible;
            if (correct)
            {
                fb.Inlines.Add(new Run(usedHint?"提示后拼对  ":"✓  ") { Foreground = CardGreen, FontWeight = FontWeights.SemiBold });
                fb.Inlines.Add(new Run(expected) { Foreground = CardGreen, FontWeight = FontWeights.Bold });
            }
            else
            {
                if(typed.Length>0){
                    fb.Inlines.Add(new Run(diff.Description()+"   "){Foreground=CardCoral,FontSize=12});
                    SpellLine(fb,typed,diff.Input,true);
                    fb.Inlines.Add(new Run("   →   "){Foreground=CardMuted});
                }
                SpellLine(fb,expected,diff.Target,false);
            }
            var controls=Part<DockPanel>("StudySpellControls");
            controls.Visibility=Visibility.Hidden;
            MoveStudyVisual(fb,0,0,3,0,1,165);
            input.IsEnabled = false;
            Part<Button>("StudySpellHintBtn").IsEnabled = false;
            Part<Button>("StudySpellCheckBtn").IsEnabled = false;
            if(ExtraPractice){
                UiSound.Cue(this,correct?"right":"wrong");
                studyRevealed=true;
                if(SpellCue==2){
                    var prompt=Part<TextBlock>("StudySpellPrompt");
                    prompt.Inlines.Clear();
                    MarkdownDocument.AddInlines(prompt.Inlines,activeCard.Entry.PrimaryMeaning(),CardAccent);
                    MoveStudyVisual(prompt,0,0,2,.38,1,155);
                }
                if(Part<Border>("StudyContextFrame").Visibility==Visibility.Visible)
                    RenderStudyContext(activeCard.Entry,false,true);
                ShowPracticeNext();
                TraceStudySection("Spelling",38);
                SignalStudyAction(Part<Button>("PracticeNext"),108);
                FitStudyCard();
                Part<Grid>("StudySession").Focus();
                if(fb.ActualHeight>0)fb.BringIntoView();
                return;
            }
            RevealStudyCard(!correct);
        }

        void GradeStudyCard(int rating)
        {
            if (!StudySessionOpen || activeCard == null || !studyRevealed || changingStudyCard) return;
            CancelStudyAi();
            CloseStudyMorph();
            if(ExtraPractice){CompletePractice();return;}
            var card = activeCard;
            if(journey!=null)VocabStore.Local.WeakSkills(card.Entry.Key);
            bool isStarredNow = VocabStore.Local.Contains(card.Entry.Word);
            var snapshot = new StudyUndoRecord
            {
                Card = card,
                PreviousEntry = card.Entry.Clone(),
                PreviousStar = VocabStore.Local.Snapshot(card.Entry.Word),
                PreviousActivity = VocabStore.Local.GetStats(),
                PlanId = card.PlanId
            };

            var plan = WordbookStore.Local.LoadPlan(card.PlanId);
            if (plan != null)
            {
                VocabEntry prior;
                if(plan.Progress.TryGetValue(card.Entry.Key,out prior) && prior!=null)
                    snapshot.PreviousPlan=prior.Clone();
                snapshot.PreviousPlanTime=plan.LastStudiedAt;
            }
            VocabEntry updated = null;
            if(plan!=null)updated=WordbookStore.Local.RecordPlanReview(card.PlanId,card.Entry,rating);
            try
            {
                if(isStarredNow)updated=VocabStore.Local.RecordReview(card.Entry.Word,rating);
                else if(plan!=null)VocabStore.Local.RecordDailyActivity();
                else { updated=card.Entry.Clone(); StudyScheduler.ApplyReview(updated,rating,DateTimeOffset.UtcNow.ToUnixTimeSeconds()); }
            }
            catch(StudyStorageException)
            {
                if(plan!=null)WordbookStore.Local.RestorePlanSnapshot(card.PlanId,card.Entry.Key,
                    snapshot.PreviousPlan,snapshot.PreviousPlanTime);
                throw;
            }
            if (updated != null) card.Entry = updated;

            if(journey!=null){
                journey.Advance(rating);
                studyCompleted.Add(card);
                snapshot.CompletedAdded=true;
                if(rating>=3){studyFirstPassCorrect++;snapshot.FirstPassCounted=true;}
                studyUndo.Push(snapshot);
                AdvancePractice();
                return;
            }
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
            SetStudyProgress(Part<Border>("StudySessionBar"), (double)studyCompleted.Count / Math.Max(1, studyTotalPlanned));
            if (studyQueue.Count == 0) ShowStudySummary();
            else ChangeStudyCard(() => PresentNextStudyCard(true));
        }

        void UndoLastGrade()
        {
            if (!StudySessionOpen || changingStudyCard || studyUndo.Count == 0) return;
            CancelStudyAi();
            CloseStudyMorph();
            var rec = studyUndo.Peek();
            if(rec.Extra){
                journey.Undo();
                studyUndo.Pop();
                ChangeStudyCard(delegate{SetJourneyCard();studyRevealed=false;RenderActiveStudyCard(true,true);},true);
                return;
            }
            if (rec.PreviousStar != null && VocabStore.Local.Contains(rec.PreviousStar.Word))
                VocabStore.Local.RestoreSnapshot(rec.PreviousStar);
            if (!String.IsNullOrWhiteSpace(rec.PlanId))
                WordbookStore.Local.RestorePlanSnapshot(rec.PlanId,rec.PreviousEntry.Key,rec.PreviousPlan,rec.PreviousPlanTime);
            VocabStore.Local.RestoreActivity(rec.PreviousActivity);
            studyUndo.Pop();
            if(journey!=null){journey.Undo();SetJourneyCard();}
            else if (activeCard != null) studyQueue.Insert(0, activeCard);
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
            ChangeStudyCard(delegate {
                activeCard = rec.Card;
                studyRevealed = false;
                RenderActiveStudyCard(true, true);
            }, true);
        }

        void ShowStudySummary()
        {
            activeCard = null;
            int count = journey==null?studyCompleted.Count:journey.Total;
            int accuracy = count > 0 ? (int)Math.Round(100.0 * studyFirstPassCorrect / count) : 100;
            var stats = VocabStore.Local.GetStats();
            var now = DateTime.Now;
            int streak = stats.EffectiveStreak(now);

            Part<TextBlock>("SummaryCount").Text = count + " 词";
            Part<TextBlock>("SummaryAccuracy").Text = accuracy + "%";
            Part<TextBlock>("SummaryStreak").Text = streak + " 天";
            Part<TextBlock>("SummaryAccuracyLabel").Text = journey!=null?"首次记住率":studyMode == StudyModeKind.Flashcard ? "首轮通过率" : "首答正确率";
            Part<TextBlock>("StudySummarySubtitle").Text = "已保存学习进度 · 今日已学 " + stats.TodayCount(now) + " 词";

            if(journey!=null && journey.PracticeOnly)
                Part<TextBlock>("StudySummarySubtitle").Text="拼写练习 · 不重复计入今日词数";
            var chips = Part<WrapPanel>("SummaryWordChips");
            chips.Children.Clear();
            if(journey==null)foreach (var item in studyCompleted)
            {
                chips.Children.Add(new Border
                {
                    Background = item.MissedFirst ? StudyAmberBg : StudyHighlightBg,
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(4),
                    Child = new TextBlock { Text = item.Entry.Word, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = item.MissedFirst ? StudyAmberInk : Accent }
                });
            }
            WritePracticeSummary();
            studyMode=originMode;
            ShowStudySubpage("StudySummary", DepthShift);
            UiSound.Cue(this,"finish");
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
            sentence = MarkdownDocument.InlineText(sentence);
            var dummy = new Reading { Selection = sentence, FirstLanguage = "zh", SecondLanguage = "en" };
            dummy.Result = Translation.Single(dummy, "en-zh", sentence, null);
            var _ = speech.Toggle(dummy, Part<Grid>("StudyPanel"));
        }

        void CancelStudyAi()
        {
            var op = studyAiOp;
            studyAiOp = null;
            if (op != null)
            {
                op.Cancel();
                op.Dispose();
                Part<Button>("StudyGenDict").IsEnabled = true;
                Part<Button>("StudyGenExample").IsEnabled = true;
            }
        }

        void UpdateStudyIpa(VocabEntry entry)
        {
            var label = Part<TextBlock>(studyMode == StudyModeKind.Spelling ? "StudySpellIpa" : "StudyHeroIpa");
            string updated = entry.DisplayIpa();
            if (String.IsNullOrWhiteSpace(updated) || label.Text == updated) return;
            if(studyInstrument!=null && studyMode!=StudyModeKind.Spelling){
                ((StackPanel)label.Parent).Margin=new Thickness(34,0,0,0);
                var speaker=Part<Button>("StudySpeakBtn");
                speaker.BeginAnimation(OpacityProperty,WorkspaceMotion?Transition(.15,1,190):null);
            }
            label.FontFamily=UiFonts.Phonetic;
            label.Text = updated;
            MoveStudyVisual(label, 0, 0, 3, .4, 1, 190);
        }

        async void GenerateStudyDictionary()
        {
            if (activeCard == null) return;
            var entry = activeCard.Entry;
            var profile = preferences.Active;
            if (profile == null || !profile.HasCredentials()) { SetStudyExampleStatus(ApiHint()); return; }
            CancelStudyAi();
            var op = new CancellationTokenSource();
            studyAiOp = op;
            var btn = Part<Button>("StudyGenDict");
            btn.IsEnabled = false;
            BeginStudyGeneration("正在补全释义…");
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
                    UpdateStudyIpa(entry);
                    PopulateStudyMeaning(entry, true);
                    SetStudyExampleStatus(null);
                }
                else SetStudyExampleStatus("未获取到词典释义");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!op.IsCancellationRequested) SetStudyExampleStatus("补全失败：" + ex.Message); }
            finally { if (studyAiOp == op) { studyAiOp = null; btn.IsEnabled = true; } }
        }

        async void GenerateStudyExample()
        {
            if (activeCard == null) return;
            var entry = activeCard.Entry;
            var profile = preferences.Active;
            if (profile == null || !profile.HasCredentials()) { SetStudyExampleStatus(ApiHint()); return; }
            CancelStudyAi();
            var op = new CancellationTokenSource();
            studyAiOp = op;
            var btn = Part<Button>("StudyGenExample");
            btn.IsEnabled = false;
            BeginStudyGeneration("正在生成例句…");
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
                    SetStudyExampleStatus(null);
                    RenderStudyContext(entry, false, true);
                }
                else SetStudyExampleStatus("未生成例句，可以重试");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!op.IsCancellationRequested) SetStudyExampleStatus("生成失败：" + ex.Message); }
            finally { if (studyAiOp == op) { studyAiOp = null; btn.IsEnabled = true; } }
        }

        /* ==================== 3. Vocab Book Management ==================== */
        void OpenVocabBook()
        {
            ShowStudySubpage("StudyVocab", DepthShift);
            ShowVocabForm(null);
            expandedVocabKey = null;
            vocabSnapshot=null;
            RefreshVocabList();
        }

        string vocabForm;
        void ToggleAddWordBox(){ToggleVocabForm("AddWordBox");}
        void ToggleBatchImportBox(){ToggleVocabForm("BatchImportBox");}
        void ToggleVocabForm(string target)
        {
            bool close=vocabForm==target;
            ShowVocabForm(close?null:target);
            UiSound.Cue(this,close?"close":"open");
        }
        void ShowVocabForm(string name)
        {
            vocabForm=name;
            bool adding=name=="AddWordBox", importing=name=="BatchImportBox";
            Part<Border>("AddWordBox").Visibility=adding?Visibility.Visible:Visibility.Collapsed;
            Part<Border>("BatchImportBox").Visibility=importing?Visibility.Visible:Visibility.Collapsed;
            Part<Button>("ToggleAddWord").Content=adding?"收起":"＋ 添词";
            Part<Button>("ToggleBatchImport").Content=importing?"收起导入":"批量导入";
            FitVocabForms();
            if(name==null)return;
            Part<ScrollViewer>("VocabFormScroll").ScrollToTop();
            if(!RhineActive)RevealWorkspace(Part<Border>(name),0,-6);
            Part<TextBox>(adding?"AddWordInput":"BatchImportInput").Focus();
        }
        void FitVocabForms()
        {
            var scroll=Part<ScrollViewer>("VocabFormScroll");
            var panel=Part<Grid>("StudyVocab");
            bool small=panel.ActualWidth<400;
            Part<TextBlock>("VocabTitle").FontSize=small?22:29;
            foreach(var name in new[]{"ToggleAddWord","ToggleBatchImport","ExportVocabCsv"}){
                var btn=Part<Button>(name);
                btn.FontSize=small?13:14;
                btn.Padding=small?new Thickness(7,5,7,5):new Thickness(11,6,11,6);
            }
            bool compact=vocabForm!=null && panel.ActualHeight<450;
            scroll.Visibility=vocabForm==null?Visibility.Collapsed:Visibility.Visible;
            Grid.SetRow(scroll,compact?3:1);
            Part<StackPanel>("VocabFilters").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            Part<Border>("VocabResults").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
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
            UiSound.Cue(this,"save");
            wBox.Clear(); mBox.Clear(); cBox.Clear();
            hint.Text = "已存入「" + w + "」（" + m + "）。";
            wBox.Focus();
            RefreshVocabList();
        }

        void RefreshVocabList()
        {
            vocabSearchDelay.Stop();
            var all = vocabSnapshot ?? (vocabSnapshot=VocabStore.Local.All());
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
                    MatchesSearch(w.ExampleEn,query) || MatchesSearch(w.ExampleZh,query) || MatchesSearch(w.Context,query) ||
                    (w.Senses != null && w.Senses.Any(s => s != null && s.Meaning != null && s.Meaning.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)));
            }

            if (vocabSortMode == 1) filtered = filtered.OrderBy(w => w.Mastered ? 1 : 0).ThenBy(w => w.RetentionPercent(now)).ThenBy(w => w.DueAt);
            else if (vocabSortMode == 2) filtered = filtered.OrderBy(w => w.Word, StringComparer.OrdinalIgnoreCase);
            // All() already returns newest first.

            var items = filtered.ToArray();
            Part<TextBlock>("VocabTotalLabel").Text = "共 " + all.Length + " 词" + (items.Length != all.Length ? " · 当前显示 " + items.Length + " 词" : "");

            vocabViewport.Timestamp=now;
            vocabViewport.ItemsSource=items;
            var empty = Part<TextBlock>("VocabListEmpty");
            if (items.Length == 0) { empty.Text = all.Length == 0 ? "还没有收藏任何单词" : "没有符合筛选条件的单词"; return; }
            empty.Text = "";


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
            var head = new WrapPanel();
            head.Children.Add(new TextBlock { Text = entry.Word, TextWrapping=TextWrapping.Wrap, FontSize = 15.5, FontWeight = FontWeights.SemiBold, Foreground = (Brush)view.FindResource("Ink") });
            string ipa = entry.DisplayIpa();
            if (!String.IsNullOrEmpty(ipa))
                head.Children.Add(new TextBlock { Text = ipa, FontFamily = UiFonts.Phonetic, FontSize = 12.5, Foreground = Muted, Margin = new Thickness(8, 2, 0, 0) });
            info.Children.Add(head);
            string meaning = entry.PrimaryMeaning();
            if (!String.IsNullOrEmpty(meaning))
            {
                var value = new TextBlock { FontSize = 13, Foreground = (Brush)view.FindResource("Ink"), Opacity = 0.85, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
                MarkdownDocument.AddInlines(value.Inlines, meaning, Accent);
                info.Children.Add(value);
            }
            string ctx = !String.IsNullOrWhiteSpace(entry.ExampleEn) ? entry.ExampleEn : entry.Context;
            if (!String.IsNullOrWhiteSpace(ctx))
            {
                var example = new TextBlock { FontSize = 12, Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
                MarkdownDocument.AddInlines(example.Inlines, ctx, Muted);
                info.Children.Add(example);
            }
            row.Children.Add(info);
            // Dock the action strip below long words when the list is narrow.
            row.SizeChanged+=delegate(object sender,SizeChangedEventArgs e){
                if(!e.WidthChanged)return;
                var edge=e.NewSize.Width<430?Dock.Bottom:Dock.Right;
                if(DockPanel.GetDock(tools)==edge)return;
                DockPanel.SetDock(tools,edge);
                tools.HorizontalAlignment=edge==Dock.Bottom?HorizontalAlignment.Left:HorizontalAlignment.Center;
                tools.Margin=edge==Dock.Bottom?new Thickness(0,5,0,0):new Thickness();
            };

            row.MouseLeftButtonUp += delegate {
                ToggleVocabEditor(entry.Key);
            };
            outer.Children.Add(row);

            if (isExpanded) outer.Children.Add(BuildVocabInlineEditor(entry, now));

            return new Border
            {
                Child = outer,
                BorderBrush = divider ? Frozen(Color.FromRgb(226, 238, 231)) : Brushes.Transparent,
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
            var ipaBox = new TextBox { Text = entry.Ipa ?? "", FontFamily = UiFonts.Phonetic, ToolTip = "音标（如 /.../）" };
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
            closeBtn.Click += delegate { ToggleVocabEditor(entry.Key); };
            actions.Children.Add(saveBtn);
            actions.Children.Add(closeBtn);
            stack.Children.Add(actions);

            var card = new Border
            {
                Child = stack,
                Background = StudySoftRowBg,
                BorderBrush = Frozen(Color.FromRgb(210, 228, 218)),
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
            WireSwitch(check);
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
                BorderBrush = divider ? Frozen(Color.FromRgb(226, 238, 231)) : Brushes.Transparent,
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
                StartStudySession(StudyModeKind.Flashcard, false);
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
            string activeId = WordbookStore.Local.ActivePlanId();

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

        bool TryChangeWordbookPlan(Action change)
        {
            try { change(); return true; }
            catch (IOException ex) { Part<TextBlock>("StudyBooksHint").Text = "未能保存词书计划变更。" + ex.Message; }
            catch (UnauthorizedAccessException) { Part<TextBlock>("StudyBooksHint").Text = "无法写入词书计划，请检查文件权限。"; }
            catch (InvalidOperationException ex) { Part<TextBlock>("StudyBooksHint").Text = ex.Message; }
            return false;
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
                    TryChangeWordbookPlan(() => WordbookStore.Local.DeletePlanPermanently(plan.Id));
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
                    if (isActive || TryChangeWordbookPlan(() => WordbookStore.Local.ActivatePlan(plan.Id)))
                        StartStudySession(StudyModeKind.Flashcard, false);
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
            barGrid.Children.Add(new Border { Background = Frozen(Color.FromRgb(225, 238, 230)), CornerRadius = new CornerRadius(2.5) });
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
                BorderBrush = divider ? Frozen(Color.FromRgb(226, 238, 231)) : Brushes.Transparent,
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
            if (e.Key == Key.Escape && !e.IsRepeat)
            {
                if(studyPage=="StudyDashboard" && Part<Grid>("PracticeLayer").IsVisible){
                    if(!Part<Grid>("PracticeLayer").IsHitTestVisible)return true;
                    TogglePracticeOptions();e.Handled=true;return true;
                }
                if (StudySessionOpen || StudyVocabOpen || StudySummaryOpen || StudyBooksOpen) ExitStudyToDashboard();
                else CloseStudy();
                e.Handled = true;
                return true;
            }
            if (!StudySessionOpen || activeCard == null) return false;
            if (changingStudyCard)
            {
                e.Handled = true;
                return true;
            }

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

            bool submit = e.Key == Key.Enter || e.Key == Key.Space;
            if (submit && Keyboard.FocusedElement is Button) return false;
            int number = e.Key >= Key.D1 && e.Key <= Key.D4 ? e.Key - Key.D1 + 1
                : e.Key >= Key.NumPad1 && e.Key <= Key.NumPad4 ? e.Key - Key.NumPad1 + 1 : 0;
            if (e.IsRepeat && (submit || number > 0 || e.Key == Key.Z || e.Key == Key.R || e.Key == Key.S))
            {
                e.Handled = true;
                return true;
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

            if (Keyboard.Modifiers != ModifierKeys.None) return false;
            if (studyRevealed && (number > 0 && !ExtraPractice || submit))
            {
                GradeStudyCard(number > 0 ? number : 3);
                e.Handled = true;
                return true;
            }
            if (studyMode == StudyModeKind.Quiz && !studyRevealed && number > 0)
            {
                PickQuizOption(number - 1);
                e.Handled = true;
                return true;
            }
            if (studyMode == StudyModeKind.Flashcard && !studyRevealed && submit)
            {
                RevealStudyCard(false);
                e.Handled = true;
                return true;
            }
            return false;
        }
    }
}
