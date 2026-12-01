using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        TextBlock practiceLabel,practicePrompt;
        CancellationTokenSource recording,practiceJob;
        string practiceText;
        enum PracticePhase { Idle, Preparing, Recording, Scoring }
        PracticePhase practicePhase;

        void AddPractice()
        {
            var panel=new StackPanel();
            practiceLabel=Label(12);
            practiceLabel.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : primaryInk;
            practiceLabel.Margin=new Thickness(1,6,0,0);
            practiceLabel.Visibility=Visibility.Collapsed;
            practicePrompt=Label(14);
            practicePrompt.Foreground=SystemParameters.HighContrast ? SystemColors.WindowTextBrush : secondaryInk;
            practicePrompt.Margin=new Thickness(1,3,0,0);
            practicePrompt.Visibility=Visibility.Collapsed;
            panel.Children.Add(practiceLabel);panel.Children.Add(practicePrompt);
            Grid.SetRow(panel,2);Grid.SetColumnSpan(panel,2);layout.Children.Add(panel);
            PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape && practiceJob!=null){CancelPractice();e.Handled=true;}
            };
            IsVisibleChanged+=delegate {if(!IsVisible)CancelPractice();};
        }
        void UpdatePractice()
        {
            practiceText=PronunciationPractice.EnglishText(reading);
        }
        void PracticeStatus(string message)
        {
            if(practiceLabel.Text==(message??"") && practiceLabel.Visibility==(String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible))return;
            practiceLabel.Text=message;
            if(!String.IsNullOrEmpty(message) && message.EndsWith("/",StringComparison.Ordinal))
            {
                int start=message.LastIndexOf(" /",StringComparison.Ordinal);
                if(start>=0)
                {
                    practiceLabel.Text=message.Substring(0,start+1);
                    practiceLabel.Inlines.Add(new System.Windows.Documents.Run(message.Substring(start+1)){FontWeight=FontWeights.SemiBold});
                }
            }
            practiceLabel.Visibility=String.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }
        void SetPracticePhase(PracticePhase phase)
        {
            practicePhase=phase;
            if(phase==PracticePhase.Preparing)BeginStartupRing();
            else if(phase!=PracticePhase.Recording)EndStartupRing();
            UpdateMenuActions();
        }
        void TogglePractice()
        {
            if(practiceJob==null){BeginPractice();return;}
            if(practiceJob.IsCancellationRequested)return;
            if(practicePhase==PracticePhase.Recording)recording.Cancel();
            else CancelPractice();
        }
        async void BeginPractice()
        {
            if(closing || practiceJob!=null || practiceText==null)return;
            if(practiceText.Length>950){PracticeStatus("请选一句较短的英文跟读。");return;}
            string text=practiceText,ipa=PronunciationPractice.ChosenIpa(reading,text),readings=reading.Result.readings;
            using(var operation=new CancellationTokenSource())
            using(var finish=new CancellationTokenSource())
            {
                practiceJob=operation;recording=finish;
                try
                {
                    speech.Stop();
                    PracticeStatus("正在准备麦克风…");
                    practicePrompt.Text=text;
                    practicePrompt.Visibility=reading.Result.Plain.Trim()==text ? Visibility.Collapsed : Visibility.Visible;
                    SetPracticePhase(PracticePhase.Preparing);
                    Action ready=()=>Dispatcher.BeginInvoke(new Action(delegate {
                        if(practiceJob!=operation || operation.IsCancellationRequested || practicePhase!=PracticePhase.Preparing)return;
                        SetPracticePhase(PracticePhase.Recording);
                        PracticeStatus("录音中 · 读完自动评分");
                    }));
                    byte[] pcm=await Task.Run(()=>PracticeRecorder.Capture(finish.Token,operation.Token,ready));
                    if(operation.IsCancellationRequested)return;
                    recording=null;
                    if(pcm.Length==0){PracticeStatus("未听到语音，点麦克风重试。");return;}
                    SetPracticePhase(PracticePhase.Scoring);
                    PracticeStatus("正在本机评分…");
                    Action<string> status=message=>Dispatcher.BeginInvoke(new Action(delegate {
                        if(practiceJob==operation && !operation.IsCancellationRequested && !closing)PracticeStatus(message);
                    }));
                    var feedback=await Task.Run(()=>PronunciationPractice.Score(text,ipa,readings,pcm,status,operation.Token));
                    if(!operation.IsCancellationRequested)PracticeStatus(feedback);
                }
                catch(OperationCanceledException){}
                catch(Exception ex){if(!operation.IsCancellationRequested)PracticeStatus(ex.Message);}
                finally
                {
                    if(practiceJob==operation){practiceJob=recording=null;SetPracticePhase(PracticePhase.Idle);}
                }
            }
        }
        void CancelPractice()
        {
            var operation=practiceJob;
            if(operation!=null)operation.Cancel();
            practicePrompt.Text=null;practicePrompt.Visibility=Visibility.Collapsed;
            PracticeStatus(null);
            SetPracticePhase(PracticePhase.Idle);
        }
    }
}
