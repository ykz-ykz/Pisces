using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        Reading workbenchReading;
        int workbenchHistoryRevision;

        void WireWorkbench()
        {
            var source=Part<TextBox>("HomeSource");
            source.TextChanged+=delegate {UpdateWorkbench();};
            source.KeyDown+=async delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    e.Handled=true;
                    await TranslateWorkbench();
                }
            };
            Click("HomeTranslate",async delegate {await TranslateWorkbench();});
            Click("HomeGrammar",async delegate {await ToggleWorkbenchGrammar();});
            Click("HomePaste",PasteWorkbench);
            Click("HomeCopy",delegate {
                if(WorkbenchMatchesInput && workbenchReading.Result!=null)
                    SetWorkbenchFeedback(CopyText(workbenchReading.Result.Plain));
            });
            Click("HomeDetail",delegate {
                if(!WorkbenchMatchesInput || workbenchReading.Result==null)return;
                ReplaceReading(workbenchReading);
                ShowReader();
            });
            Click("HomeAllRecent",OpenRecent);
            Click("HeaderRecent",OpenRecent);
            Part<Grid>("WorkbenchPair").SizeChanged+=delegate {FitWorkbenchPair();};

            var home=Part<Grid>("Home");
            home.IsVisibleChanged+=delegate {
                if(home.IsVisible)
                {
                    RecentStore.Local.Changed+=WorkbenchHistoryChanged;
                    RefreshWorkbenchHistory();
                }
                else
                {
                    RecentStore.Local.Changed-=WorkbenchHistoryChanged;
                    workbenchHistoryRevision++;
                }
            };
            WireTranslationCommands();
        }

        void FitWorkbenchPair()
        {
            var pair=Part<Grid>("WorkbenchPair");
            var result=Part<Border>("WorkbenchResultPane");
            bool stack=pair.ActualWidth<385;
            if((Grid.GetRow(result)==1)==stack)return;
            Grid.SetColumnSpan(Part<StackPanel>("WorkbenchSourcePane"),stack ? 2 : 1);
            Grid.SetRow(result,stack ? 1 : 0);
            Grid.SetColumn(result,stack ? 0 : 1);
            Grid.SetColumnSpan(result,stack ? 2 : 1);
            result.BorderThickness=stack ? new Thickness(0,1,0,0) : new Thickness(1,0,0,0);
            result.CornerRadius=stack ? new CornerRadius(0,0,13,13) : new CornerRadius(0,13,13,0);
        }

        bool WorkbenchMatchesInput
        {
            get {return workbenchReading!=null && workbenchReading.Selection==Part<TextBox>("HomeSource").Text.Trim();}
        }

        async Task TranslateWorkbench()
        {
            string text=Part<TextBox>("HomeSource").Text.Trim();
            if(text.Length==0 || (workbenchReading!=null && requests.ContainsKey(workbenchReading)))return;
            var next=new Reading { Selection=text, Before="", After="", Model=preferences.ActiveRoute,
                FirstLanguage=preferences.FirstLanguage, SecondLanguage=preferences.SecondLanguage, UsageActivity="工作台翻译" };
            if(next.Layout.Cells.Count==0)
            {
                SetWorkbenchFeedback("请输入要翻译的文字。");
                return;
            }
            workbenchReading=next;
            CloseWorkbenchGrammar();
            UpdateWorkbench();
            await SendFor(next,null);
        }

        void PasteWorkbench()
        {
            var input=Part<TextBox>("HomeSource");
            try
            {
                string text=Clipboard.GetText();
                if(String.IsNullOrWhiteSpace(text)){SetWorkbenchFeedback("剪贴板中没有文本。");return;}
                if(text.Length>input.MaxLength){SetWorkbenchFeedback("文本过长，请分段粘贴。");return;}
                input.Text=text;
                input.CaretIndex=text.Length;
                input.Focus();
            }
            catch(ExternalException){SetWorkbenchFeedback("剪贴板正被占用，请再试一次。");}
        }

        void SetWorkbenchFeedback(string message)
        {
            var note=Part<TextBlock>("HomeFeedback");
            note.Text=message ?? "";
            note.Visibility=String.IsNullOrWhiteSpace(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        void UpdateWorkbench()
        {
            var input=Part<TextBox>("HomeSource");
            var output=Part<TextBox>("HomeOutput");
            bool matches=WorkbenchMatchesInput;
            bool done=matches && workbenchReading.Result!=null;
            bool busy=workbenchReading!=null && requests.ContainsKey(workbenchReading);
            var submit=Part<Button>("HomeTranslate");
            submit.IsEnabled=!busy && !String.IsNullOrWhiteSpace(input.Text);
            submit.Content=busy ? "翻译中…" : "翻译  →";
            Part<Button>("HomeCopy").IsEnabled=done;
            Part<Button>("HomeDetail").Visibility=done ? Visibility.Visible : Visibility.Collapsed;
            Part<TextBlock>("HomeSourceHint").Visibility=input.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
            Part<TextBlock>("HomeOutputHint").Visibility=done ? Visibility.Collapsed : Visibility.Visible;
            string answer=done ? workbenchReading.Result.Plain : "";
            if(output.Text!=answer)output.Text=answer;
            var usage=Part<TextBlock>("HomeTokens");
            usage.Text=done && preferences.ShowTokenUsage && workbenchReading.LastUsage!=null ? workbenchReading.LastUsage.Label(false) : "";
            string direction=done ? DirectionLabel(workbenchReading) : "";
            int split=direction.IndexOf(" → ",StringComparison.Ordinal);
            Part<TextBlock>("HomeSourceLanguage").Text=split<0 ? "原文" : direction.Substring(0,split);
            Part<TextBlock>("HomeLanguages").Text=split<0 ? TranslationLanguage.Label(preferences.FirstLanguage) : direction.Substring(split+3);
            UpdateWorkbenchGrammar(done);
            SetWorkbenchFeedback(matches ? workbenchReading.Status : "");
        }

        void WorkbenchHistoryChanged(string id)
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(RefreshWorkbenchHistory));
        }

        async void RefreshWorkbenchHistory()
        {
            if(quitting || !Part<Grid>("Home").IsVisible)return;
            int revision=++workbenchHistoryRevision;
            RecentChoice[] records;
            try {records=await Task.Run(()=>RecentStore.Local.LoadBatch(RecentStore.Local.Ids(),0,3)).ConfigureAwait(false);}
            catch(Exception ex)
            {
                if(!RecentStore.ReadFailure(ex))throw;
                records=new RecentChoice[0];
            }
            if(Dispatcher.HasShutdownStarted)return;
            await Dispatcher.InvokeAsync(()=>ShowWorkbenchHistory(revision,records));
        }

        void ShowWorkbenchHistory(int revision,RecentChoice[] records)
        {
            if(quitting || revision!=workbenchHistoryRevision || !Part<Grid>("Home").IsVisible)return;
            var rows=Part<StackPanel>("HomeRecentRows");
            rows.Children.Clear();
            if(records.Length==0)
            {
                rows.Children.Add(new TextBlock {Text="暂无翻译记录",Style=(Style)view.Resources["Hint"],Margin=new Thickness(4,4,0,0)});
                return;
            }
            foreach(var item in records)
            {
                var button=new Button {Style=(Style)view.Resources["Quiet"],HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Padding=new Thickness(5,8,5,8),ToolTip=item.Meta};
                var row=new DockPanel();
                var arrow=new TextBlock {Text="›",Foreground=Muted,FontSize=17,Margin=new Thickness(9,0,1,0),VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(arrow,Dock.Right);
                row.Children.Add(arrow);
                var text=new StackPanel();
                text.Children.Add(new TextBlock {Text=String.IsNullOrWhiteSpace(item.Preview) ? item.Title : item.Preview,
                    TextTrimming=TextTrimming.CharacterEllipsis});
                text.Children.Add(new TextBlock {Text=item.Title,FontSize=11,Foreground=Muted,TextTrimming=TextTrimming.CharacterEllipsis});
                row.Children.Add(text);
                button.Content=row;
                button.Click+=delegate {OpenRecent();OpenRecentDetail(item);};
                rows.Children.Add(button);
            }
        }

        void WireTranslationCommands()
        {
            var menu=Part<Popup>("TranslationCommands");
            var trigger=Part<Button>("TranslationMenu");
            var panel=Part<Border>("TranslationCommandSurface");
            var turn=(RotateTransform)Part<System.Windows.Shapes.Path>("TranslationMenuChevron").RenderTransform;
            menu.CustomPopupPlacementCallback=(popup,target,offset)=>new[] {
                new CustomPopupPlacement(new Point(target.Width-popup.Width+10,target.Height),PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(target.Width-popup.Width+10,-popup.Height),PopupPrimaryAxis.Horizontal)
            };
            trigger.Click+=delegate {menu.IsOpen=!menu.IsOpen;};
            menu.Opened+=delegate {
                turn.Angle=180;
                if(WorkspaceMotion)
                {
                    var scale=new ScaleTransform();
                    panel.RenderTransform=scale;
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty,Transition(.978,1,155));
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty,Transition(.978,1,155));
                    panel.BeginAnimation(OpacityProperty,Transition(.42,1,155));
                }
                if(trigger.IsKeyboardFocused && Equals(Tag,true))Part<Button>("WriteTranslation").Focus();
            };
            menu.Closed+=delegate {turn.Angle=0;};
            panel.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Escape){CloseTranslationCommands();trigger.Focus();e.Handled=true;}
            };
            Click("WriteTranslation",delegate {
                CloseTranslationCommands();
                SuspendSettings();
                ShowHome();
                Part<TextBox>("HomeSource").Focus();
            });
            Click("ClipboardCommand",async delegate {
                CloseTranslationCommands();
                await CaptureSource(CaptureKind.ClipboardText);
            });
            Click("ScreenshotCommand",async delegate {
                CloseTranslationCommands();
                await CaptureSource(CaptureKind.Screenshot);
            });
        }

        bool CloseTranslationCommands()
        {
            var menu=Part<Popup>("TranslationCommands");
            if(!menu.IsOpen)return false;
            menu.IsOpen=false;
            return true;
        }
    }
}
