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
        bool singlePane,workbenchResultReady;

        void WireWorkbench()
        {
            var source=Part<TextBox>("HomeSource");
            source.TextChanged+=delegate {UpdateWorkbench();};
            source.PreviewKeyDown+=async delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Enter && Keyboard.Modifiers==ModifierKeys.Control)
                {
                    e.Handled=true;
                    if(!e.IsRepeat)await TranslateWorkbench();
                }
            };
            Click("HomeTranslate",async delegate {await TranslateWorkbench();});
            Click("HomeGrammar",RequestDeskGrammar);
            Click("HomePaste",PasteWorkbench);
            Click("HomeClear",delegate {
                source.SelectAll();
                source.SelectedText=String.Empty;
                source.Focus();
            });
            Click("HomeCopy",async delegate {
                if(!WorkbenchMatchesInput || workbenchReading.Result==null)return;
                var translation=workbenchReading.Result;
                var message=CopySelection.Message(await CopyText(translation.Plain));
                if(message!=null && WorkbenchMatchesInput && workbenchReading.Result==translation)
                    SetWorkbenchFeedback(message);
            });
            Click("HomeDetail",delegate {
                if(!WorkbenchMatchesInput || workbenchReading.Result==null)return;
                ReplaceReading(workbenchReading);
                ShowReader();
            });
            Click("HomeAllRecent",OpenRecent);
            Click("HeaderRecent",OpenRecent);
            Part<Grid>("WorkbenchPair").SizeChanged+=delegate {FitWorkbenchPair();};
            Part<ScrollViewer>("HomeScroll").SizeChanged+=delegate {FitWorkbenchPair();};
            Part<RadioButton>("ShowOriginal").Checked+=delegate {SetWorkbenchPane(true);};
            Part<RadioButton>("ShowTranslation").Checked+=delegate {SetWorkbenchPane(true);};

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
            if(rhineMoving)return;
            if(rhineBench!=null){FitRhineWorkbench();return;}
            var pair=Part<Grid>("WorkbenchPair");
            if(pair.ActualWidth<=0)return;
            var source=Part<StackPanel>("WorkbenchSourcePane");
            var result=Part<Border>("WorkbenchResultPane");
            var home=Part<Grid>("Home");
            var scroll=Part<ScrollViewer>("HomeScroll");
            // Use the stable workspace width: a scrollbar appearing must not change modes again.
            bool narrow=home.ActualWidth<440;
            bool shortView=home.ActualHeight<365;
            Part<TextBlock>("ClipboardAction").Text=narrow?"剪贴板":"翻译剪贴板";
            Part<TextBlock>("SnipAction").Text=narrow?"截图":"截图翻译";
            Part<Border>("SnipCap").Visibility=Part<Border>("SelectCap").Visibility=
                home.ActualWidth>=540?Visibility.Visible:Visibility.Collapsed;
            bool switched=singlePane!=narrow;
            singlePane=narrow;
            var model=Part<Button>("HomeModel");
            model.MaxWidth=Math.Max(82,Math.Min(228,home.ActualWidth-(narrow?130:165)));
            Part<TextBlock>("HomeModelId").MaxWidth=Math.Min(154,model.MaxWidth-32);
            Part<TextBlock>("WorkbenchTitle").FontSize=narrow || shortView?23:29;
            Part<DockPanel>("WorkbenchHeading").Margin=new Thickness(0,0,0,shortView?7:15);
            Part<ContentControl>("WorkbenchCard").Padding=new Thickness(shortView?8:12);
            Part<DockPanel>("WorkbenchActions").Margin=new Thickness(0,shortView?5:9,0,0);
            bool dense=narrow || shortView;
            var inset=dense?new Thickness(10,6,10,7):new Thickness(12,8,12,10);
            source.Margin=inset;
            result.Padding=inset;
            Grid.SetColumnSpan(source,narrow?2:1);
            Grid.SetColumn(result,narrow?0:1);
            Grid.SetColumnSpan(result,narrow?2:1);
            result.BorderThickness=narrow?new Thickness():new Thickness(1,0,0,0);
            result.CornerRadius=narrow?new CornerRadius(13):new CornerRadius(0,13,13,0);
            Part<Border>("WorkbenchTabs").Visibility=narrow?Visibility.Visible:Visibility.Collapsed;
            Part<TextBlock>("HomeSourceLanguage").Visibility=Part<TextBlock>("HomeLanguages").Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            var length=Part<TextBlock>("HomeLength");
            length.Visibility=dense?Visibility.Collapsed:Visibility.Visible;
            var grammar=Part<Button>("HomeGrammar");
            Grid.SetRow(grammar,dense?0:2);
            grammar.HorizontalAlignment=dense?HorizontalAlignment.Right:HorizontalAlignment.Left;
            grammar.VerticalAlignment=VerticalAlignment.Top;
            grammar.Margin=dense?new Thickness(0,0,31,0):new Thickness(0,3,0,0);
            double max=narrow?145:Math.Min(276,Math.Max(96,Math.Round(pair.ActualWidth*.21)));
            max=Math.Min(max,145+Math.Max(0,scroll.ActualHeight-570)*.42);
            double height=Math.Max(50,Math.Min(max,Math.Floor(scroll.ActualHeight-(shortView?119:dense?131:165))));
            Part<TextBox>("HomeSource").Height=Part<TextBox>("HomeOutput").Height=height;
            if(switched && narrow && workbenchResultReady && !source.IsKeyboardFocusWithin)
                Part<RadioButton>("ShowTranslation").IsChecked=true;
            SetWorkbenchPane(false);
        }

        void SetWorkbenchPane(bool animate)
        {
            if(rhineMoving)return;
            if(rhineBench!=null){ShowDeskPane(animate);return;}
            bool translated=singlePane && workbenchResultReady && Part<RadioButton>("ShowTranslation").IsChecked==true;
            var source=Part<StackPanel>("WorkbenchSourcePane");
            var result=Part<Border>("WorkbenchResultPane");
            source.Visibility=translated?Visibility.Collapsed:Visibility.Visible;
            result.Visibility=!singlePane || translated?Visibility.Visible:Visibility.Collapsed;
            if(singlePane && animate && source.Parent!=null)
                RevealWorkspace(translated?(FrameworkElement)result:source,translated?5:-5,0);
            var grammar=Part<Border>("WorkbenchGrammar");
            if(!translated && singlePane && grammar.Visibility==Visibility.Visible)CloseWorkbenchGrammar();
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
            bool configured=preferences.Active!=null && preferences.Active.HasCredentials();
            if(configured)UiSound.Cue(this,"send");
            var sent=await SendFor(next,null);
            if(!quitting && IsActive && view!=null && Part<Grid>("Home").IsVisible &&
                next==workbenchReading && WorkbenchMatchesInput)
                SoundResponse(sent);
        }

        void PasteWorkbench()
        {
            var input=Part<TextBox>("HomeSource");
            try
            {
                string text=Clipboard.GetText();
                if(String.IsNullOrWhiteSpace(text)){SetWorkbenchFeedback("剪贴板中没有文本。");return;}
                if(text.Length>input.MaxLength){SetWorkbenchFeedback("文本过长，请分段粘贴。");return;}
                // Pasting over an existing draft is one reversible edit.
                input.SelectAll();
                input.SelectedText=text;
                UiSound.Cue(this,"paste");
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
            bool arrived=done && !workbenchResultReady;
            workbenchResultReady=done;
            var translated=Part<RadioButton>("ShowTranslation");
            translated.IsEnabled=done;
            translated.Opacity=done?1:.55;
            translated.ToolTip=done?DirectionLabel(workbenchReading):"翻译完成后查看译文";
            if(!done)Part<RadioButton>("ShowOriginal").IsChecked=true;
            else if(arrived && singlePane)translated.IsChecked=true;
            bool busy=workbenchReading!=null && requests.ContainsKey(workbenchReading);
            var submit=Part<Button>("HomeTranslate");
            submit.IsEnabled=!busy && !String.IsNullOrWhiteSpace(input.Text);
            submit.Content=busy ? "翻译中…" : done ? "重新翻译" : "翻译";
            submit.ToolTip=submit.Content+" · 在原文框按 Ctrl+Enter";
            Part<Button>("HomeCopy").IsEnabled=done;
            Part<Button>("HomeDetail").Visibility=done ? Visibility.Visible : Visibility.Collapsed;
            Part<Button>("HomeClear").Visibility=input.Text.Length==0 ? Visibility.Collapsed : Visibility.Visible;
            Part<TextBlock>("HomeLength").Text=input.Text.Length==0 ? "" : input.Text.Length.ToString("N0")+" / 30,000";
            Part<RadioButton>("ShowOriginal").ToolTip=input.Text.Length==0?"输入原文":Part<TextBlock>("HomeLength").Text;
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
            SyncDesk(busy,arrived);
        }

        void WorkbenchHistoryChanged(string id)
        {
            if(!Dispatcher.HasShutdownStarted)Dispatcher.BeginInvoke(new Action(RefreshWorkbenchHistory));
        }

        async void RefreshWorkbenchHistory()
        {
            if(quitting || WindowState==WindowState.Minimized || !Part<Grid>("Home").IsVisible)return;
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
            if(rhineBench!=null && records.Length!=0){ShowDeskHistory(rows,records);return;}
            rows.Children.Clear();
            if(records.Length==0)
            {
                rows.Children.Add(new TextBlock {Text="暂无翻译记录",Style=(Style)view.Resources["Hint"],Margin=new Thickness(4,4,0,0)});
                return;
            }
            foreach(var item in records)
            {
                var button=new Button {Style=(Style)view.Resources["Quiet"],HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Padding=new Thickness(7,8,7,8),ToolTip=item.Title+"\n"+item.Preview+
                        (String.IsNullOrWhiteSpace(item.Meta)?"":"\n"+item.Meta)};
                var row=new DockPanel();
                var arrow=new TextBlock {Text="›",Foreground=Muted,FontSize=17,Margin=new Thickness(9,0,1,0),VerticalAlignment=VerticalAlignment.Center};
                DockPanel.SetDock(arrow,Dock.Right);
                row.Children.Add(arrow);
                var text=new StackPanel();
                text.Children.Add(new TextBlock {Text=String.IsNullOrWhiteSpace(item.Preview) ? item.Title : item.Preview,
                    TextTrimming=TextTrimming.CharacterEllipsis});
                text.Children.Add(new TextBlock {Text=String.IsNullOrWhiteSpace(item.Meta)?item.Title:item.Meta,
                    FontSize=12,Foreground=Muted,Margin=new Thickness(0,2,0,0),TextTrimming=TextTrimming.CharacterEllipsis});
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
            if(turn.IsFrozen)
            {
                turn=turn.Clone();
                Part<System.Windows.Shapes.Path>("TranslationMenuChevron").RenderTransform=turn;
            }
            menu.CustomPopupPlacementCallback=(popup,target,offset)=>new[] {
                new CustomPopupPlacement(new Point(target.Width-popup.Width+10,target.Height),PopupPrimaryAxis.Horizontal),
                new CustomPopupPlacement(new Point(target.Width-popup.Width+10,-popup.Height),PopupPrimaryAxis.Horizontal)
            };
            trigger.Click+=delegate {
                menu.IsOpen=!menu.IsOpen;
                UiSound.Cue(this,menu.IsOpen?"open":"close");
            };
            menu.Opened+=delegate {
                double start=turn.Angle;
                turn.Angle=180;
                turn.BeginAnimation(RotateTransform.AngleProperty,WorkspaceMotion?Transition(start,180,160):null);
                if(WorkspaceMotion)
                {
                    var move=new TranslateTransform();
                    panel.RenderTransform=move;
                    move.BeginAnimation(TranslateTransform.YProperty,Transition(-4,0,145));
                    panel.BeginAnimation(OpacityProperty,Transition(.35,1,130));
                }
                if(trigger.IsKeyboardFocused && Equals(Tag,true))Part<Button>("WriteTranslation").Focus();
            };
            menu.Closed+=delegate {
                double start=turn.Angle;
                turn.Angle=0;
                turn.BeginAnimation(RotateTransform.AngleProperty,WorkspaceMotion?Transition(start,0,140):null);
            };
            panel.PreviewKeyDown+=delegate(object sender,KeyEventArgs e){
                if(e.Key==Key.Escape){CloseTranslationCommands();trigger.Focus();e.Handled=true;}
            };
            Click("WriteTranslation",delegate {
                CloseTranslationCommands();
                SuspendSettings();
                ShowHome();
                Part<RadioButton>("ShowOriginal").IsChecked=true;
                Part<ScrollViewer>("HomeScroll").ScrollToTop();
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
