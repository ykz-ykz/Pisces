using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Forms = System.Windows.Forms;

namespace Pisces
{
    internal sealed partial class LensWindow : Window
    {
        enum CaptureKind { Selection, Screenshot, ClipboardText }
        internal const string Caption = "Pisces";
        readonly Grid view;
        readonly Forms.NotifyIcon tray;
        readonly System.Drawing.Icon icon;
        readonly Dictionary<string,int> registered = new Dictionary<string,int>();
        readonly StackPanel paper;
        readonly TextBox question;
        readonly TextBlock status;
        Reading reading;
        BitmapImage screenshot;
        readonly Dictionary<Reading,CancellationTokenSource> requests = new Dictionary<Reading,CancellationTokenSource>();
        HwndSource host;
        readonly Dictionary<TranslationBubble,Reading> bubbles = new Dictionary<TranslationBubble,Reading>();
        readonly List<TranslationBubble> bubbleOrder=new List<TranslationBubble>();
        bool reflowQueued;
        readonly SpeechPlayback speech=new SpeechPlayback();
        Preferences preferences = new Preferences();
        bool capturing, editing, quitting, showSource;
        FrozenScreen frozenScreen;
        Snip activeSnip;
        bool openAfterCapture, settingsAfterCapture;
        static readonly Brush Accent = new SolidColorBrush(Color.FromRgb(93, 76, 146));
        static readonly Brush Tint = new SolidColorBrush(Color.FromRgb(232, 226, 244));
        static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(102, 101, 121));

