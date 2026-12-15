using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Shape=System.Windows.Shapes.Path;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // The text editors and commands belong to the workspace. Move the original
        // instances so changing skins keeps IME, undo, selection and async replies.
        StackPanel rhineBench;
        readonly List<Action> rhineReturnSlots=new List<Action>();
        RhineScope rhineScope;
        int rhineWordRevision;
        bool rhineMoving,rhineBusy,deskHasOutput;
        bool deskHighlightQueued;
        VocabEntry rhineTerm;
        Reading rhineVoice,rhineOutputVoice;
        TextBox rhineSelection;
        T Desk<T>(string name) where T:FrameworkElement {return (T)rhineBench.FindName(name);}
        // Text wraps and scrolls inside an already sized grid. Returning its
        // desired width to a star column can shift both toolbars by a pixel
        // when a long paste rounds up at fractional DPI.
        sealed class DeskTextViewport : Decorator
        {
            protected override Size MeasureOverride(Size available)
            {
                base.MeasureOverride(available);
                return new Size();
            }
        }
        void Slot(string name,FrameworkElement child)
        {
            var slot=Desk<Grid>(name);
            var parent=(Panel)child.Parent;
            int index=parent.Children.IndexOf(child);
            parent.Children.RemoveAt(index);
            var viewport=child is TextBox?new DeskTextViewport{Child=child}:null;
            var content=viewport??child;
            slot.Children.Add(content);
            rhineReturnSlots.Add(delegate {
                slot.Children.Remove(content);
                if(viewport!=null)viewport.Child=null;
                parent.Children.Insert(index,child);
            });
        }
        void Remember(DependencyObject child,params DependencyProperty[] properties)
        {
            foreach(var property in properties){
                var old=child.ReadLocalValue(property);
                rhineReturnSlots.Add(delegate {
                    if(old==DependencyProperty.UnsetValue)child.ClearValue(property);
                    else child.SetValue(property,old);
                });
            }
        }
        Button MoveDeskButton(string name,string slot,string template)
        {
            var b=Part<Button>(name);
            Slot(slot,b);
            Remember(b,ContentControl.ContentTemplateProperty,Control.FontSizeProperty,Control.FontWeightProperty,
                Control.PaddingProperty,FrameworkElement.MarginProperty,FrameworkElement.HeightProperty,FrameworkElement.MinHeightProperty,
                FrameworkElement.WidthProperty,FrameworkElement.HorizontalAlignmentProperty,FrameworkElement.VerticalAlignmentProperty,Control.ForegroundProperty);
            b.Height=Double.NaN;b.MinHeight=0;b.Margin=new Thickness();b.Padding=new Thickness(5,3,5,3);
            b.VerticalAlignment=VerticalAlignment.Center;
            b.Foreground=RhineArt.Ink("#131514");b.FontSize=13;
            if(template!=null)b.ContentTemplate=(DataTemplate)rhineBench.Resources[template];
            return b;
        }
        void ApplyRhineWorkbench()
        {
            if(rhineMoving)return;
            var scroll=Part<ScrollViewer>("HomeScroll");
            if(RhineActive==(rhineBench!=null)){
                if(rhineBench!=null){FitRhineWorkbench();RunDeskMotion(false);}
                return;
            }
            rhineMoving=true;
            try {
                if(RhineActive){
                    rhineBench=RhineLoad<StackPanel>("Workbench");
                    Remember(scroll,Control.TemplateProperty);
                    scroll.Template=(ControlTemplate)rhineBench.Resources["DeskViewport"];
                    Desk<Grid>("Glass").Children.Insert(0,RhineArt.Panel());
                    rhineScope=new RhineScope(this,scroll);
                    Desk<Grid>("Reticle").Children.Add(rhineScope);
                    var standard=scroll.Content;
                    rhineReturnSlots.Add(delegate {scroll.Content=standard;});
                    scroll.Content=rhineBench;
                    foreach(string field in new[]{"Source","Output"}){
                        var input=Part<TextBox>("Home"+field);
                        var hint=Part<TextBlock>("Home"+field+"Hint");
                        Slot(field,input);Slot(field,hint);
                        Remember(input,FrameworkElement.HeightProperty,FrameworkElement.MaxHeightProperty,FrameworkElement.MinHeightProperty,
                            Control.FontSizeProperty,Control.FontWeightProperty,Control.FontFamilyProperty,
                            TextBoxBase.SelectionBrushProperty,TextBoxBase.SelectionTextBrushProperty,
                            TextBoxBase.SelectionOpacityProperty,TextBoxBase.IsInactiveSelectionHighlightEnabledProperty);
                        Remember(hint,TextBlock.FontSizeProperty,FrameworkElement.MarginProperty);
                        input.Height=Double.NaN;input.MaxHeight=Double.PositiveInfinity;input.MinHeight=0;
                        input.FontFamily=new FontFamily("Arial, Microsoft YaHei UI");
                        input.SelectionBrush=RhineArt.Ink("#F9BE68");input.SelectionOpacity=.33;
                        input.SelectionTextBrush=RhineArt.Ink("#151712");
                        input.IsInactiveSelectionHighlightEnabled=true;
                        input.SelectionChanged+=DeskSelectionChanged;
                        input.AddHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(DeskScrolled));
                    }
                    MoveDeskButton("HomePaste","Paste","PasteLabel");
                    MoveDeskButton("HomeClear","Clear","CloseLabel");
                    MoveDeskButton("HomeCopy","Copy","CopyLabel");
                    var change=MoveDeskButton("ChangeLanguages","Language","LanguageLabel");
                    Remember(change,ContentControl.ContentProperty);
                    change.FontWeight=FontWeights.SemiBold;
                    var grammar=MoveDeskButton("HomeGrammar","Grammar","GrammarLabel");
                    grammar.HorizontalAlignment=HorizontalAlignment.Left;
                    var detail=MoveDeskButton("HomeDetail","Detail","QueryLabel");
                    Remember(detail,ContentControl.ContentProperty);
                    var recent=MoveDeskButton("HomeAllRecent","AllFiles",null);
                    Remember(recent,ContentControl.ContentProperty);recent.Content="全部记录   ↗";
                    var translate=Part<Button>("HomeTranslate");Slot("Translate",translate);
                    Remember(translate,FrameworkElement.WidthProperty,FrameworkElement.MinWidthProperty,FrameworkElement.HeightProperty,
                        FrameworkElement.MinHeightProperty,Control.FontSizeProperty,Control.PaddingProperty,Control.HorizontalContentAlignmentProperty,FrameworkElement.TagProperty);
                    translate.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                    var tokens=Part<TextBlock>("HomeTokens");
                    Slot("Tokens",tokens);
                    Remember(tokens,TextBlock.TextAlignmentProperty,TextBlock.TextWrappingProperty,VisibilityProperty);
                    tokens.TextAlignment=TextAlignment.Right;
                    tokens.TextWrapping=TextWrapping.NoWrap;
                    Slot("Length",Part<TextBlock>("HomeLength"));
                    Slot("Tabs",Part<Border>("WorkbenchTabs"));
                    Remember(Part<Border>("WorkbenchTabs"),FrameworkElement.MarginProperty);
                    Part<Border>("WorkbenchTabs").Margin=new Thickness();
                    Slot("Feedback",Part<TextBlock>("HomeFeedback"));
                    Slot("Analysis",Part<Border>("WorkbenchGrammar"));
                    Slot("Records",Part<StackPanel>("HomeRecentRows"));
                    var keys=(WrapPanel)Part<Button>("FromClipboard").Parent;
                    Slot("Keys",keys);Remember(keys,FrameworkElement.MarginProperty);keys.Margin=new Thickness();
                    foreach(Button button in keys.Children){
                        var glyph=(Shape)((StackPanel)button.Content).Children[0];
                        Remember(glyph,Shape.StrokeProperty);
                        glyph.Stroke=RhineArt.Ink("#191B19");
                        Remember(button,Control.FontSizeProperty,Control.MarginProperty);
                    }
                    foreach(string name in new[]{"HomeSourceHint","HomeOutputHint","HomeLength","HomeTokens","SnipHint","SelectHint"}){
                        var item=Part<TextBlock>(name);Remember(item,TextBlock.ForegroundProperty);
                        item.Foreground=RhineArt.Ink("#585957");
                    }
                    foreach(string key in new[]{"SnipCap","SelectCap"}){
                        var border=Part<Border>(key);
                        Remember(border,Border.CornerRadiusProperty,Border.BorderThicknessProperty,Border.BorderBrushProperty);
                        border.CornerRadius=new CornerRadius();border.BorderBrush=RhineArt.Ink("#668E8C84");border.BorderThickness=new Thickness(1);
                    }
                    Desk<Button>("Target").Click+=delegate {Settings();FocusSetting("Translation","SecondLanguagePicker");};
                    Desk<Button>("Reverse").Click+=delegate {
                        if(!workbenchResultReady)return;
                        var input=Part<TextBox>("HomeSource");
                        string translated=Part<TextBox>("HomeOutput").Text;
                        if(translated.Length>input.MaxLength){SetWorkbenchFeedback("译文超过输入长度上限。");return;}
                        UiSound.Cue(this,"swap");
                        input.SelectAll();input.SelectedText=translated;input.CaretIndex=input.Text.Length;input.Focus();
                    };
                    Desk<Button>("ReadWord").Click+=delegate {SpeakDesk(true);};
                    Desk<Button>("ReadTarget").Click+=delegate {SpeakDesk(false);};
                    Desk<Button>("SaveWord").Click+=delegate {
                        if(rhineTerm==null)return;
                        try {
                            VocabStore.Local.ToggleFromEntry(rhineTerm);
                            UiSound.Cue(this,VocabStore.Local.Contains(rhineTerm.Word)?"pin":"unpin");
                            UpdateDeskFlag();
                            if(DeskCanAnimate)PulseDeskPin("FolioPin",0);
                        } catch(StudyStorageException ex){SetWorkbenchFeedback(ex.Message);}
                    };
                    rhineBench.IsVisibleChanged+=DeskVisibility;
                    rhineBench.SizeChanged+=DeskResized;
                    StateChanged+=DeskWindowState;
                    speech.Changed+=UpdateDeskSound;
                    Part<StackPanel>("HomeRecentRows").Children.Clear();
                } else {
                    ++rhineWordRevision;
                    StateChanged-=DeskWindowState;
                    RunDeskMotion(false);
                    speech.Changed-=UpdateDeskSound;
                    speech.StopFor(rhineBench);
                    rhineBench.IsVisibleChanged-=DeskVisibility;
                    rhineBench.SizeChanged-=DeskResized;
                    Part<TextBox>("HomeSource").SelectionChanged-=DeskSelectionChanged;
                    Part<TextBox>("HomeOutput").SelectionChanged-=DeskSelectionChanged;
                    Part<TextBox>("HomeSource").RemoveHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(DeskScrolled));
                    Part<TextBox>("HomeOutput").RemoveHandler(ScrollViewer.ScrollChangedEvent,new ScrollChangedEventHandler(DeskScrolled));
                    Part<StackPanel>("HomeRecentRows").Children.Clear();
                    rhineBench=null;rhineVoice=null;rhineOutputVoice=null;rhineTerm=null;rhineScope=null;
                    rhineSelection=null;rhineBusy=false;deskHasOutput=false;
                    for(int i=rhineReturnSlots.Count-1;i>=0;i--)rhineReturnSlots[i]();
                    rhineReturnSlots.Clear();
                }
                scroll.ScrollToTop();
            }finally{rhineMoving=false;}
            if(rhineBench!=null){
                FitRhineWorkbench();
                SyncDesk(workbenchReading!=null && requests.ContainsKey(workbenchReading),false);
                if(rhineBench.IsVisible)RunDeskMotion(true,true);
            }else FitWorkbenchPair();
            RefreshWorkbenchHistory();
        }

        void DeskVisibility(object sender,DependencyPropertyChangedEventArgs e)
        {
            if(rhineBench==null || rhineMoving)return;
            if(rhineBench.IsVisible){FitRhineWorkbench();RefreshDeskTerm();}
            else {++rhineWordRevision;speech.StopFor(rhineBench);}
            RunDeskMotion(true,true);
        }
        void DeskResized(object sender,SizeChangedEventArgs e)
        {
            if(e.WidthChanged)FitRhineWorkbench();
        }
        void DeskWindowState(object sender,EventArgs e)
        {
            if(rhineBusy || WindowState==WindowState.Minimized)RunDeskMotion(false);
            else if(rhineScope!=null)rhineScope.RefreshFlow();
        }
        void FitRhineWorkbench()
        {
            if(rhineBench==null || rhineMoving)return;
            var scroll=Part<ScrollViewer>("HomeScroll");
            // A vertical scrollbar must never switch layouts and hide itself again.
            double width=scroll.ActualWidth-rhineBench.Margin.Left-rhineBench.Margin.Right-SystemParameters.VerticalScrollBarWidth;
            double available=scroll.ActualHeight;
            if(width<=0 || available<=0)return;
            var home=Part<Grid>("Home");
            bool tiny=available<312;
            bool narrow=home.ActualWidth<559 || tiny;
            bool tabbed=tiny;
            bool switched=singlePane!=tabbed;
            singlePane=tabbed;
            var surface=Desk<Grid>("Surface");
            var panel=Desk<Grid>("Glass");
            var dial=Desk<Grid>("Instrument");
            var folio=Desk<Grid>("Folio");
            var compact=Desk<Grid>("CompactFolio");
            var folioHost=narrow?compact:dial;
            if(folio.Parent!=folioHost){
                ((Panel)folio.Parent).Children.Remove(folio);folioHost.Children.Add(folio);
                FoldDeskCard(narrow && rhineTerm!=null,false);
                // Crossing the breakpoint can interrupt a closing card.
                if(!narrow && rhineTerm==null)ShowDeskTerm(null);
            }
            dial.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            double standard=Math.Max(300,Math.Min(650,Math.Min(width*.422+74,available*.74)));
            // Fit the footer before measuring the editors. Leave genuinely short
            // windows scrollable rather than squeezing out the writing area.
            double shortage=FitDeskFiles(width,available-standard);
            standard=Math.Max(300,standard-Math.Min(18,shortage));
            double height=tabbed?Math.Max(153,available-8):narrow?Math.Min(370,Math.Max(268,available*.78)):standard;
            panel.Height=Math.Round(height);
            surface.Margin=new Thickness(tiny?9:width<850?12:19);
            double fraction=narrow?1:Math.Max(.54,Math.Min(.62,.54+(1050-width)*.000175));
            surface.ColumnDefinitions[0].Width=new GridLength(fraction,GridUnitType.Star);
            surface.ColumnDefinitions[1].Width=new GridLength(1-fraction,GridUnitType.Star);
            double left=(width-2*surface.Margin.Left)*fraction;
            double side=Math.Max(7,Math.Min(43,(left-235)*.105));
            bool dense=left<468 || height<410;
            double space=Math.Max(0,Math.Min(1,(height-365)/211));
            var controls=Desk<Grid>("Controls");
            controls.Margin=new Thickness(Math.Round(side),Math.Round(Math.Max(5,(height-209)*.067+20*space)),
                Math.Round(side*.83),Math.Round(Math.Max(4,(height-203)*.066+21*space)));
            Desk<Grid>("Source").Margin=new Thickness(0,Math.Round(4+12*space),0,0);
            // The two editors take turns in the very same row on short windows.
            Desk<Grid>("Output").Margin=tabbed?Desk<Grid>("Source").Margin:new Thickness(0,Math.Round(3+10*space),0,0);
            controls.RowDefinitions[3].Height=new GridLength(1.12+.26*space,GridUnitType.Star);
            var language=Part<Button>("ChangeLanguages");
            double langSize=Math.Min(19,Math.Max(13,left/32));
            language.FontSize=Desk<Button>("Target").FontSize=langSize;
            var source=Part<TextBox>("HomeSource");
            var output=Part<TextBox>("HomeOutput");
            source.FontSize=Math.Max(17,Math.Min(35,Math.Min((left-side*2)/15.5,height*.062)));
            output.FontSize=tabbed?source.FontSize:Math.Max(16,Math.Min(32,Math.Min((left-side*2)/16.5,height*.057)));
            output.FontWeight=FontWeights.Medium;
            double hintSize=Math.Max(13,Math.Min(20,source.FontSize*.8));
            AlignDeskHint(source,Part<TextBlock>("HomeSourceHint"),hintSize);
            AlignDeskHint(output,Part<TextBlock>("HomeOutputHint"),hintSize);
            var tab=Part<Border>("WorkbenchTabs");
            tab.Visibility=tabbed?Visibility.Visible:Visibility.Collapsed;
            Desk<Grid>("SourceBar").Visibility=Desk<StackPanel>("ResultCaption").Visibility=tabbed?Visibility.Collapsed:Visibility.Visible;
            Part<TextBlock>("HomeLength").Visibility=Visibility.Visible;
            Desk<DockPanel>("LanguageBar").Visibility=tabbed?Visibility.Collapsed:Visibility.Visible;
            Desk<Border>("Division").Visibility=tabbed?Visibility.Collapsed:Visibility.Visible;
            double gap=Math.Round(Math.Min(25,Math.Max(4,(height-260)*.058+6*space)));
            Desk<Border>("Division").Margin=new Thickness(0,gap,0,gap);
            Grid.SetRow(Desk<DockPanel>("ResultBar"),tabbed?0:4);
            Grid.SetRow(Desk<Grid>("Output"),tabbed?3:5);
            controls.RowDefinitions[5].Height=tabbed?new GridLength(0):new GridLength(1,GridUnitType.Star);
            Grid.SetRow(Desk<Grid>("Clear"),0);
            FitDeskButtons(left-side*1.9,dense,tabbed);
            if(switched && tabbed && workbenchResultReady && !source.IsKeyboardFocusWithin)
                Part<RadioButton>("ShowTranslation").IsChecked=true;
            ShowDeskPane(false);

            var index=Desk<StackPanel>("Index");
            index.Visibility=narrow?Visibility.Collapsed:Visibility.Visible;
            var lexicon=(TextBlock)index.Children[1];
            lexicon.Visibility=width<740?Visibility.Collapsed:Visibility.Visible;
            lexicon.FontSize=Math.Round(13+3*space);
            Desk<StackPanel>("Serial").Visibility=width<838?Visibility.Collapsed:Visibility.Visible;
            index.Margin=Desk<StackPanel>("Serial").Margin=new Thickness(Math.Round(12+23*space));
            double right=narrow?width:width-left;
            double dx=Math.Max(10,Math.Min(49,(right-178)*.105));
            folio.VerticalAlignment=narrow?VerticalAlignment.Top:VerticalAlignment.Bottom;
            folio.Margin=narrow?new Thickness(0,15,0,0):new Thickness(dx*.71,0,dx*(1+.56*space),Math.Min(30,Math.Max(9,height*.05)));
            Desk<Grid>("FolioCard").Height=narrow?73:Math.Min(110,Math.Max(72,height*.203));
            Desk<Grid>("FolioBody").Margin=new Thickness(right<300?11:Math.Round(18+7*space),10,Math.Round(9+11*space),8);
            Desk<TextBlock>("Word").FontSize=Math.Min(30,Math.Max(17,right*.055));
            Desk<TextBlock>("Sound").MaxWidth=Math.Min(142,Math.Max(88,right*.32));
            Desk<TextBlock>("Meaning").FontSize=Desk<TextBlock>("Sound").FontSize=Math.Min(17,Math.Max(12.5,right*.034));
            Desk<TextBlock>("Sound").Visibility=String.IsNullOrEmpty(Desk<TextBlock>("Sound").Text)?Visibility.Collapsed:Visibility.Visible;
            QueueDeskHighlight();
        }

        static void AlignDeskHint(TextBox editor,TextBlock hint,double size)
        {
            // Match the first line even after the placeholder has reached its size cap.
            // The WPF text view has a two-DIP caret inset inside the unpadded editor.
            hint.FontSize=size;
            double top=editor.FontFamily.Baseline*editor.FontSize-hint.FontFamily.Baseline*size;
            hint.Margin=new Thickness(2,Math.Max(0,top),0,0);
        }

        void FitDeskButtons(double width,bool dense,bool tabbed)
        {
            var send=Part<Button>("HomeTranslate");
            send.MinWidth=0;
            send.Width=Math.Min(182,Math.Max(85,width*.33));
            send.Tag=send.Width<121?"compact":null;
            send.MinHeight=dense?34:43;send.Height=dense?39:51;
            send.Padding=new Thickness(dense?5:13,3,dense?5:13,3);
            send.FontSize=dense?14:17;
            var detail=Part<Button>("HomeDetail");
            var grammar=Part<Button>("HomeGrammar");
            grammar.FontSize=detail.FontSize=dense?12:15;
            detail.Content=width<325?"追问":"继续追问";
            detail.Margin=new Thickness(width<325?1:10,0,0,0);
            detail.Padding=grammar.Padding=new Thickness(width<325?2:6,3,width<325?2:6,3);
            var language=Part<Button>("ChangeLanguages");
            var target=Desk<Button>("Target");
            target.Padding=language.Padding=new Thickness(width<335?1:6,2,width<335?1:6,2);
            Desk<Button>("Reverse").Padding=new Thickness(width<335?3:7,2,width<335?3:7,2);
            Part<Button>("HomePaste").ContentTemplate=width<310?null:(DataTemplate)rhineBench.Resources["PasteLabel"];
            var clear=Desk<Grid>("Clear");
            foreach(string name in new[]{"HomeCopy","HomeClear"}){
                var b=Part<Button>(name);b.Width=clear.MinWidth;b.Height=clear.MinHeight;
            }
            // On very short screens keep the right edge of the tab row usable.
            var header=Desk<DockPanel>("LanguageBar");
            var line=Desk<DockPanel>("ResultBar");
            var paste=Desk<Grid>("Paste");
            var owner=tabbed?line:header;
            if(clear.Parent!=owner){
                ((Panel)clear.Parent).Children.Remove(clear);
                ((Panel)paste.Parent).Children.Remove(paste);
                owner.Children.Insert(0,clear);owner.Children.Insert(1,paste);
            }
        }
        void ShowDeskPane(bool animate)
        {
            var src=Desk<Grid>("Source");
            var dst=Desk<Grid>("Output");
            bool result=singlePane && workbenchResultReady && Part<RadioButton>("ShowTranslation").IsChecked==true;
            src.Visibility=result?Visibility.Collapsed:Visibility.Visible;
            dst.Visibility=!singlePane || result?Visibility.Visible:Visibility.Collapsed;
            Desk<Grid>("Paste").Visibility=Desk<Grid>("Clear").Visibility=result?Visibility.Collapsed:Visibility.Visible;
            Desk<Grid>("Copy").Visibility=Desk<Button>("ReadTarget").Visibility=dst.Visibility;
            // Emptying one side of a tab must not change the height of its toolbar.
            Desk<DockPanel>("ResultBar").MinHeight=singlePane?29:26;
            if(singlePane && animate){
                // Automatic tab changes already get the reply or placeholder reveal.
                if(DeskCanAnimate && deskHasOutput && workbenchResultReady)
                    (result?dst:src).BeginAnimation(OpacityProperty,DeskEase(.59,1,0,172));
                if(!result && Part<Border>("WorkbenchGrammar").IsVisible){
                    CloseWorkbenchGrammar();
                    RevealDeskAnalysis();
                }
            }
        }

        double FitDeskFiles(double w,double room)
        {
            bool compact=w<596;
            Part<TextBlock>("ClipboardAction").Text=w<430?"剪贴板":"翻译剪贴板";
            Part<TextBlock>("SnipAction").Text=w<430?"截图":"截图翻译";
            Part<Border>("SnipCap").Visibility=Part<Border>("SelectCap").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            foreach(Button button in ((WrapPanel)Part<Button>("FromClipboard").Parent).Children){
                button.FontSize=w>990?15:13;
                button.Margin=new Thickness(0,0,w>990?30:4,0);
            }
            var keys=Desk<Grid>("Keys");var tokens=Desk<Grid>("Tokens");
            var bar=Desk<Grid>("QuickBar");
            bool separate=w<438 || (w>=596 && w<773);
            if(bar.RowDefinitions.Count==0){
                bar.RowDefinitions.Add(new RowDefinition());bar.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            }
            // Budget for three recent items even before the async list arrives.
            // The token line stays reserved between replies. Keep a small allowance
            // for per-row rounding at fractional DPI.
            double spacing=w<760?7:w<990?15:23;
            bool wide=w>=990;
            double records=wide?144:122;
            double tools=33+2*spacing+(separate && preferences.ShowTokenUsage?16:0);
            double footer=records+tools+13+1+5; // outer margins, divider, rounding
            double shortage=compact?0:Math.Max(0,footer-room);
            double gutters=7+5+2*(spacing-5);
            double trim=Math.Min(1,shortage/gutters);
            rhineBench.Margin=new Thickness(6,3,9,10-Math.Round(trim*7));
            spacing-=Math.Round(trim*(spacing-5));
            bar.Margin=new Thickness(3,spacing,4,spacing);
            Grid.SetColumnSpan(keys,separate?2:1);
            bar.ColumnDefinitions[0].Width=separate?new GridLength(1,GridUnitType.Star):GridLength.Auto;
            Grid.SetColumn(tokens,separate?0:1);
            Grid.SetColumnSpan(tokens,separate?2:1);
            Grid.SetRow(tokens,separate?1:0);
            var files=Desk<Grid>("Files");
            var recent=Desk<StackPanel>("HistoryTitle");var all=Desk<Grid>("AllFiles");
            var rows=Desk<Grid>("Records");
            if(wide!=(files.LayoutTransform is ScaleTransform))
                files.LayoutTransform=wide?new ScaleTransform(1.13,1.13):Transform.Identity;
            files.Margin=new Thickness(6,(wide?19:11)-Math.Round(trim*5),5,0);
            Desk<TextBlock>("RecentIndex").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            recent.Width=compact?100:Math.Min(185,w*.173);
            Grid.SetColumn(all,compact?1:0);
            Grid.SetRow(all,compact?0:1);
            all.HorizontalAlignment=compact?HorizontalAlignment.Right:HorizontalAlignment.Left;
            Grid.SetColumn(rows,compact?0:1);
            Grid.SetRow(rows,compact?1:0);
            Grid.SetColumnSpan(rows,compact?2:1);
            Grid.SetRowSpan(rows,compact?1:2);
            files.RowDefinitions[0].Height=compact?GridLength.Auto:new GridLength(w<780?52:69);
            return Math.Max(0,shortage-gutters);
        }

        void ShowDeskHistory(StackPanel rows,RecentChoice[] records)
        {
            var style=(Style)view.Resources["Quiet"];
            var previous=new Dictionary<string,int>();
            bool same=rows.Children.Count==records.Length;
            for(int n=0;n<rows.Children.Count;n++){
                var old=((FrameworkElement)rows.Children[n]).Tag as RecentChoice;
                if(old==null){same=false;continue;}
                previous[old.Id]=n;
                if(!same)continue;
                var current=records[n];
                same=old.Id==current.Id && old.Title==current.Title && old.Preview==current.Preview &&
                    old.Target==current.Target && old.Meta==current.Meta;
            }
            // The async refresh often returns the rows already being revealed.
            // Keep them, preserving their animation, hover state and keyboard focus.
            if(same)return;
            rows.Children.Clear();
            int i=0;
            int[] order=RhineOrder(records.Length);
            foreach(var item in records){
                var button=new Button{Style=style,HorizontalContentAlignment=HorizontalAlignment.Stretch,
                    Padding=new Thickness(4,8,4,8),ToolTip=item.Title+"\n"+item.Preview+"\n"+item.Meta};
                var line=new Grid();
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(31)});
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1.06,GridUnitType.Star)});
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star)});
                line.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(60)});
                AddDeskText(line,0,(++i).ToString("00"),12,Muted);
                AddDeskText(line,1,item.Preview,15,Brushes.Black);
                AddDeskText(line,2,String.IsNullOrWhiteSpace(item.Target)?item.Meta:item.Target,14,RhineArt.Ink("#343633"));
                DateTime stamp;
                string date=item.Title.Length>=19 && DateTime.TryParseExact(item.Title.Substring(0,19),"yyyy-MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture,DateTimeStyles.None,out stamp)?stamp.ToString("HH:mm"):"";
                AddDeskText(line,3,date+"    ›",13,Muted);
                button.Content=line;
                button.Click+=delegate {OpenRecent();OpenRecentDetail(item);};
                var host=new Border {Child=button,Tag=item,BorderBrush=RhineArt.Ink("#1A25251E"),
                    BorderThickness=new Thickness(0,i==1?0:1,0,0)};
                rows.Children.Add(host);
                if(!DeskCanAnimate)continue;
                int oldIndex;
                if(previous.TryGetValue(item.Id,out oldIndex)){
                    int delta=oldIndex-i+1;
                    if(delta!=0)DeskCue(host,0,0,Math.Sign(delta)*23,.52);
                }else {
                    RevealDeskRow(line,previous.Count==0?deskFilesSlot+order[i-1]*56:100);
                }
            }
        }
        static void AddDeskText(Grid line,int col,string value,double size,Brush color)
        {
            var block=new TextBlock {Text=value,VerticalAlignment=VerticalAlignment.Center,FontSize=size,Foreground=color,
                TextTrimming=TextTrimming.CharacterEllipsis,Margin=new Thickness(0,0,col==3?0:7,0)};
            Grid.SetColumn(block,col);line.Children.Add(block);
        }

        void SyncDesk(bool busy,bool arrived)
        {
            if(rhineBench==null || rhineMoving)return;
            bool done=workbenchResultReady;
            string left=done?Part<TextBlock>("HomeSourceLanguage").Text:TranslationLanguage.Label(preferences.SecondLanguage);
            string right=done?Part<TextBlock>("HomeLanguages").Text:TranslationLanguage.Label(preferences.FirstLanguage);
            var input=Part<TextBox>("HomeSource");
            if(!done && input.Text.Length>0){
                var detected=LanguageRouting.Recognize(input.Text.Substring(0,Math.Min(280,input.Text.Length)),preferences.FirstLanguage,preferences.SecondLanguage);
                if(detected==preferences.FirstLanguage){right=left;left=TranslationLanguage.Label(detected);}
            }
            bool languageChanged=!Object.Equals(Part<Button>("ChangeLanguages").Content,left);
            Part<Button>("ChangeLanguages").Content=left;
            Desk<Button>("Target").Content=right;
            if(languageChanged && DeskCanAnimate){
                DeskCue("Language",0,0,0,.68);
                DeskCue("Target",34,0,0,.68);
            }
            Desk<Button>("Reverse").IsEnabled=Desk<Button>("ReadTarget").IsEnabled=done;
            // When usage is enabled, keep its one-line slot even between replies.
            var tokens=Part<TextBlock>("HomeTokens");
            tokens.Visibility=!preferences.ShowTokenUsage?Visibility.Collapsed:
                String.IsNullOrEmpty(tokens.Text)?Visibility.Hidden:Visibility.Visible;
            if(!done || arrived){
                if(rhineOutputVoice!=null && speech.Current==rhineOutputVoice)speech.StopFor(rhineBench);
                rhineOutputVoice=null;
            }
            // Report() publishes the reply before SendFor() removes the request.
            // Its final UpdateControls() must not immediately cancel the arrival.
            bool seeking=busy && !done && WorkbenchMatchesInput;
            bool transition=rhineBusy!=seeking;
            bool cleared=deskHasOutput && !done;
            deskHasOutput=done;
            rhineBusy=seeking;
            // The submit button already presents the same pending state. Keep the
            // feedback lane for errors and notices, without pushing the rows down.
            var feedback=Part<TextBlock>("HomeFeedback");
            if(seeking && feedback.Text=="正在翻译…")feedback.Visibility=Visibility.Collapsed;
            if(transition || arrived || cleared)RunDeskMotion(arrived);
            if(arrived || cleared){
                var text=Part<TextBox>("HomeOutput");
                var hint=Part<TextBlock>("HomeOutputHint");
                text.BeginAnimation(OpacityProperty,arrived && DeskCanAnimate?DeskEase(.64,1,0,181):null);
                hint.BeginAnimation(OpacityProperty,cleared && DeskCanAnimate?DeskEase(.5,1,0,168):null);
                if(cleared && Desk<Grid>("Analysis").ActualHeight>0)RevealDeskAnalysis();
            }
            RefreshDeskTerm();
        }
        bool DeskCanAnimate {get {return RhineActive && WorkspaceMotion && rhineBench!=null && rhineBench.IsVisible && WindowState!=WindowState.Minimized;}}
        void PulseDeskPin(string name,int at)
        {
            RhineScope.Exposure(Desk<FrameworkElement>(name),0,1,at+41,1,at+91,.21,at+154,1,at+199,.49,at+266,1);
        }
        // Only labels and instruments phase in. Text, caret, and hit boxes stay still.
        void CalibrateDesk(bool animate,bool entering)
        {
            var band=Desk<Border>("LightBand");
            var drift=(TranslateTransform)((TransformGroup)band.RenderTransform).Children[1];
            if(!animate){
                StopDeskSections();
                foreach(string name in new[]{"SourcePin","TargetPin","FolioPin","LightBand","Source","Output"}){
                    var layer=Desk<FrameworkElement>(name);
                    layer.BeginAnimation(OpacityProperty,null);
                    var shift=layer.RenderTransform as TranslateTransform;
                    if(shift!=null){
                        shift.BeginAnimation(TranslateTransform.YProperty,null);
                        shift.BeginAnimation(TranslateTransform.XProperty,null);
                    }
                }
                drift.BeginAnimation(TranslateTransform.XProperty,null);return;
            }
            RefreshDeskSections(entering);
            // A reply only changes the target side. Never sweep the user's
            // current selection or a new draft with another page-wide glint.
            if(!entering)return;
            double width=Math.Max(rhineBench.ActualWidth,Part<ScrollViewer>("HomeScroll").ActualWidth);
            // Sweep the wide glass after the section plate is in motion, rather
            // than repainting the entire desk during the first navigation frames.
            var pass=new DoubleAnimation(-220,width+Math.Max(120,width*.3),TimeSpan.FromMilliseconds(680)){
                BeginTime=TimeSpan.FromMilliseconds(310),
                FillBehavior=FillBehavior.Stop,EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}};
            drift.BeginAnimation(TranslateTransform.XProperty,pass);
            RhineScope.Exposure(band,0,0,310,0,435,.75,853,.89,986,0);
        }
        void RunDeskMotion(bool reveal,bool entering=false)
        {
            if(rhineBench==null)return;
            bool animate=DeskCanAnimate && !BootCoveringDesk;
            bool showScope=animate && Desk<Grid>("Instrument").Visibility==Visibility.Visible;
            rhineScope.RefreshFlow();
            rhineScope.Sweep(showScope && rhineBusy,showScope && reveal,entering,showScope);
            if(!animate || reveal)CalibrateDesk(animate,entering);
            var scanner=Desk<Grid>("Scanner");
            var line=Desk<Border>("ScanLine");
            var y=line.RenderTransform as TranslateTransform;
            double height=Desk<Grid>("Glass").Height;
            bool tracking=scanner.Visibility==Visibility.Visible && y!=null;
            double from=tracking?y.Y:-32;
            if(y!=null)y.BeginAnimation(TranslateTransform.YProperty,null);
            scanner.BeginAnimation(OpacityProperty,null);
            if(!showScope || entering || Double.IsNaN(height)){
                scanner.Visibility=Visibility.Collapsed;return;}
            if(!reveal && !rhineBusy){
                if(!tracking)return;
                y.Y=from;
                var fade=DeskEase(1,0,0,144);
                fade.Completed+=delegate{if(line.RenderTransform==y)scanner.Visibility=Visibility.Collapsed;};
                scanner.BeginAnimation(OpacityProperty,fade);
                return;
            }
            scanner.Visibility=Visibility.Visible;
            // A quick reply catches the running scan. Continue at the current
            // position instead of starting another line at the top of the glass.
            if(rhineBusy)from=-32;
            double duration=rhineBusy?1150:Math.Max(125,580*(height-from)/(height+32));
            y=new TranslateTransform(0,-32);line.RenderTransform=y;
            var sweep=new DoubleAnimation(from,height,TimeSpan.FromMilliseconds(duration)){
                EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},
                RepeatBehavior=new RepeatBehavior(rhineBusy?2:1),
                FillBehavior=FillBehavior.Stop};
            sweep.Completed+=delegate {if(line.RenderTransform==y)scanner.Visibility=Visibility.Collapsed;};
            y.BeginAnimation(TranslateTransform.YProperty,sweep);
        }


        async void DeskSelectionChanged(object sender,RoutedEventArgs e)
        {
            var box=(TextBox)sender;
            if(rhineTerm!=null){
                Desk<Canvas>("SourceHighlight").Children[0].Opacity=0;
                Desk<Canvas>("OutputHighlight").Children[0].Opacity=0;
            }
            if(box.SelectionLength!=0){
                rhineSelection=box;
                // If another drag catches the drawer on its way out, reverse
                // immediately instead of waiting for the dictionary lookup.
                if(!deskCardOpen && Desk<Grid>("CompactFolio").Visibility==Visibility.Visible)
                    FoldDeskCard(true,true);
            }
            else if(rhineSelection==box){
                rhineSelection=null;
                if(rhineTerm!=null && box.Text.Length!=0 && !workbenchResultReady && DeskCanAnimate){
                    // A new drag first collapses the old selection. Keep its card
                    // until the next gesture arrives, but never delay a real clear.
                    int turn=++rhineWordRevision;
                    await Task.Delay(175);
                    if(turn!=rhineWordRevision || quitting || rhineBench==null)return;
                }
            }
            RefreshDeskTerm(box.SelectionLength>0);
        }
        void DeskScrolled(object sender,ScrollChangedEventArgs e)
        {
            if(e.VerticalChange!=0 || e.HorizontalChange!=0)QueueDeskHighlight();
        }
        void QueueDeskHighlight()
        {
            if(deskHighlightQueued || rhineBench==null)return;
            deskHighlightQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle,new Action(delegate{
                deskHighlightQueued=false;
                if(rhineBench==null || !rhineBench.IsVisible)return;
                DrawDeskHighlight("Source");
                DrawDeskHighlight("Output");
            }));
        }
        void DrawDeskHighlight(string field)
        {
            // An automatic preview must never select or replace text in the editor.
            // Paint underneath the editor, following its own wrapping and scroll offset.
            var canvas=Desk<Canvas>(field+"Highlight");
            var mark=(Border)canvas.Children[0];
            mark.Opacity=0;
            if(rhineTerm==null || String.IsNullOrWhiteSpace(rhineTerm.Word))return;
            var editor=Part<TextBox>("Home"+field);
            if(!editor.IsVisible || editor.ActualWidth<=0)return;
            int at=-1;
            if(rhineSelection!=null){
                if(rhineSelection!=editor || editor.IsSelectionActive)return;
                int startIndex=editor.SelectedText.IndexOf(rhineTerm.Word,StringComparison.OrdinalIgnoreCase);
                if(startIndex<0)return;
                at=editor.SelectionStart+startIndex;
            }else{
                foreach(Match m in deskWord.Matches(editor.Text)){
                    if(m.Index>680)break;
                    if(!String.Equals(m.Value,rhineTerm.Word,StringComparison.OrdinalIgnoreCase))continue;
                    at=m.Index;break;
                }
            }
            if(at<0 || at+rhineTerm.Word.Length>editor.Text.Length)return;
            var start=editor.GetRectFromCharacterIndex(at);
            var last=editor.GetRectFromCharacterIndex(at+rhineTerm.Word.Length-1,true);
            if(start.IsEmpty || last.IsEmpty || Math.Abs(start.Y-last.Y)>1 || last.X<=start.X)return;
            mark.Width=last.X-start.X;mark.Height=start.Height;
            Canvas.SetLeft(mark,start.X);Canvas.SetTop(mark,start.Y);
            mark.Opacity=1;
        }
        static readonly Regex deskWord=new Regex(@"(?<![\p{L}\p{M}])[a-zA-Z]+(?:[-’'][a-zA-Z]+)*(?![\p{L}\p{M}])",
            RegexOptions.CultureInvariant|RegexOptions.Compiled);

        // Looking around a sentence must not issue requests. Use the built-in glossary,
        // with an explicit selection taking precedence over an automatic preview.
        static VocabEntry LocalSpecimen(string selected,string sample)
        {
            string term=selected;
            FamilyWord gloss=null;
            if(term.Length==0){
                foreach(Match match in deskWord.Matches(sample)){
                    if(match.Length>62 || match.Length<3)continue;
                    var item=Morphology.English.Entry(match.Value.ToLowerInvariant());
                    if(item==null || (gloss!=null && item.Rank<=gloss.Rank))continue;
                    gloss=item;term=item.Word;
                }
                if(gloss==null)return null;
            }else{
                var match=deskWord.Match(term);
                if(!match.Success || match.Length!=term.Length)return null;
                gloss=Morphology.English.Entry(term.ToLowerInvariant());
            }
            var existing=VocabStore.Local.Snapshot(term);
            if(existing!=null)return existing;
            return new VocabEntry {Word=term,Key=VocabStore.NormalizeKey(term),Ipa=Pronunciation.Lookup(term),
                Translation=gloss==null?null:gloss.Gloss};
        }

        async void RefreshDeskTerm(bool picked=false)
        {
            if(rhineBench==null || rhineMoving)return;
            int stamp=++rhineWordRevision;
            if(!rhineBench.IsVisible)return;
            var box=rhineSelection;
            string selected=box!=null && box.SelectionLength<=64?box.SelectedText.Trim():"";
            var reading=workbenchResultReady?workbenchReading:null;
            string sample=reading==null?"":reading.StudyText??"";
            if(sample.Length>650)sample=sample.Substring(0,650);
            string word=reading==null?null:reading.DictionaryWord;
            bool local=preferences.FirstLanguage=="zh" && preferences.SecondLanguage=="en";
            if((selected.Length==0 && (sample.Length==0 || box!=null)) || (!local && word==null)){
                ShowDeskTerm(null);return;
            }
            await Task.Delay(selected.Length>0?105:60);
            if(stamp!=rhineWordRevision || quitting || rhineBench==null)return;
            VocabEntry entry=null;
            try {
                if(!String.IsNullOrWhiteSpace(word) && (selected.Length==0 || String.Equals(selected,word,StringComparison.OrdinalIgnoreCase))){
                    entry=new VocabEntry{Word=word,Key=VocabStore.NormalizeKey(word),Ipa=reading.Result.ipa,
                        Translation=reading.Result.direction==reading.SecondLanguage+"-"+reading.FirstLanguage?
                        reading.Result.Plain:reading.Selection};
                }else if(local)entry=await Task.Run(()=>LocalSpecimen(selected,sample));
                if(stamp==rhineWordRevision && !quitting && rhineBench!=null)ShowDeskTerm(entry,picked);
            }
            catch(StudyStorageException ex){if(stamp==rhineWordRevision && rhineBench!=null)SetWorkbenchFeedback(ex.Message);}
        }

        void ShowDeskTerm(VocabEntry entry,bool picked=false)
        {
            var title=Desk<TextBlock>("Word");
            var phonetic=Desk<TextBlock>("Sound");
            var meaning=Desk<TextBlock>("Meaning");
            var folio=Desk<Grid>("Folio");
            var compact=Desk<Grid>("CompactFolio");
            bool local=preferences.FirstLanguage=="zh" && preferences.SecondLanguage=="en";
            bool changed=(rhineTerm==null)!=(entry==null) || (entry!=null && (rhineTerm.Word!=entry.Word || rhineTerm.Translation!=entry.Translation));
            if(changed){
                if(rhineVoice!=null && speech.Current==rhineVoice)speech.StopFor(rhineBench);
                rhineVoice=null;
            }
            rhineTerm=entry;
            if(folio.Parent==compact && entry==null && compact.Visibility==Visibility.Visible && DeskCanAnimate){
                // Keep the outgoing term on the paper while it closes, even when
                // both SelectionChanged and TextChanged fire for a single edit.
                if(deskCardOpen)FoldDeskCard(false,true);
                QueueDeskHighlight();
                return;
            }
            title.Text=entry==null?(local?"选中单词":"词汇解析"):entry.Word;
            phonetic.Text=entry==null?"":preferences.SecondLanguage=="en"?Pronunciation.EnglishDisplay(entry.Ipa)??"":entry.Ipa??"";
            string gloss=entry==null?"":entry.PrimaryMeaning();
            meaning.Text=entry==null?(local?"在原文或译文中选取英语单词":"翻译单个词语，查看释义"):
                String.IsNullOrEmpty(gloss)?"本地词库暂无释义":gloss;
            if(entry==null)folio.ToolTip=null;
            else folio.ToolTip=entry.Word+"   "+phonetic.Text+"\n"+meaning.Text;
            phonetic.Visibility=String.IsNullOrEmpty(phonetic.Text)?Visibility.Collapsed:Visibility.Visible;
            Desk<TextBlock>("FolioLabel").Text=entry==null?"LEX   /   —":preferences.SecondLanguage.ToUpperInvariant()+"   /   01";
            Desk<Button>("SaveWord").Visibility=Desk<Button>("ReadWord").Visibility=entry==null?Visibility.Collapsed:Visibility.Visible;
            if(folio.Parent==compact && deskCardOpen!=(entry!=null))
                FoldDeskCard(entry!=null,true);
            UpdateDeskFlag();
            QueueDeskHighlight();
            if((changed || picked && entry!=null) && folio.IsVisible && DeskCanAnimate){
                if(changed)RevealDeskFolio(false);
                else PulseDeskPin("FolioPin",0);
                // The result scan already illuminates the automatic preview.
                if(picked && entry!=null && rhineScope.IsVisible)rhineScope.FocusPoint(true);
            }
        }
        void UpdateDeskFlag()
        {
            if(rhineTerm==null)return;
            var button=Desk<Button>("SaveWord");
            bool saved=VocabStore.Local.Contains(rhineTerm.Word);
            button.IsEnabled=saved || !String.IsNullOrWhiteSpace(rhineTerm.PrimaryMeaning());
            button.ToolTip=saved?"从生词本移除":button.IsEnabled?"加入生词本":"翻译后可收藏";
            AutomationProperties.SetName(button,button.ToolTip.ToString());
            Desk<Shape>("Flag").Fill=saved?RhineArt.Ink("#BFE526"):Brushes.Transparent;
        }
        void UpdateDeskSound()
        {
            if(rhineBench==null)return;
            Desk<Button>("ReadTarget").Foreground=rhineOutputVoice!=null && speech.Current==rhineOutputVoice?
                RhineArt.Ink("#C7520D"):Brushes.Black;
            Desk<Button>("ReadWord").Foreground=rhineVoice!=null && speech.Current==rhineVoice?
                RhineArt.Ink("#C7520D"):Brushes.Black;
        }
        async void SpeakDesk(bool word)
        {
            Reading source;
            if(word){
                if(rhineTerm==null)return;
                if(rhineVoice==null){
                    var term=new Reading{Selection=rhineTerm.Word,Before="",After="",FirstLanguage=preferences.FirstLanguage,
                        SecondLanguage=preferences.SecondLanguage,SourcePronunciation=rhineTerm.Ipa};
                    term.Result=new Translation{direction=term.SecondLanguage+"-"+term.FirstLanguage,ipa=rhineTerm.Ipa};
                    rhineVoice=term;
                }
                source=rhineVoice;
            }else{
                if(!workbenchResultReady)return;
                if(rhineOutputVoice==null){
                    var original=workbenchReading;
                    bool reverse=original.Result.direction==original.SecondLanguage+"-"+original.FirstLanguage;
                    rhineOutputVoice=new Reading {Selection=original.Selection,Result=original.Result,
                        FirstLanguage=reverse?original.SecondLanguage:original.FirstLanguage,
                        SecondLanguage=reverse?original.FirstLanguage:original.SecondLanguage};
                }
                source=rhineOutputVoice;
            }
            var owner=rhineBench;
            string error=await speech.Toggle(source,owner);
            if(error!=null && owner==rhineBench && owner.IsVisible)SetWorkbenchFeedback(error);
        }
    }
}
