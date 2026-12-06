using System;
using System.Linq;
using System.Windows.Documents;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        TextBlock practiceLabel,practicePrompt,compactStatus;
        Span scoredLine,scoredIpa;
        readonly SolidColorBrush practiceRed=LiveInk(),practiceAmber=LiveInk();
        CancellationTokenSource recording,practiceJob;
        Task captureStopped;
        bool compactPractice,waitingToPlay;
        string practiceText;
        WordSurface translationWords;
        PronunciationPractice.Feedback lastScore;
        enum PracticePhase { Idle, Preparing, Recording, Scoring }
        PracticePhase practicePhase;

        void AddPractice()
        {
            var panel=new StackPanel();
            practiceLabel=Label(12);
            practiceLabel.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : primaryInk;
            practiceLabel.Margin=new Thickness(1,6,0,0);
            practiceLabel.Visibility=Visibility.Collapsed;
            compactStatus=Label(12);
            compactStatus.Width=44;compactStatus.Height=18;
            compactStatus.Padding=new Thickness(3,0,0,0);
            compactStatus.VerticalAlignment=VerticalAlignment.Center;
            compactStatus.TextWrapping=TextWrapping.NoWrap;
            compactStatus.Visibility=Visibility.Collapsed;
            double bleed=BubblePanel.InkBleed;
            practicePrompt=Label(14);
            practicePrompt.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : secondaryInk;
            practicePrompt.Margin=new Thickness(bleed+1,bleed+3,bleed,bleed);
            practicePrompt.Visibility=Visibility.Collapsed;
            var practicePromptScroll=new ScrollViewer { Content=practicePrompt,Template=scrollTemplate,MaxHeight=175,
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
            practicePromptScroll.SetBinding(VisibilityProperty,new System.Windows.Data.Binding("Visibility"){Source=practicePrompt});
            panel.Children.Add(practicePromptScroll);panel.Children.Add(practiceLabel);
            Grid.SetRow(panel,1);Grid.SetColumnSpan(panel,2);layout.Children.Add(panel);
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape && practiceJob!=null){CancelPractice(false);e.Handled=true;}
            };
            IsVisibleChanged+=delegate {if(!IsVisible)CancelPractice();};
        }
        void UpdatePractice()
        {
            practiceText=PronunciationPractice.EnglishText(reading);
            compactPractice=PronunciationPractice.IsCompact(practiceText);
        }
        void PracticeStatus(string message,string detail=null,int? score=null)
        {
            bool previous=compactStatus.Visibility==Visibility.Visible;
            bool show=!String.IsNullOrEmpty(message);
            var label=compactPractice ? compactStatus : practiceLabel;
            practiceLabel.Visibility=show && !compactPractice ? Visibility.Visible : Visibility.Collapsed;
            compactStatus.Visibility=show && compactPractice ? Visibility.Visible : Visibility.Collapsed;
            label.Text=message;
            label.ToolTip=detail;
            System.Windows.Automation.AutomationProperties.SetHelpText(label,detail??"");
            label.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush :
                score<50 ? practiceRed : score<80 ? practiceAmber : primaryInk;
            label.FontWeight=score.HasValue ? FontWeights.SemiBold : FontWeights.Normal;
            if(previous!=(compactStatus.Visibility==Visibility.Visible))
            {
                phonetic.Visibility=compactStatus.Visibility==Visibility.Visible || scoredIpa!=null ||
                    !String.IsNullOrWhiteSpace(phoneticRun.Text) ? Visibility.Visible : Visibility.Collapsed;
                PlaceSummaryActions();
                UpdateHoverActions();
            }
        }
        static void ReplaceInline(TextBlock owner,Inline before,Inline after)
        {
            owner.Inlines.InsertBefore(before,after);
            owner.Inlines.Remove(before);
        }
        void RestorePracticeText()
        {
            if(scoredLine!=null)
            {
                translationWords.Reset();
                ReplaceInline(line,scoredLine,translationRun);
                translationWords.SelectableText=translationRun;
                scoredLine=null;
            }
            if(scoredIpa!=null)
            {
                ReplaceInline(phonetic,scoredIpa,phoneticRun);
                scoredIpa=null;
            }
            phonetic.Visibility=String.IsNullOrWhiteSpace(phoneticRun.Text) && compactStatus.Visibility!=Visibility.Visible ?
                Visibility.Collapsed : Visibility.Visible;
        }
        void RenderPracticeText(PronunciationPractice.Feedback feedback)
        {
            RestorePracticeText();
            bool inTitle=String.Equals(translationRun.Text.Trim(),practiceText,StringComparison.OrdinalIgnoreCase);
            practicePrompt.Visibility=inTitle ? Visibility.Collapsed : Visibility.Visible;
            practicePrompt.Text=inTitle ? "" : practiceText;
            bool englishIpa=reading.SecondLanguage=="en" && String.Equals(reading.StudyText==null ? null : reading.StudyText.Trim(),
                practiceText,StringComparison.OrdinalIgnoreCase);
            if(englishIpa && !compactPractice)
                phonetic.Visibility=Visibility.Collapsed;
            if(feedback==null)return;
            var notes=feedback.notes;
            if(notes==null || notes.Length==0)return;
            Brush red=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : practiceRed;
            Brush amber=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : practiceAmber;
            if(compactPractice && notes.All(n=>n.phones!=null))
            {
                if(englishIpa && !String.IsNullOrWhiteSpace(phoneticRun.Text) &&
                    notes.All(n=>!n.omitted && n.phones.All(p=>p.level==0)))return;
                scoredIpa=PracticeWord.Transcription(notes,red,amber);
                ReplaceInline(phonetic,phoneticRun,scoredIpa);
                phonetic.Visibility=Visibility.Visible;
                return;
            }
            var label=inTitle ? line : practicePrompt;
            string sentence=inTitle ? translationRun.Text : practiceText;
            int leading=sentence.Length-sentence.TrimStart().Length;
            var content=new Span();
            int cursor=0;
            double limit=Math.Max(80,body.MaxWidth-layout.Margin.Left-layout.Margin.Right-
                (inTitle ? close.Width+moreButton.Width+line.Padding.Right+2*BubblePanel.InkBleed+8 : 0));
            foreach(var note in notes)
            {
                int start=leading+note.start;
                if(String.IsNullOrEmpty(note.text) || start<cursor || start>sentence.Length-note.text.Length ||
                    String.Compare(sentence,start,note.text,0,note.text.Length,StringComparison.OrdinalIgnoreCase)!=0 ||
                    (!note.omitted && note.phones==null))continue;
                if(start>cursor)content.Inlines.Add(new Run(sentence.Substring(cursor,start-cursor)));
                content.Inlines.Add(new PracticeWord(note,sentence,start,label,red,amber,phonetic.Foreground,limit).Slot);
                cursor=start+note.text.Length;
            }
            if(cursor==0)return;
            if(cursor<sentence.Length)content.Inlines.Add(new Run(sentence.Substring(cursor)));
            if(inTitle)
            {
                translationWords.Reset();
                ReplaceInline(line,translationRun,content);
                translationWords.SelectableText=scoredLine=content;
            }
            else
            {
                practicePrompt.Inlines.Clear();
                practicePrompt.Inlines.Add(content);
            }
        }
        void DisplayScore(PronunciationPractice.Feedback feedback)
        {
            lastScore=feedback.error==null?feedback:null;
            PracticeStatus(feedback.ShortLabel(),feedback.error==null ? null : feedback.Label(),
                feedback.error==null ? (int?)feedback.score : null);
            RenderPracticeText(lastScore);
            PlaceSummaryActions();
        }
        void SetPracticePhase(PracticePhase phase)
        {
            practicePhase=phase;
            if(phase==PracticePhase.Preparing)PracticeStatus("准备中");
            else if(phase==PracticePhase.Recording)PracticeStatus("聆听中");
            else if(phase==PracticePhase.Scoring)PracticeStatus("打分中");
            if(phase==PracticePhase.Idle)compactPracticeAnchor=System.Drawing.Rectangle.Empty;
            if(phase==PracticePhase.Preparing)BeginStartupRing();
            else if(phase!=PracticePhase.Recording)EndStartupRing();
            UpdateMenuActions();
        }
        void TogglePractice()
        {
            if(practiceJob==null){BeginPractice();return;}
            if(practiceJob.IsCancellationRequested)return;
            if(practicePhase==PracticePhase.Recording)recording.Cancel();
            else CancelPractice(false);
        }
        async Task PlayReference()
        {
            var source=reading;
            if(source==null || waitingToPlay)return;
            var stopped=captureStopped;
            if(stopped!=null)
            {
                waitingToPlay=true;
                try
                {
                    if(practicePhase==PracticePhase.Recording && recording!=null)recording.Cancel();
                    else CancelPractice(false);
                    await stopped;
                }
                finally {waitingToPlay=false;}
                if(closing || !IsVisible || source!=reading || captureStopped!=null)return;
            }
            string error=await speech.Toggle(source,this);
            if(error!=null && source==reading && !closing)ActionNotice(error);
        }
        async void BeginPractice()
        {
            if(closing || practiceJob!=null || practiceText==null)return;
            if(practiceText.Length>950){PracticeStatus("太长了","请选一句较短的英文跟读。");return;}
            string text=practiceText,ipa=PronunciationPractice.ChosenIpa(reading,text),readings=reading.Result.readings;
            using(var operation=new CancellationTokenSource())
            using(var finish=new CancellationTokenSource())
            {
                practiceJob=operation;recording=finish;
                try
                {
                    speech.Stop();
                    compactPracticeAnchor=actionBounds;
                    practiceLabel.MaxWidth=Math.Max(120,layout.ActualWidth);
                    practiceLabel.MinHeight=18;
                    if(lastScore==null)RenderPracticeText(null);
                    SetPracticePhase(PracticePhase.Preparing);
                    Action ready=()=>Dispatcher.BeginInvoke(new Action(delegate {
                        if(practiceJob!=operation || operation.IsCancellationRequested || practicePhase!=PracticePhase.Preparing)return;
                        SetPracticePhase(PracticePhase.Recording);
                    }));
                    var released=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    captureStopped=released.Task;
                    byte[] pcm;
                    try {pcm=await Task.Run(()=>PracticeRecorder.Capture(finish.Token,operation.Token,ready));}
                    finally {captureStopped=null;released.TrySetResult(true);}
                    if(operation.IsCancellationRequested)return;
                    recording=null;
                    if(pcm.Length==0){DisplayScore(new PronunciationPractice.Feedback {error="short"});return;}
                    SetPracticePhase(PracticePhase.Scoring);
                    Action<string> status=message=>Dispatcher.BeginInvoke(new Action(delegate {
                        if(practiceJob!=operation || operation.IsCancellationRequested || closing)return;
                        practiceNotice=message;
                        if(message!=null)practiceButton.ToolTip=message;
                        if(message!=null && message.StartsWith("首次下载",StringComparison.Ordinal))
                            PracticeStatus("下载中",message);
                        else PracticeStatus("打分中",message);
                    }));
                    var feedback=await Task.Run(()=>PronunciationPractice.Score(text,ipa,readings,pcm,status,operation.Token));
                    if(!operation.IsCancellationRequested)DisplayScore(feedback);
                }
                catch(OperationCanceledException){if(practiceJob==operation && lastScore!=null && reading!=null)DisplayScore(lastScore); }
                catch(Exception ex){if(!operation.IsCancellationRequested){lastScore=null;RenderPracticeText(null);PracticeStatus("请重试",ex.Message); }}
                finally
                {
                    if(practiceJob==operation){practiceLabel.Opacity=1;practiceNotice=null;practiceJob=recording=null;SetPracticePhase(PracticePhase.Idle);}
                }
            }
        }
        void CancelPractice(bool reset=true)
        {
            var operation=practiceJob;
            if(operation!=null)operation.Cancel();
            if(!reset && lastScore!=null){DisplayScore(lastScore);return;}
            lastScore=null;RestorePracticeText();
            practiceLabel.MinHeight=0;
            practicePrompt.Text=null;practicePrompt.Visibility=Visibility.Collapsed;
            PracticeStatus(null);
            SetPracticePhase(PracticePhase.Idle);
        }
    }
}