        T Part<T>(string name) where T : FrameworkElement { return (T)view.FindName(name); }
        void Click(string name, Action action) { Part<Button>(name).Click += delegate { action(); }; }
        public LensWindow()
        {
            Title = Caption;
            var workArea=SystemParameters.WorkArea;
            MinWidth=Math.Min(410,workArea.Width); MinHeight=Math.Min(355,workArea.Height);
            Width=Math.Min(852,workArea.Width); Height=Math.Min(630,workArea.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Pisces.Reader.xaml"))
                view = (Grid)XamlReader.Load(stream);
            Content = view;
            paper = Part<StackPanel>("Paper");
            question = Part<TextBox>("Question");
            status = Part<TextBlock>("Status");
            icon = System.Drawing.Icon.ExtractAssociatedIcon(Forms.Application.ExecutablePath);
            Icon = Imaging.CreateBitmapSourceFromHIcon(icon.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            tray = new Forms.NotifyIcon { Icon = icon, Text = Caption, Visible = true, ContextMenuStrip = new Forms.ContextMenuStrip() };
            tray.ContextMenuStrip.Items.Add("打开 Pisces", null, delegate { RequestOpen(false); });
            tray.ContextMenuStrip.Items.Add("最近翻译",null,delegate { OpenRecent(); });
            tray.ContextMenuStrip.Items.Add("Token 用量记录", null, delegate { OpenUsageHistory(); });
            tray.ContextMenuStrip.Items.Add("截图翻译", null, async delegate { await CaptureSource(CaptureKind.Screenshot); });
            tray.ContextMenuStrip.Items.Add("翻译已复制的文字", null, async delegate { await CaptureSource(CaptureKind.ClipboardText); });
            tray.ContextMenuStrip.Items.Add("关于与致谢",null,delegate {OpenAbout();});
            tray.ContextMenuStrip.Items.Add("退出", null, delegate { quitting = true; Close(); });
            tray.DoubleClick += delegate { RequestOpen(false); };

            WireWorkspace();
            WireUpdates();
            var brand=Part<StackPanel>("Brand");
            brand.MouseRightButtonUp+=delegate(object sender,MouseButtonEventArgs e){e.Handled=true;OpenAbout();};
            Click("SnipHome", async delegate { await CaptureSource(CaptureKind.Screenshot); });
            Click("NewSnip", async delegate { await CaptureSource(CaptureKind.Screenshot); });
            Click("FromClipboard",async delegate { await CaptureSource(CaptureKind.ClipboardText); });
            Click("Pin", delegate {
                Topmost = !Topmost;
                Part<Button>("Pin").Tag = Topmost ? "active" : null;
                Part<Button>("Pin").ToolTip = Topmost ? "取消置顶" : "窗口置顶";
            });
            Click("Config", Settings);
            WireUsage();
            Click("OpenRecent",OpenRecent);
            Click("CloseRecent",CloseRecent);
            Click("Resume",delegate{CloseRecent();ShowReader();});
            Part<ComboBox>("RecentPicker").SelectionChanged+=delegate{
                if(RecentOpen && !updatingRecent)LoadRecent();
            };
            Click("Save", SaveSettings);
            Click("Cancel", CloseSettings);
            Click("Copy", CopyTranslation);
            speech.Changed+=UpdateSpeechButton;
            Click("ReadAloud",async delegate {
                var source=reading;
                string error=await speech.Toggle(source);
                if(error!=null && source==reading)status.Text=error;
            });
            Click("Source", delegate { SetTab(true); });
            Click("Translated", delegate { SetTab(false); });
            Click("Send", async delegate { await Send(); });
            WireApiSettings();
            WireLanguagePickers();
            WireSpeechSettings();
            foreach (var fieldName in new[]{"SelectShortcut","SnipShortcut"})
                Part<TextBox>(fieldName).GotKeyboardFocus += delegate(object sender, KeyboardFocusChangedEventArgs e) {
                    ((TextBox)sender).SelectAll();
                };
            question.TextChanged += delegate { UpdateControls(); };
            question.KeyDown += async delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { e.Handled = true; await Send(); }
            };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if(RecentOpen){
                    if(e.Key==Key.Escape && !Part<ComboBox>("RecentPicker").IsDropDownOpen){CloseRecent();e.Handled=true;}
                    return;
                }
                if(UsageOpen){
                    if(e.Key==Key.Escape && !Part<ComboBox>("UsageMonth").IsDropDownOpen){BackInUsage();e.Handled=true;}
                    return;
                }
                if (!editing) return;
                if (composing || e.Key==Key.ImeProcessed || Part<System.Windows.Controls.Primitives.Popup>("ModelPopup").IsOpen ||
                    Part<ComboBox>("ProviderPreset").IsDropDownOpen || Part<ComboBox>("SpeechKeyProfiles").IsDropDownOpen ||
                    Part<ComboBox>("ProfilePicker").IsDropDownOpen || Part<ComboBox>("FirstLanguagePicker").IsDropDownOpen ||
                    Part<ComboBox>("SecondLanguagePicker").IsDropDownOpen || Part<ComboBox>("SpeechSource").IsDropDownOpen ||
                    Part<ComboBox>("SpeechRegion").IsDropDownOpen || Part<ComboBox>("ThinkingPicker").IsDropDownOpen) return;
                var field = ShortcutField();
                var pressed = e.Key == Key.System ? e.SystemKey : e.Key;
                var mods = Keyboard.Modifiers;
                if (field != null && !Shortcut.IsModifier(pressed) &&
                    ((mods & ~ModifierKeys.Shift)!=0 || (pressed>=Key.F1 && pressed<=Key.F24)))
                {
                    var gesture = ((mods & ModifierKeys.Control)!=0 ? "Ctrl+" : "") +
                        ((mods & ModifierKeys.Alt)!=0 ? "Alt+" : "") + ((mods & ModifierKeys.Shift)!=0 ? "Shift+" : "") +
                        ((mods & ModifierKeys.Windows)!=0 ? "Win+" : "") + new KeyConverter().ConvertToInvariantString(pressed);
                    field.Text = gesture;
                    field.SelectAll();
                    e.Handled = true;
                }
                else if (mods==ModifierKeys.None && e.Key == Key.Escape) {
                    if(Part<StackPanel>("AddProviderPanel").IsVisible)HideProviderPicker();
                    else {SuspendSettings();Part<Button>("Config").Focus();}
                    e.Handled = true;
                }
                else if (mods==ModifierKeys.Control && e.Key == Key.S) { SaveSettings(); e.Handled = true; }
            };
            try { preferences = Preferences.Decode(Credentials.Load()); status.Text = ApiHint(); }
            catch { status.Text = "无法读取账户设置，请打开设置重新配置。"; }
            speech.Configure(preferences);
            UpdateHints();
            UpdateControls();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            host = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            host.AddHook(WindowMessage);
            AttachAboutMenu(host.Handle);
            foreach(var name in new[]{preferences.SelectKey, preferences.SnipKey})
                if (!Reserve(name)) status.Text = name + " 已被占用，可在设置中更换。";
        }
        bool Reserve(string name)
        {
            if (registered.ContainsKey(name)) return true;
            var shortcut = Shortcut.Parse(name);
            int id = 1;
            while (registered.ContainsValue(id)) id++;
            if (!Native.RegisterHotKey(host.Handle,id,0x4000u | shortcut.Modifiers,shortcut.VirtualKey)) return false;
            registered.Add(name,id);
            return true;
        }
        void ReleaseUnused()
        {
            foreach(var name in registered.Keys.Where(n => n!=preferences.SelectKey && n!=preferences.SnipKey).ToArray())
            {
                Native.UnregisterHotKey(host.Handle,registered[name]);
                registered.Remove(name);
            }
        }
        TextBox ShortcutField()
        {
            var field = Keyboard.FocusedElement as TextBox;
            return field != null && (field.Name=="SelectShortcut" || field.Name=="SnipShortcut") ? field : null;
        }
        void UpdateHints()
        {
            var api=preferences.Active;
            string first=TranslationLanguage.Label(preferences.FirstLanguage);
            Part<TextBlock>("HomeLanguages").Text=first;
            Part<TextBlock>("ReverseLabel").Text=first+"原文译入";
            Part<TextBlock>("HomeReverse").Text=TranslationLanguage.Label(preferences.SecondLanguage);
            Part<TextBlock>("HomeModelId").Text=api==null || String.IsNullOrWhiteSpace(api.Model)?"尚未配置":api.Model;
            Part<Button>("Config").ToolTip=api==null?"设置 · 暂无 API":"设置 · "+api.Name+" / "+api.Model;
            Part<TextBlock>("SelectHint").Text = preferences.SelectKey;
            Part<TextBlock>("SnipHint").Text = preferences.SnipKey;
            Part<Button>("NewSnip").ToolTip = "截图翻译 · " + preferences.SnipKey;
        }
        IntPtr WindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // Native title bar / system icon right-click, or the command in the Alt+Space menu.
            if(msg==0x00A4 && (wParam.ToInt32()==2 || wParam.ToInt32()==3)){handled=true;return IntPtr.Zero;}
            if((msg==0x00A5 && (wParam.ToInt32()==2 || wParam.ToInt32()==3)) ||
                (msg==0x0112 && (wParam.ToInt64() & 0xfff0)==AboutCommand))
            {
                handled=true;
                Dispatcher.BeginInvoke(new Action(OpenAbout));
                return IntPtr.Zero;
            }
            if(msg==0x007e && !reflowQueued) // WM_DISPLAYCHANGE
            {
                reflowQueued=true;
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle,new Action(delegate {
                    reflowQueued=false;
                    var placed=new List<System.Drawing.Rectangle>();
                    foreach(var popup in bubbleOrder)
                    {
                        if(!popup.IsVisible || popup.ClosingNow)continue;
                        popup.ReflowAfterDisplayChange(placed.ToArray());
                        placed.Add(popup.OccupiedBounds);
                    }
                }));
            }
            if (msg == 0x0312)
            {
                handled = true;
                var name = registered.FirstOrDefault(pair => pair.Value==wParam.ToInt32()).Key;
                if (name==null) return IntPtr.Zero;
                if (editing)
                {
                    var field = ShortcutField();
                    if(field!=null && IsActive){field.Text=name;field.SelectAll();return IntPtr.Zero;}
                }
                var kind=name==preferences.SnipKey ? CaptureKind.Screenshot : CaptureKind.Selection;
                var window=Native.GetForegroundWindow();
                var point=Forms.Cursor.Position;
                Dispatcher.BeginInvoke(new Action(async delegate { await CaptureSource(kind,window,point); }));
            }
            return IntPtr.Zero;
        }
        void Reveal(bool nearCursor)
        {
            if (quitting) return;
            Show();
            WindowState = WindowState.Normal;
            if (nearCursor)
            {
                // Place in physical pixels so monitors with different scale factors share one coordinate system.
                var p = Forms.Cursor.Position;
                var bounds = Forms.Screen.FromPoint(p).WorkingArea;
                var scale = host.CompositionTarget.TransformToDevice;
                int x = Math.Max(bounds.Left, Math.Min(p.X + 16, bounds.Right - (int)(ActualWidth * scale.M11)));
                int y = Math.Max(bounds.Top, Math.Min(p.Y + 16, bounds.Bottom - (int)(ActualHeight * scale.M22)));
                Native.SetWindowPos(host.Handle, IntPtr.Zero, x, y, 0, 0, 0x15);
            }
            Activate();
        }
        internal void RequestOpen(bool settings)
        {
            if (quitting) return;
            if (capturing)
            {
                openAfterCapture = true;
                settingsAfterCapture |= settings;
                if(frozenScreen!=null)frozenScreen.Close();
                return;
            }
            Reveal(false);
            if(settings){CloseRecent();CloseUsageHistory();if(!editing)Settings();}
        }
        void ShowHome()
        {
            CloseRecent();
            CloseUsageHistory();
            Part<Grid>("Home").Visibility = Visibility.Visible;
            Part<Grid>("Reader").Visibility = Visibility.Collapsed;
            var unavailable = new[]{preferences.SelectKey,preferences.SnipKey}.FirstOrDefault(n=>!registered.ContainsKey(n));
            status.Text = unavailable!=null ? unavailable+" 已被占用，可在设置中更换。" :
                ApiHint();
            UpdateControls();
            Reveal(false);
        }
        void ShowReader()
        {
            Part<Grid>("Home").Visibility = Visibility.Collapsed;
            Part<Grid>("Reader").Visibility = Visibility.Visible;
            if (reading != null && reading.Result != null) status.Text = "";
            UpdateControls();
        }
        TranslationBubble[] WindowsFor(Reading source)
        {
            return bubbles.Where(pair=>pair.Value==source && !pair.Key.ClosingNow).Select(pair=>pair.Key).ToArray();
        }
        async Task StartTranslation(Reading next, System.Drawing.Point point, TranslationBubble parent, bool showPopup, FamilyWord familyWord=null,bool keepSource=false)
        {
            if(quitting)return;
            next.Model=preferences.ActiveRoute;
            next.FirstLanguage=preferences.FirstLanguage;
            next.SecondLanguage=preferences.SecondLanguage;
            if(familyWord!=null && next.FirstLanguage=="zh" && next.SecondLanguage=="en")
            {
                next.FamilyGloss=familyWord.Gloss;
                next.Result=Translation.Single(next,"en-zh",familyWord.Gloss,null);
                next.History.Add(Reading.Turn("model_output",familyWord.Gloss));
            }
            var source=bubbles.Values.Concat(new[]{reading}).FirstOrDefault(r=>r!=null && r.MatchesText(next)) ?? next;
            if(!keepSource)ReplaceReading(source);
            if(source.Result!=null && next.Image==null)
                RecentStore.Local.Save(RecentTranslation.Text(familyWord==null?"本地复用":"词族翻译",next,source.Result));
            if(showPopup)
            {
                if(!keepSource && next.Image==null && !editing && !UsageOpen && !RecentOpen)Hide();
                ShowBubble(source,point,parent,familyWord!=null);
            }
            if(next.Image!=null){CloseUsageHistory();Reveal(true);}
            if(source.Result==null)await SendFor(source,null);
        }
        void ShowBubble(Reading source,System.Drawing.Point point,TranslationBubble parent,bool openDictionary=false)
        {
            var popup=new TranslationBubble(point,delegate {
                SuspendSettings();CloseRecent();CloseUsageHistory();ReplaceReading(source);ShowReader();Reveal(false);
            },CopyText,LoadEntry,speech);
            popup.Regenerate=()=>SendFor(source,null,true);
            popup.SetRequestBusy(requests.ContainsKey(source));
            popup.GenerateMorph=(word,token)=>{
                var profile=preferences.Active;
                if(profile==null || !profile.HasCredentials())throw new InvalidOperationException(ApiHint());
                return GeneratedMorphology.Generate(word,profile,token);
            };
            popup.OpenDictionaryOnDisplay=openDictionary;
            popup.SetShowTokenUsage(preferences.ShowTokenUsage);
            popup.AtlasRequested+=(word,gloss,index,generated)=>{
                var bounds=popup.ScreenBounds;
                var origin=new System.Drawing.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
                var atlas=new TranslationBubble(origin,delegate{},null,null,speech);
                atlas.ConfigureAtlas(word,gloss,index,generated);
                PlaceBubble(atlas,origin,popup);atlas.Show();
            };
            PlaceBubble(popup,point,parent);
            bubbles.Add(popup,source);
            popup.FamilyRequested+=async item=>{
                var bounds=popup.ScreenBounds;
                await StartTranslation(new Reading{Selection=item.Word,Anchor=Forms.Cursor.Position},new System.Drawing.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2),popup,true,item);
            };
            popup.Closed+=delegate {bubbles.Remove(popup);CancelIfUnused(source);};
            if(source.Result!=null) popup.Display(source,Gemini.Usage.LocalReuse(source.Result.ModelId));
            popup.Show();
        }
        void PlaceBubble(TranslationBubble popup,System.Drawing.Point point,TranslationBubble parent)
        {
            popup.WordRequested+=async next=>{
                var bounds=popup.ScreenBounds;
                await StartTranslation(next,new System.Drawing.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2),popup,true);
            };
            var open=bubbleOrder.Where(b=>b.IsVisible && !b.ClosingNow).ToArray();
            if(parent==null)parent=open.FirstOrDefault(b=>b.OpenedAt(point));
            var occupied=open.Select(b=>b.OccupiedBounds).ToArray();
            var adjacent=popup.PlaceNear(point,parent==null ? System.Drawing.Rectangle.Empty : parent.ScreenBounds,occupied);
            if(parent==null && !adjacent.IsEmpty)parent=open[Array.IndexOf(occupied,adjacent)];
            popup.OpenedFrom=parent;
            bubbleOrder.Add(popup);
            popup.Closed+=delegate {
                bubbleOrder.Remove(popup);
                foreach(var child in bubbleOrder)if(child.OpenedFrom==popup)child.OpenedFrom=null;
            };
        }
        void CancelIfUnused(Reading source)
        {
            CancellationTokenSource operation;
            if(source!=null && source!=reading && !bubbles.ContainsValue(source) && requests.TryGetValue(source,out operation))
                operation.Cancel();
        }
        async Task<DictionaryEntry> LoadEntry(Reading source, CancellationToken token)
        {
            var profile=preferences.Active;
            if(profile==null) throw new InvalidOperationException(ApiHint());
            string model=profile.Route;
            if (source.Entry!=null && source.Entry.Model==model) return source.Entry;
            if (!profile.HasCredentials()) throw new InvalidOperationException("请先在设置中填写 API Key。");
            var entry=await Gemini.Define(source,profile,token);
            token.ThrowIfCancellationRequested();
            source.Entry=entry;
            return entry;
        }
        async Task<Gemini.Answer> TranslateScreen(ImageBlock[] blocks,string activity,CancellationToken token)
        {
            var profile=preferences.Active;
            if(profile==null || !profile.HasCredentials())throw new InvalidOperationException(ApiHint());
            var answer=await ScreenTranslation.Translate(blocks,preferences.FirstLanguage,preferences.SecondLanguage,profile,token,activity);
            token.ThrowIfCancellationRequested();
            return answer;
        }
        async Task CaptureSource(CaptureKind kind,IntPtr hotkeyWindow=default(IntPtr),System.Drawing.Point? hotkeyPoint=null)
        {
            bool image=kind==CaptureKind.Screenshot;
            if(kind==CaptureKind.Selection && !capturing && !quitting){
                IntPtr foreground=Native.GetForegroundWindow();
                var local=host!=null && host.Handle==foreground ? (Window)this :
                    about!=null && new WindowInteropHelper(about).Handle==foreground?(Window)about:
                    updateWindow!=null && new WindowInteropHelper(updateWindow).Handle==foreground?updateWindow:null;
                if(local!=null && (hotkeyWindow==IntPtr.Zero || hotkeyWindow==foreground)){
                    Reading selected;
                    try {selected=WorkspaceSelection.Read(local,foreground,hotkeyPoint??Forms.Cursor.Position,preferences.ExpandWords);}
                    catch(ArgumentException ex){WorkspaceSelection.Notice(local,ex.Message);return;}
                    if(selected!=null)await StartTranslation(selected,selected.Anchor.Value,null,true,keepSource:true);
                    else if(local==this && !editing && !UsageOpen && !RecentOpen)ShowHome();
                    return;
                }
            }
            if(!quitting && kind==CaptureKind.Selection && frozenScreen!=null && hotkeyWindow==frozenScreen.Handle &&
                hotkeyWindow==Native.GetForegroundWindow()){
                var selection=frozenScreen.ReadPanelSelection(preferences.ExpandWords);
                if(selection!=null)await StartTranslation(selection,selection.Anchor.Value,null,true);
                return;
            }
            if (capturing || editing || quitting) return;
            capturing = true;
            bool visible = IsVisible;
            TranslationBubble[] hiddenForScreenshot = {};
            Reading next = null;
            try
            {
                if (image)
                {
                    hiddenForScreenshot=bubbleOrder.Where(b=>b.IsVisible && !b.ClosingNow).ToArray();
                    var hidden=Task.WhenAll(hiddenForScreenshot.Select(popup=>popup.HideForCapture()));
                    Hide();
                    await Task.WhenAll(hidden,Task.Delay(200));
                    if (quitting) return;
                    using (var picker = new Snip())
                    {
                        activeSnip=picker;
                        if (picker.ShowDialog() == Forms.DialogResult.OK && !quitting)
                        {
                            frozenScreen=new FrozenScreen(picker.SelectedScreen,picker.TakeScreenCopy(),picker.SelectedArea,preferences.FirstLanguage,preferences.SecondLanguage,TranslateScreen){
                                ShowUsage=preferences.ShowTokenUsage,SelectKey=preferences.SelectKey};
                        }
                        activeSnip=null;
                    }
                    if(frozenScreen!=null)
                    {
                        // Release other monitors as soon as the picker hands off its frozen frame.
                        var bounds=frozenScreen.MonitorBounds;
                        foreach(var popup in hiddenForScreenshot)
                            if(bubbleOrder.Contains(popup) && !popup.ClosingNow && !bounds.IntersectsWith(popup.ScreenBounds))popup.Show();
                        if(visible && Forms.Screen.FromHandle(host.Handle).Bounds!=bounds)Show();
                        frozenScreen.Show();
                        await frozenScreen.ClosedTask;
                        if(visible && !quitting && !IsVisible)Show();
                        return;
                    }
                    if (visible && !quitting) Reveal(false);
                    return;
                }
                else if(kind==CaptureKind.ClipboardText)
                {
                    string value;
                    try { value=Clipboard.GetText(); }
                    catch(System.Runtime.InteropServices.ExternalException) { throw new InvalidOperationException("剪贴板正被占用，请稍后再试。"); }
                    if(String.IsNullOrWhiteSpace(value)) throw new InvalidOperationException("请先在原应用中复制要翻译的文字。");
                    if(value.Length>SelectionCapture.MaxSelection) throw new ArgumentException("复制的文字超过 4096 字符，请缩短后重试。");
                    next=new Reading { Selection=value, Before="", After="", UsageActivity="剪贴板翻译" };
                }
                else
                {
                    var window = hotkeyWindow==IntPtr.Zero ? Native.GetForegroundWindow() : hotkeyWindow;
                    if(window!=Native.GetForegroundWindow())return;
                    var point = hotkeyPoint ?? Forms.Cursor.Position;
                    bool expand = preferences.ExpandWords;
                    using(var capture=new CancellationTokenSource())
                    {
                        try
                        {
                            var token=capture.Token;
                            bool ctrlCReserved=registered.ContainsKey("Ctrl+C"),ctrlInsertReserved=registered.ContainsKey("Ctrl+Insert");
                            var read = Task.Run(() => SelectionCapture.ReadForHotkey(window,point,expand,token,ctrlCReserved,ctrlInsertReserved));
                            var completed = await Task.WhenAny(read,Task.Delay(5000,token));
                            if (Native.GetForegroundWindow() != window) return;
                            if (completed != read) throw new InvalidOperationException("读取选区超时，请重试或按 " + preferences.SnipKey + " 截图。");
                            next = await read;
                        }
                        finally { capture.Cancel(); }
                    }
                    if (next == null) { ShowHome(); return; }
                }
                if (quitting) return;
            }
            catch (Exception ex)
            {
                Reveal(false);
                status.Text = ex is ArgumentException || ex is InvalidOperationException ? ex.Message : "读取失败，请重选或使用截图。";
                return;
            }
            finally
            {
                activeSnip=null;
                if(frozenScreen!=null)
                {
                    if(!frozenScreen.IsDisposed)frozenScreen.Dispose();
                    frozenScreen=null;
                }
                capturing = false;
                foreach(var popup in hiddenForScreenshot)
                    if(!quitting && bubbleOrder.Contains(popup) && !popup.ClosingNow && !popup.IsVisible)popup.Show();
                if (openAfterCapture)
                {
                    bool settings = settingsAfterCapture;
                    openAfterCapture = settingsAfterCapture = false;
                    QueueOpen(settings);
                }
            }
            await StartTranslation(next,next.Anchor ?? Forms.Cursor.Position,null,true);
        }
        void QueueOpen(bool settings)
        {
            Dispatcher.BeginInvoke(new Action(()=>RequestOpen(settings)));
        }
        void ReplaceReading(Reading next)
        {
            if(reading==next)return;
            var previous=reading;
            if(previous!=null)previous.Draft=question.Text;
            reading = next;
            CancelIfUnused(previous);
            screenshot = null;
            if (next.Image != null)
            {
                using (var stream = new MemoryStream(next.Image))
                {
                    screenshot = new BitmapImage();
                    screenshot.BeginInit();
                    screenshot.CacheOption = BitmapCacheOption.OnLoad;
                    screenshot.StreamSource = stream;
                    screenshot.EndInit();
                    screenshot.Freeze();
                }
            }
            question.Text=next.Draft ?? "";
            ShowReader();
            SetTab(false);
            status.Text=next.Status ?? "";
        }
        void SetTab(bool source)
        {
            showSource = source;
            Part<Button>("Source").Background = source ? Tint : Brushes.Transparent;
            Part<Button>("Translated").Background = source ? Brushes.Transparent : Tint;
            Render();
            Part<ScrollViewer>("Scroll").ScrollToTop();
        }
        static TextBox Selectable(string text, double size)
        {
            return new TextBox { Text = text, FontSize = size, IsReadOnly = true, IsReadOnlyCaretVisible = false,
                TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                Padding = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }
        void Render()
        {
            paper.Children.Clear();
            if (reading == null) return;
            if (showSource)
            {
                if (screenshot != null) paper.Children.Add(new Image { Source = screenshot, Stretch = Stretch.Uniform });
                else
                {
                    var source = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 16, LineHeight = 26 };
                    source.Inlines.Add(new Run(reading.Before) { Foreground = Muted });
                    var selected = new Run(reading.Selection) { Background = Tint, Foreground = Accent };
                    source.Inlines.Add(selected);
                    source.Inlines.Add(new Run(reading.After) { Foreground = Muted });
                    paper.Children.Add(source);
                    Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(delegate {
                        if (showSource && source.IsLoaded) selected.BringIntoView();
                    }));
                }
            }
            else if (reading.Result != null)
            {
                var result = reading.Result;
                if (screenshot != null && result.blocks.All(b => b.Positioned))
                    paper.Children.Add(new BlockPanel(result.blocks, (double)screenshot.PixelHeight / screenshot.PixelWidth));
                else TableLayout.Populate(paper, result.Plain, text => Selectable(text, 18));
                if (!String.IsNullOrWhiteSpace(result.ipa))
                    paper.Children.Add(new TextBlock { Text = result.ipa, Foreground = Muted, Margin = new Thickness(0,3,0,4) });
                for(int i=1;i+1<reading.History.Count;i+=2)
                    AppendTurn(new KeyValuePair<string,string>(reading.History[i].Value,reading.History[i+1].Value));
            }
            UpdateControls();
        }
        void AppendTurn(KeyValuePair<string,string> turn)
        {
            paper.Children.Add(new Border { BorderThickness = new Thickness(0,1,0,0), BorderBrush = Tint, Margin = new Thickness(0,16,0,10) });
            paper.Children.Add(new TextBlock { Text = turn.Key, Foreground = Accent, FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            paper.Children.Add(Selectable(turn.Value, 15));
        }
        void UpdateControls()
        {
            UpdateSpeechButton();
            bool done = reading != null && reading.Result != null;
            bool busy = reading!=null && requests.ContainsKey(reading);
            question.IsEnabled = done && !busy;
            Part<Button>("Send").IsEnabled = reading != null && !busy && (!done || !String.IsNullOrWhiteSpace(question.Text));
            Part<Button>("Send").Content = done ? "追问" : "翻译";
            Part<TextBlock>("Placeholder").Visibility = done && question.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Part<Button>("Copy").IsEnabled = done;
            var usage = Part<TextBlock>("TokenUsage");
            usage.Text = done ? (reading.LastUsage==null ? Gemini.Usage.LocalReuse(reading.Result.ModelId) : reading.LastUsage.Label(false)) : "";
            usage.Visibility = preferences.ShowTokenUsage && done && Part<Grid>("Reader").Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
            Part<TextBlock>("Direction").Text=done ? DirectionLabel(reading) : "";
        }
        static string DirectionLabel(Reading source)
        {
            string first=TranslationLanguage.Label(source.FirstLanguage),second=TranslationLanguage.Label(source.SecondLanguage);
            if(source.Result.direction==source.FirstLanguage+"-"+source.SecondLanguage)return first+" → "+second;
            if(source.Result.direction==source.SecondLanguage+"-"+source.FirstLanguage)return second+" → "+first;
            if(source.Result.direction=="other-"+source.FirstLanguage)return "其他语言 → "+first;
            return source.Result.direction=="mixed" ? "按段翻译" : "";
        }
        void UpdateSpeechButton()
        {
            var button=Part<Button>("ReadAloud");
            bool playing=reading!=null && speech.Current==reading;
            button.IsEnabled=!String.IsNullOrWhiteSpace(SpeechPlayback.TextFor(reading));
            button.Content=playing ? "\uE71A" : "\uE767";
            string label=playing ? "停止朗读" : "朗读";
            button.ToolTip=label;
            System.Windows.Automation.AutomationProperties.SetName(button,label);
        }
        string ApiHint()
        {
            var api=preferences.Active;
            return api==null?"请在设置中新增 API 配置。":api.HasCredentials()?"":"请在设置中填写 API Key。";
        }
        Task Send()
        {
            if(reading==null)return Task.FromResult(0);
            return SendFor(reading,reading.Result==null ? null : question.Text.Trim());
        }
        void Report(Reading source,string message)
        {
            source.Status=message;
            if(source==reading)status.Text=message;
        }
        void TranslationError(Reading source,string message)
        {
            foreach(var popup in WindowsFor(source))
                if(source.Result==null)popup.DisplayMessage(message);
                else popup.ActionNotice(message);
        }
        async Task SendFor(Reading current,string ask,bool regenerate=false)
        {
            if (requests.ContainsKey(current) || quitting || ask=="") return;
            var profile=preferences.Active;
            if (profile==null || !profile.HasCredentials())
            {
                string hint=ApiHint();
                Report(current,hint);
                if(ask==null)TranslationError(current,hint);
                return;
            }
            using (var operation = new CancellationTokenSource())
            {
                requests.Add(current,operation);
                foreach(var popup in WindowsFor(current))
                {
                    popup.SetRequestBusy(true);
                    if(regenerate)popup.ActionNotice("正在重新生成…");
                }
                UpdateControls();
                Report(current,ask == null ? "正在翻译…" : "正在回答…");
                try
                {
                    var response = await Task.Run(() => Gemini.Ask(current, ask, profile, operation.Token,regenerate));
                    if (quitting || operation.IsCancellationRequested) return;
                    string reply = response.Text;
                    current.LastUsage = response.Tokens;
                    if (ask == null)
                    {
                        string oldWord=current.DictionaryWord;
                        if(speech.Current==current)speech.Stop();
                        current.Result = response.Translation;
                        if(current.Image==null)RecentStore.Local.Save(RecentTranslation.Text(regenerate?"重新生成":(current.UsageActivity??"划词翻译"),current,current.Result));
                        current.Model=profile.Route;
                        current.Result.ModelId=response.Tokens.ModelId;
                        if(oldWord!=current.DictionaryWord)
                        {
                            current.Entry=null;current.GeneratedMorph=null;current.MorphContext=null;
                        }
                        MarkVerified(profile);
                        var first=Reading.Turn("model_output",current.Result.Plain);
                        if(current.History.Count==0)current.History.Add(first);
                        else current.History[0]=first;
                        if(current==reading)Render();
                        foreach(var popup in WindowsFor(current))popup.Display(current,current.LastUsage.Label(true),regenerate);
                    }
                    else
                    {
                        var turn = new KeyValuePair<string,string>(ask,reply);
                        current.History.Add(Reading.Turn("user_input", ask));
                        current.History.Add(Reading.Turn("model_output", reply));
                        current.Draft="";
                        if(current==reading)
                        {
                            question.Clear();
                            if (showSource) SetTab(false);
                            else AppendTurn(turn);
                            Part<ScrollViewer>("Scroll").ScrollToEnd();
                        }
                    }
                    Report(current,"");
                }
                catch (Exception ex)
                {
                    if (quitting || operation.IsCancellationRequested) return;
                    string error=ex is OperationCanceledException ? "请求超时，请重试。" :
                        ex is System.Net.Http.HttpRequestException ? "无法连接当前 API，请检查网络后重试。" : ex.Message;
                    Report(current,error);
                    if(ask==null)TranslationError(current,error);
                }
                finally
                {
                    requests.Remove(current);
                    if(!quitting)
                    {
                        foreach(var popup in WindowsFor(current))popup.SetRequestBusy(false);
                        UpdateControls();
                    }
                }
            }
        }
        void CopyTranslation()
        {
            if (reading == null || reading.Result == null) return;
            status.Text = CopyText(reading.Result.Plain);
        }
        static string CopyText(string plain)
        {
            try { Clipboard.SetText(plain); return "译文已复制"; }
            catch (System.Runtime.InteropServices.ExternalException) { return "剪贴板正被占用，请再试一次。"; }
        }
        void WireLanguagePickers()
        {
            var first=Part<ComboBox>("FirstLanguagePicker");
            var second=Part<ComboBox>("SecondLanguagePicker");
            foreach(var picker in new[]{first,second})
            {
                picker.ItemsSource=TranslationLanguage.Options;
                picker.SelectionChanged+=delegate(object sender,SelectionChangedEventArgs e) {
                    var changed=(ComboBox)sender;
                    var other=changed==first ? second : first;
                    if(e.RemovedItems.Count==1 && changed.SelectedItem!=null && changed.SelectedItem==other.SelectedItem)
                        other.SelectedItem=e.RemovedItems[0];
                };
            }
        }
        internal void Settings()
        {
            if(editing)return;
            CloseRecent();
            CloseUsageHistory();
            editing = true;
            if(draft==null)LoadSettingsDraft();
            Part<Grid>("SettingsPanel").Visibility = Visibility.Visible;
            Part<RadioButton>("Tab"+settingsSection).Focus();
            UpdateWorkspace();
        }
        void LoadSettingsDraft()
        {
            OpenApiSettings();
            OpenSpeechSettings();
            Part<ComboBox>("FirstLanguagePicker").SelectedValue=preferences.FirstLanguage;
            Part<ComboBox>("SecondLanguagePicker").SelectedValue=preferences.SecondLanguage;
            Part<TextBox>("SelectShortcut").Text = preferences.SelectKey;
            Part<TextBox>("SnipShortcut").Text = preferences.SnipKey;
            Part<CheckBox>("ExpandWords").IsChecked = preferences.ExpandWords;
            Part<CheckBox>("ShowTokenUsage").IsChecked = preferences.ShowTokenUsage;
            Part<TextBlock>("SettingsError").Text = "";
            var autoStart=Part<CheckBox>("AutoStart");
            try {autoStart.IsChecked=StartupRegistration.Enabled;autoStart.IsEnabled=true;}
            catch {autoStart.IsEnabled=false;Part<TextBlock>("SettingsError").Text="无法读取 Windows 启动项。";}
        }
        void SaveSettings()
        {
            try
            {
                StoreProfileFields();
                var next=draft;
                next.ActiveId=edited==null?null:edited.Id;
                next.FirstLanguage=Part<ComboBox>("FirstLanguagePicker").SelectedValue as string;
                next.SecondLanguage=Part<ComboBox>("SecondLanguagePicker").SelectedValue as string;
                next.SelectKey=Part<TextBox>("SelectShortcut").Text;
                next.SnipKey=Part<TextBox>("SnipShortcut").Text;
                next.ExpandWords=Part<CheckBox>("ExpandWords").IsChecked==true;
                next.ShowTokenUsage=Part<CheckBox>("ShowTokenUsage").IsChecked==true;
                next.UseBailianSpeech=Part<ComboBox>("SpeechSource").SelectedIndex==1;
                next.SpeechKey=Part<PasswordBox>("SpeechSecret").Password;
                next.SpeechHost=Part<ComboBox>("SpeechRegion").SelectedValue as string;
                try {next.Validate();}
                catch(ArgumentException) { LocateSettingsError(next);throw; }
                foreach (var name in new[]{next.SelectKey,next.SnipKey})
                    if (!Reserve(name)) {
                        FocusSetting("Keys",name==next.SelectKey?"SelectShortcut":"SnipShortcut");
                        throw new ArgumentException(name+" 已被占用或被系统保留，请换一个组合键。");
                    }
                var autoStart=Part<CheckBox>("AutoStart");
                if(autoStart.IsEnabled)
                    StartupRegistration.Save(autoStart.IsChecked==true,delegate{Credentials.Save(next.Encode());});
                else Credentials.Save(next.Encode());
                preferences = next;
                speech.Configure(preferences);
                foreach(var popup in bubbles.Keys)popup.SetShowTokenUsage(preferences.ShowTokenUsage);
                UpdateControls();
                UpdateHints();
                CloseSettings();
                status.Text = next.Active==null?"已保存，暂无 API 配置。":!next.Active.HasCredentials()?ApiHint():"已启用 "+next.Active.Name+" · "+next.Active.Model;
            }
            catch (ArgumentException ex) { Part<TextBlock>("SettingsError").Text = ex.Message; }
            catch { Part<TextBlock>("SettingsError").Text = "保存失败，请检查账户配置目录权限。"; }
            finally { ReleaseUnused(); }
        }
        void CloseSettings()
        {
            SuspendSettings();
            EndApiSettings();
            Part<PasswordBox>("Secret").Clear();
            Part<PasswordBox>("SpeechSecret").Clear();
            Part<ComboBox>("SpeechKeyProfiles").ItemsSource=null;
            Part<ComboBox>("SpeechKeyProfiles").Visibility=Visibility.Collapsed;
            HideProviderPicker();
            Part<Button>("Config").Focus();
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            if (!quitting)
            {
                e.Cancel = true;
                CloseRecent();
                CloseUsageHistory();
                if (draft!=null) CloseSettings();
                Hide();
            }
            base.OnClosing(e);
        }
        protected override void OnClosed(EventArgs e)
        {
            updateLifetime.Cancel();
            quitting = true;
            CloseRecent();
            CloseUsageHistory();
            if(frozenScreen!=null)frozenScreen.Close();
            if(activeSnip!=null)activeSnip.Close();
            speech.Changed-=UpdateSpeechButton;
            speech.Stop();
            EndApiSettings();
            foreach(var popup in bubbleOrder.ToArray())popup.Close();
            foreach(var operation in requests.Values.ToArray())operation.Cancel();
            foreach (var id in registered.Values) Native.UnregisterHotKey(host.Handle, id);
            tray.Visible = false;
            tray.ContextMenuStrip.Dispose();
            tray.Dispose(); icon.Dispose();
            base.OnClosed(e);
        }
    }
}
