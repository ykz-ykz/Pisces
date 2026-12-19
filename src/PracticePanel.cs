using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        PracticeOptions practice=new PracticeOptions();
        StudyJourney journey;
        StudySessionCard[] retryWords=new StudySessionCard[0];
        StudyModeKind originMode;
        bool usedHint,answerRight;
        bool ExtraPractice {get{return journey!=null && journey.Extra;}}
        int SpellCue {get{return journey==null?2:journey.Options.Cue;}}
        static readonly string[] PracticeNames={"轻量","标准","深度","自定义"};
        static readonly string[] PracticeNotes={
            "专注看词回忆，没记住的词会在本轮结束前再出现。",
            "薄弱词加练选义和拼写，每组再抽查一个熟词。",
            "每个词都练习回忆、选义和拼写。",
            "先看词回忆，再按你的选择练习选义和拼写。",
            "重点抽查会练习薄弱词，并从每组再选一个熟词。"
        };
        static readonly string[] CueNames={"语境拼写","看义拼写","听音拼写"};

        StudySessionCard[] WeakPracticeCards(int bit,VocabEntry[] all,StudyPlan plan)
        {
            var keys=VocabStore.Local.WeakKeys(bit);
            if(keys.Length==0)return new StudySessionCard[0];
            var selected=new System.Collections.Generic.HashSet<string>(keys);
            var result=all.Where(e=>selected.Remove(e.Key)).Select(e=>new StudySessionCard{
                Entry=e.Clone(),IsStarred=true,PlanId=plan!=null && plan.Includes(e.Key)?plan.Id:null
            }).ToList();
            if(plan!=null && plan.Progress!=null)
                foreach(var key in selected){
                    VocabEntry word;
                    if(plan.Progress.TryGetValue(key,out word) && word!=null)
                        result.Add(new StudySessionCard{Entry=word.Clone(),PlanId=plan.Id});
                }
            return result.ToArray();
        }
        void ShowWeakPractice(VocabEntry[] all,StudyPlan plan)
        {
            foreach(int skill in new[]{StudyJourney.Writing,StudyJourney.Listening}){
                bool audio=skill==StudyJourney.Listening;
                var button=Part<Button>(audio?"ReviewListening":"ReviewWriting");
                int count=WeakPracticeCards(skill,all,plan).Length;
                button.Visibility=count==0?Visibility.Collapsed:Visibility.Visible;
                button.Content=(audio?"听写补练  ":"拼写补练  ")+count+"  ›";
                button.ToolTip="上次拼错或用过提示的词，独立拼对后移除";
            }
        }
        void StartWeakPractice(int skill)
        {
            var cards=WeakPracticeCards(skill,VocabStore.Local.All(),WordbookStore.Local.ActivePlan()).Take(20).ToArray();
            if(cards.Length==0){RefreshStudyDashboard();return;}
            var options=practice.Copy();
            options.Cue=skill==StudyJourney.Listening?2:practice.Cue==2?0:practice.Cue;
            LaunchQueue(cards,StudyModeKind.Spelling,false,new StudyJourney(cards,options,VocabStore.Local,true));
        }
        void ContinueStudy()
        {
            if(!StudySummaryOpen)return;
            if(journey==null || !journey.PracticeOnly){
                StartStudySession(originMode,studyIncludeAll);
                return;
            }
            // Repeating a writing drill must not start a new graded session or change its cue.
            var cards=journey.Answers.Where(a=>a.Step.Stage==LessonStage.Spell).Select(a=>a.Step.Card).ToArray();
            LaunchQueue(cards,StudyModeKind.Spelling,false,new StudyJourney(cards,journey.Options,VocabStore.Local,true));
        }
        // Keep a single unfinished round in memory. Its answers were already saved;
        // never replay grades or restore old undo snapshots over later edits.
        sealed class LessonBookmark
        {
            internal StudyJourney Route;
            internal DateTime Day;
            internal string Plan, Draft;
            internal bool Revealed, Hint;
            internal string[] Choices;
            internal int Pick, Correct, Caret;
            internal StudyModeKind Mode;
        }
        LessonBookmark bookmark;
        DateTime lessonDay;
        string lessonPlan;
        int pickedChoice;
        void PauseLesson()
        {
            if(!StudySessionOpen || journey==null || journey.Current==null)return;
            var draft=Part<TextBox>("StudySpellInput");
            bool onScreen=!changingStudyCard && activeCard==journey.Current.Card;
            bookmark=new LessonBookmark {
                Route=journey,Day=lessonDay,Plan=lessonPlan,Mode=originMode,
                Revealed=onScreen && studyRevealed,Hint=onScreen && usedHint,
                Draft=onScreen && journey.SpellingNow?draft.Text:"",Caret=draft.CaretIndex,
                Choices=onScreen && studyMode==StudyModeKind.Quiz?quizChoices:null,
                Pick=pickedChoice,Correct=quizCorrectIndex
            };
            Part<ScrollViewer>("StudyDashScroll").ScrollToTop();
        }
        bool ShowBookmark(StudyPlan plan)
        {
            var panel=Part<Border>("PausedLesson");
            string id=plan==null?null:plan.Id;
            if(bookmark!=null && (bookmark.Day!=DateTime.Today || bookmark.Plan!=id || !bookmark.Route.CanResume(id)))bookmark=null;
            panel.Visibility=bookmark==null?Visibility.Collapsed:Visibility.Visible;
            if(bookmark==null)return false;
            var route=bookmark.Route;
            Part<TextBlock>("ResumeTitle").Text=StageLabel(route)+"   "+route.Position+" / "+route.StageTotal;
            Part<TextBlock>("ResumeDetail").Text=route.SpellingNow && bookmark.Draft.Length>0?"已保留拼写草稿":"本轮共 "+route.Total+" 词";
            return true;
        }
        void ResumeLesson()
        {
            if(!ShowBookmark(WordbookStore.Local.ActivePlan()))return;
            var saved=bookmark;
            LaunchQueue(new StudySessionCard[0],saved.Mode,false,saved.Route,saved);
        }
        void WirePractice()
        {
            try{practice=VocabStore.Local.PracticeSettings();}
            catch(StudyStorageException ex){status.Text=ex.Message;}
            var names=new[]{"PracticeMode","PracticeGroup","PracticeQuiz","PracticeSpell","PracticeCue"};
            Part<TextBlock>("PracticeNoteMeasure").Text=PracticeNotes.OrderByDescending(n=>n.Length).First();
            int[] values={practice.Mode,practice.Group/5-1,practice.Choices,practice.Spelling,practice.Cue};
            for(int i=0;i<names.Length;i++){
                var picker=Part<ListBox>(names[i]);
                for(int col=0;col<picker.Items.Count;col++)Grid.SetColumn((ListBoxItem)picker.Items[col],col);
                picker.SelectedIndex=values[i];

                picker.SelectionChanged+=delegate(object sender,SelectionChangedEventArgs e) {
                    if(picker.SelectedIndex<0){
                        if(e.RemovedItems.Count>0)picker.SelectedItem=e.RemovedItems[0];
                        return;
                    }
                    var next=new PracticeOptions{
                        Mode=Part<ListBox>("PracticeMode").SelectedIndex,
                        Group=(Part<ListBox>("PracticeGroup").SelectedIndex+1)*5,
                        Choices=Part<ListBox>("PracticeQuiz").SelectedIndex,
                        Spelling=Part<ListBox>("PracticeSpell").SelectedIndex,
                        Cue=Part<ListBox>("PracticeCue").SelectedIndex
                    };
                    if(!next.Valid)return;
                    VocabStore.Local.SavePracticeSettings(next);
                    practice=next;
                    var box=Part<Border>("PracticeSettingsBox");
                    bool animate=box.IsVisible && !(System.Windows.Input.InputManager.Current.MostRecentInputDevice is System.Windows.Input.KeyboardDevice);
                    UpdatePracticeOptions(animate && WorkspaceMotion);
                };
            }
            Click("ResumeLesson",ResumeLesson);
            Click("DismissLesson",delegate{bookmark=null;RefreshStudyDashboard();});
            Click("ReviewWriting",()=>StartWeakPractice(StudyJourney.Writing));
            Click("ReviewListening",()=>StartWeakPractice(StudyJourney.Listening));
            Part<Grid>("PracticeLayer").PreviewMouseLeftButtonDown+=delegate(object sender,System.Windows.Input.MouseButtonEventArgs e){
                var scroll=Part<ScrollViewer>("PracticeScroll");
                if(e.OriginalSource!=sender && (Part<Border>("PracticeSettingsBox").IsMouseOver ||
                    (scroll.ComputedVerticalScrollBarVisibility==Visibility.Visible && e.GetPosition(scroll).X>=scroll.ActualWidth-20)))return;
                TogglePracticeOptions();e.Handled=true;
            };
            Part<Grid>("PracticeLayer").SizeChanged+=delegate{
                var layer=Part<Grid>("PracticeLayer");
                bool slim=layer.ActualWidth<420;
                bool compact=layer.ActualHeight<430;
                var mode=Part<ListBox>("PracticeMode");
                mode.Tag=compact?"compact":null;
                mode.Height=compact?34:72;
                Part<Grid>("PracticeNoteArea").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
                Part<DockPanel>("PracticeCaption").Margin=new Thickness(0,0,0,compact?8:16);
                double top=Math.Max(0,Math.Min(75,layer.ActualHeight-430))+.36*Math.Max(0,layer.ActualHeight-560);
                Part<ScrollViewer>("PracticeScroll").Margin=new Thickness(0,Math.Round(top),0,0);
                Part<Border>("PracticeSettingsBox").Padding=compact?new Thickness(12,9,12,10):slim?new Thickness(12):new Thickness(23,19,23,23);
                foreach(var name in new[]{"PracticeGroupSlot","PracticeQuizSlot","PracticeSpellSlot","PracticeCueSlot"}){
                    var row=Part<DockPanel>(name);
                    var label=(TextBlock)row.Children[0];
                    bool stack=layer.ActualWidth<300;
                    row.Margin=new Thickness(0,compact?7:13,0,0);
                    DockPanel.SetDock(label,stack?Dock.Top:Dock.Left);
                    label.Width=stack?double.NaN:slim?62:90;
                    label.FontSize=slim?12:13;
                    label.Margin=new Thickness(0,0,0,stack?4:0);
                    ((ListBox)row.Children[1]).FontSize=slim?12:13;
                    ((ListBox)row.Children[1]).Height=compact?32:37;
                }
            };
            Click("PracticeToggle",TogglePracticeOptions);
            Click("PracticeDone",TogglePracticeOptions);
            Click("PracticeNext",()=>GradeStudyCard(3));
            Click("PracticeRetry",delegate{
                if(!StudySummaryOpen || retryWords.Length==0)return;
                LaunchQueue(retryWords,StudyModeKind.Spelling,false,new StudyJourney(retryWords,journey.Options,VocabStore.Local,true));
            });
            UpdatePracticeOptions();
        }
        void TogglePracticeOptions()
        {
            var overlay=Part<Grid>("PracticeLayer");
            var page=Part<ScrollViewer>("StudyDashScroll");
            bool show=overlay.Visibility!=Visibility.Visible;
            UiSound.Cue(this,show?"open":"close");
            if(show){
                overlay.Visibility=Visibility.Visible;
                overlay.IsHitTestVisible=true;
                page.IsHitTestVisible=false;
                System.Windows.Input.KeyboardNavigation.SetTabNavigation(page,System.Windows.Input.KeyboardNavigationMode.None);
                Part<ScrollViewer>("PracticeScroll").ScrollToTop();
                MoveStudyVisual(page,0,0,0,page.Opacity,.23,165);
                MoveStudyVisual(overlay,0,0,7,0,1,200);
                Part<Button>("PracticeDone").Focus();
            }else{
                overlay.IsHitTestVisible=false;
                MoveStudyVisual(page,0,0,0,page.Opacity,1,150);
                MoveStudyVisual(overlay,0,0,0,overlay.Opacity,0,125,delegate{
                    overlay.Visibility=Visibility.Collapsed;
                    page.IsHitTestVisible=true;
                    System.Windows.Input.KeyboardNavigation.SetTabNavigation(page,System.Windows.Input.KeyboardNavigationMode.Continue);
                    if(page.IsVisible)Part<Button>("PracticeToggle").Focus();
                });
            }
        }
        // Each stack measures its rows at full height, even while its viewport closes.
        // The next row and the bottom of the sheet follow that same moving edge.
        void ShowPracticeRows(string name,bool show,bool animate)
        {
            var frame=Part<StackPanel>(name);
            var current=frame.Tag as DoubleAnimation;
            bool opening=current!=null ? current.To>0 : frame.Visibility==Visibility.Visible;
            if(animate && opening==show)return;
            // ActualHeight includes the clipped part of a StackPanel. On reversal
            // use the animated height that the parent is allocating right now.
            double from=current!=null?frame.Height:frame.IsVisible?frame.ActualHeight:0;
            double alpha=frame.IsVisible?frame.Opacity:0;
            frame.IsHitTestVisible=show;
            System.Windows.Input.KeyboardNavigation.SetTabNavigation(frame,show?
                System.Windows.Input.KeyboardNavigationMode.Continue:System.Windows.Input.KeyboardNavigationMode.None);
            Action finish=delegate{
                frame.Tag=null;
                frame.Visibility=show?Visibility.Visible:Visibility.Collapsed;
                frame.Height=double.NaN;
                frame.Opacity=1;
                frame.BeginAnimation(HeightProperty,null);
                frame.BeginAnimation(OpacityProperty,null);
            };
            var host=(FrameworkElement)frame.Parent;
            if(!animate || host.ActualWidth<=0){finish();return;}
            frame.Visibility=Visibility.Visible;
            double to=0;
            if(show)foreach(FrameworkElement row in frame.Children){
                row.Measure(new Size(host.ActualWidth,double.PositiveInfinity));
                to+=row.DesiredSize.Height;
            }
            if(Math.Abs(to-from)<.5){finish();return;}
            var travel=Transition(from,to,190);
            var fade=Transition(alpha,show?1:0,190);
            travel.EasingFunction=fade.EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut};
            travel.FillBehavior=fade.FillBehavior=FillBehavior.HoldEnd;
            frame.Tag=travel;
            travel.Completed+=delegate{if(frame.Tag==travel)finish();};
            frame.Height=from;
            frame.Opacity=alpha;
            frame.BeginAnimation(HeightProperty,travel);
            frame.BeginAnimation(OpacityProperty,fade);
        }
        void UpdatePracticeOptions(bool animate=false)
        {
            Part<TextBlock>("PracticeLabel").Text=PracticeNames[practice.Mode]+(practice.Mode==3?"":"模式");
            ShowPracticeRows("PracticeGroupFrame",practice.Mode!=0,animate);
            ShowPracticeRows("PracticeCustomFrame",practice.Mode==3,animate);
            ShowPracticeRows("PracticeCueFrame",practice.SpellScope>0,animate);
            string note=PracticeNotes[practice.Mode==3 && practice.SpellScope==1?4:practice.Mode];
            Part<TextBlock>("PracticeNote").Text=note;
            Part<Button>("PracticeToggle").ToolTip="学习方式 · "+note;
        }
        void SetJourneyCard()
        {
            var step=journey.Current;
            activeCard=step.Card;
            studyMode=journey.SpellingNow?StudyModeKind.Spelling:step.Stage==LessonStage.Meaning?StudyModeKind.Quiz:StudyModeKind.Flashcard;
        }
        static string StageLabel(StudyJourney route)
        {
            var step=route.Current;
            return step.Stage==LessonStage.Learn?(route.Options.Mode==0?"记忆":"第 "+(step.Group+1)+" 组"):
                step.Stage==LessonStage.Recall?"再回忆":step.Stage==LessonStage.Meaning?"语境选义":
                step.Stage==LessonStage.Retry?"错词回练":CueNames[route.Options.Cue];
        }
        void UpdateJourneyHeader()
        {
            string label=StageLabel(journey);
            int position=journey.Position,total=journey.StageTotal;
            int done=position-(journey.Current.Stage==LessonStage.Retry?0:1);
            var caption=Part<TextBlock>("StudyTrainingName");
            caption.Text=label;
            if(caption.Tag as string!=label)MoveStudyVisual(caption,0,0,2,.45,1,165);
            caption.Tag=label;
            Part<TextBlock>("StudyProgressText").Text=position+" / "+total;
            Part<Border>("StudyProgressPill").ToolTip=label+" · 本轮 "+journey.Total+" 词";
            SetStudyProgress(Part<Border>("StudySessionBar"),(double)(RhineActive?position:done)/total);
        }
        void ShowPracticeNext()
        {
            var next=Part<Button>("PracticeNext");
            next.Content=journey.Current.Stage==LessonStage.Recall?"回忆完成":"继续";
            Part<Grid>("StudyCardFooter").Visibility=Visibility.Visible;
            next.Visibility=Visibility.Visible;
            MoveStudyVisual(next,0,0,3,0,1,155,delay:55);
        }
        void CompletePractice()
        {
            int score=journey.Current.Stage==LessonStage.Recall?3:!answerRight?1:usedHint?2:3;
            var snap=new StudyUndoRecord{Card=activeCard,Extra=true};
            journey.Advance(score);
            studyUndo.Push(snap);
            AdvancePractice();
        }
        void AdvancePractice()
        {
            if(journey.Current==null)ShowStudySummary();
            else ChangeStudyCard(()=>PresentNextStudyCard(true));
        }
        void WritePracticeSummary()
        {
            var note=Part<TextBlock>("PracticeSummary");
            var retry=Part<Button>("PracticeRetry");
            var title=Part<TextBlock>("PracticeWeakTitle");
            var chips=Part<WrapPanel>("SummaryWordChips");
            Part<Button>("SummaryContinue").Content=journey!=null && journey.PracticeOnly?"重练本轮":"再学一轮";
            retry.Visibility=title.Visibility=note.Visibility=Visibility.Collapsed;
            retryWords=new StudySessionCard[0];
            if(journey==null)return;
            var first=journey.Answers.Where(a=>a.Step.Stage==LessonStage.Learn).ToArray();
            var spell=journey.Answers.Where(a=>a.Step.Stage==LessonStage.Spell).ToArray();
            string line=first.Length==0?"":"认识 "+first.Count(a=>a.Score>=3)+"    模糊 "+first.Count(a=>a.Score==2)+"    重学 "+first.Count(a=>a.Score==1);
            var quiz=journey.Answers.Where(a=>a.Step.Stage==LessonStage.Meaning).ToArray();
            if(quiz.Length>0)line+="\n选义正确 "+quiz.Count(a=>a.Score>=3)+" / "+quiz.Length;
            if(spell.Length>0){
                int right=spell.Count(a=>a.Score==3),hinted=spell.Count(a=>a.Score==2);
                Part<TextBlock>("SummaryAccuracy").Text=Math.Round(100.0*right/spell.Length)+"%";
                Part<TextBlock>("SummaryAccuracyLabel").Text="首次独立拼对";
                line+=(line.Length>0?"\n":"")+"独立拼对 "+right+" / "+spell.Length+(hinted>0?"    提示后拼对 "+hinted:"");
                int fixedCount=journey.Answers.Count(a=>a.Step.Stage==LessonStage.Retry && a.Score==3);
                if(fixedCount>0)line+="    回练纠正 "+fixedCount;
            }
            note.Text=line;note.LineHeight=23;note.Visibility=Visibility.Visible;
            retryWords=journey.WeakCards();
            if(retryWords.Length>0){
                retry.Visibility=title.Visibility=Visibility.Visible;
                retry.Content=(journey.Options.Cue==2?"听写":"拼写")+"巩固 "+retryWords.Length+" 词";
                chips.Children.Clear();
                foreach(var word in retryWords)
                    chips.Children.Add(new Border{CornerRadius=new CornerRadius(9),Background=StudyAmberBg,Margin=new Thickness(3),
                        Padding=new Thickness(10,5,10,5),Child=new TextBlock{Text=word.Entry.Word,Foreground=StudyAmberInk}});
            }
        }
        void SpellLine(TextBlock block,string text,bool[] errors,bool typed)
        {
            for(int i=0;i<text.Length;){
                int j=i+1;
                while(j<text.Length && errors[j]==errors[i])j++;
                var run=new Run(text.Substring(i,j-i)){Foreground=errors[i]?CardCoral:typed?CardMuted:CardGreen};
                if(errors[i])run.TextDecorations=TextDecorations.Underline;
                block.Inlines.Add(run);
                i=j;
            }
        }
    }
}
