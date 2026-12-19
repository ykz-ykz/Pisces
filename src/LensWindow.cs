using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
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
        Grid view;
        readonly Dictionary<string,int> registered = new Dictionary<string,int>();
        StackPanel paper;
        TextBox question;
        TextBlock status;
        string startupNotice;
        internal Action<string> ShortcutUnavailable;
        readonly System.Windows.Threading.DispatcherTimer shortcutRetry=new System.Windows.Threading.DispatcherTimer {
            Interval=TimeSpan.FromSeconds(3) };
        string shortcutNotice;
        double parkedScroll;
        Reading reading;
        BitmapImage screenshot;
        readonly Dictionary<Reading,CancellationTokenSource> requests = new Dictionary<Reading,CancellationTokenSource>();
        HwndSource host;
        readonly Dictionary<TranslationBubble,Reading> bubbles = new Dictionary<TranslationBubble,Reading>();
        readonly List<TranslationBubble> bubbleOrder=new List<TranslationBubble>();
        bool reflowQueued;
        readonly SpeechPlayback speech=new SpeechPlayback();
        Preferences preferences = new Preferences();
        bool capturing, editing, quitting;
        int captureStarted;
        FrozenScreen frozenScreen;
        Snip activeSnip;
        bool openAfterCapture, settingsAfterCapture, snipAfterCapture;
        static readonly Brush Accent=Frozen(Color.FromRgb(40, 95, 80));
        static readonly Brush Tint=Frozen(Color.FromRgb(220, 236, 228));
        static readonly Brush Muted=Frozen(Color.FromRgb(80, 99, 92));
        // Shared brushes never change; frozen ones skip change tracking.
        static Brush Frozen(Color color){var brush=new SolidColorBrush(color);brush.Freeze();return brush;}

        T Part<T>(string name) where T : FrameworkElement { return (T)view.FindName(name); }
        void Click(string name, Action action) { Part<Button>(name).Click += delegate { action(); }; }
        public LensWindow(System.Drawing.Icon icon)
        {
            Title = Caption;
            var workArea=SystemParameters.WorkArea;
            MinWidth=Math.Min(410,workArea.Width); MinHeight=Math.Min(355,workArea.Height);
            Width=Math.Min(852,workArea.Width); Height=Math.Min(630,workArea.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            try { preferences = Preferences.Decode(Credentials.Load()); }
            catch { startupNotice="无法读取账户设置，请打开设置重新配置。"; }
            speech.Configure(preferences);
            GlassQuality.Configure(preferences.Glass,preferences.Capture);
            InitializeDesktopShell();
            Icon = BrandIcons.WindowImage();
        }
        internal void TrayCommand(Resident.Command command)
        {
            switch(command){
                case Resident.Command.Open:RequestOpen(false);break;
                case Resident.Command.Recent:EnsureWorkspace();OpenRecent();break;
                case Resident.Command.Usage:EnsureWorkspace();OpenUsageHistory();break;
                case Resident.Command.Snip:CaptureFromTray(true,IntPtr.Zero,Forms.Cursor.Position);break;
                case Resident.Command.Clipboard:CaptureClipboardFromTray();break;
                case Resident.Command.About:OpenAbout();break;
                case Resident.Command.Exit:quitting=true;Close();break;
            }
        }
        internal async void CaptureFromTray(bool snip,IntPtr foreground,System.Drawing.Point point)
        {
            await CaptureSource(snip?CaptureKind.Screenshot:CaptureKind.Selection,foreground,point);
        }
        internal async void TranslateFromBridge(string text,string context,int? contextOffset,IntPtr foreground,System.Drawing.Point cursor,System.Drawing.Point? explicitAnchor)
        {
            if(quitting || String.IsNullOrWhiteSpace(text))return;
            var next=new Reading {Selection=text.Trim(),Before="",After="",SourceWindow=foreground,
                Anchor=explicitAnchor ?? cursor,UsageActivity="网页划词"};
            bool hasContext=SentenceContext.TryApplyBridgeContext(next,context,contextOffset);
            if(foreground!=IntPtr.Zero && (!explicitAnchor.HasValue || (!hasContext && !String.IsNullOrWhiteSpace(context))))
            {
                Reading native=null;
                try {native=await Task.Run(()=>SelectionCapture.ReadBrowserSelection(foreground,cursor));}
                catch(System.Runtime.InteropServices.COMException) { }
                catch(InvalidOperationException) { }
                if(native!=null && String.Equals(native.Selection.Trim(),next.Selection,StringComparison.Ordinal))
                {
                    next.Anchor=explicitAnchor ?? native.Anchor ?? cursor;
                    next.SelectionBounds=native.SelectionBounds;
                    if(!hasContext)
                    {
                        next.Before=native.Before;
                        next.After=native.After;
                    }
                }
            }
            if(quitting)return;
            if(preferences.ExpandWords && (next.Before.Length>0 || next.After.Length>0) && next.Selection.IndexOfAny(new[]{'\r','\n'})<0)
                WordBoundaries.Complete(null,next);
            next.Selection=next.Selection.Trim();
            if(next.Before.Length>0 || next.After.Length>0)SentenceContext.Trim(next);
            await StartTranslation(next,next.Anchor.Value,null,true);
        }
        async void CaptureClipboardFromTray()
        {
            await CaptureSource(CaptureKind.ClipboardText);
        }
        internal static Grid ReadWorkspace()
        {
            using(var stream=typeof(LensWindow).Assembly.GetManifestResourceStream("Pisces.Reader.xaml")){
                var root=(Grid)XamlReader.Load(stream);
                TextElement.SetFontFamily(root,UiFonts.Text);
                return root;
            }
        }
        void EnsureWorkspace()
        {
            if(view!=null)
            {
                if(Content==null){
                    Content=view;
                    Render();
                    Part<ScrollViewer>("Scroll").ScrollToVerticalOffset(parkedScroll);
                }
                return;
            }
            view=ReadWorkspace();
            UiFonts.Apply(this);
            Content=view;
            paper=Part<StackPanel>("Paper");
            question=Part<TextBox>("Question");
            status=Part<TextBlock>("Status");
            WireDesktopShell();
            WireWorkspace();
            WireWorkbench();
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
            WireRecent();
            WireStudy();
            Click("Save", SaveSettings);
            Click("Cancel",delegate {if(!CancelServiceAddition())CloseSettings();});
            Click("Copy", CopyTranslation);
            speech.Changed+=UpdateSpeechButton;
            Click("ReadAloud",async delegate {
                var source=reading;
                string error=await speech.Toggle(source);
                if(error!=null && source==reading)status.Text=error;
            });
            Click("Send", async delegate { await Send(); });
            WireApiSettings();
            WireLanguagePickers();
            WireSpeechSettings();
            WireShortcutRecorder();
            question.TextChanged += delegate { UpdateControls(); };
            question.KeyDown += async delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Enter) { e.Handled = true; await Send(); }
            };
            PreviewMouseDown += delegate { Tag = false; };
            PreviewTouchDown += delegate { Tag = false; };
            PreviewKeyDown += delegate(object sender, KeyEventArgs e) {
                if (e.Key == Key.Tab) Tag = true;
                if(e.Key==Key.Escape && CloseTranslationCommands()){e.Handled=true;return;}
                if(HandleSearchKey(e)){e.Handled=true;return;}
                if(StudyOpen){
                    HandleStudyKey(e);
                    return;
                }
                if(RecentOpen){
                    if(e.Key==Key.Escape){BackInRecent();e.Handled=true;}
                    return;
                }
                if(UsageOpen){
                    if(e.Key==Key.Escape && !Part<ComboBox>("UsageMonth").IsDropDownOpen){BackInUsage();e.Handled=true;}
                    return;
                }
                if (!editing) return;
                if (composing || e.Key==Key.ImeProcessed || Part<System.Windows.Controls.Primitives.Popup>("ModelPopup").IsOpen ||
                    (activePicker!=null && activePicker.IsDropDownOpen)) return;
                var mods = Keyboard.Modifiers;
                if (mods==ModifierKeys.None && e.Key == Key.Escape) {
                    if(!CancelServiceAddition()){
                        Part<CheckBox>("RhineTheme").IsChecked=preferences.RhineTheme;
                        SuspendSettings();Part<Button>("Config").Focus();
                        LoadUiSoundFields();
                    }
                    e.Handled = true;
                }
                else if (mods==ModifierKeys.Control && e.Key == Key.S) { SaveSettings(); e.Handled = true; }
            };
            WireRhine();
            status.Text=startupNotice ?? ApiHint();
            UpdateHints();
            UpdateControls();
            if(reading!=null)PresentReading();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            host = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
            host.AddHook(WindowMessage);
            AttachAboutMenu(host.Handle);
            shortcutRetry.Tick+=delegate{RegisterConfiguredShortcuts();};
            RegisterConfiguredShortcuts();
        }
        void RegisterConfiguredShortcuts()
        {
            var missing=preferences.ActiveShortcuts.Where(key=>!Reserve(key)).ToArray();
            string notice=missing.Length==0 ? null : String.Join("、",missing)+" 已被占用，可在设置中更换。";
            shortcutRetry.IsEnabled=notice!=null;
            if(notice==shortcutNotice)return;
            if(status!=null && (notice!=null || status.Text==shortcutNotice))
                status.Text=notice ?? startupNotice ?? ApiHint();
            shortcutNotice=notice;
            if(notice!=null && ShortcutUnavailable!=null)ShortcutUnavailable(notice);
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
            foreach(var name in registered.Keys.Except(preferences.ActiveShortcuts).ToArray())
            {
                Native.UnregisterHotKey(host.Handle,registered[name]);
                registered.Remove(name);
            }
        }
        void UpdateHints()
        {
            var api=preferences.Active;
            UpdateWorkbench();
            Part<TextBlock>("HomeModelId").Text=api==null || String.IsNullOrWhiteSpace(api.Model)?"尚未配置模型":api.Model;
            Part<System.Windows.Shapes.Ellipse>("HomeModelLight").Fill=(Brush)view.Resources[api!=null && api.HasCredentials()?"DataInk":"Muted"];
            var modelButton=Part<Button>("HomeModel");
            string modelAction=api==null?"添加服务":"更改当前翻译模型";
            modelButton.ToolTip=api==null?modelAction:modelAction+" · "+api.Model;
            System.Windows.Automation.AutomationProperties.SetName(modelButton,modelAction);
            Part<Button>("Config").ToolTip=api==null?"设置 · 暂无 API":"设置 · "+api.Name+" / "+api.Model;
            Part<TextBlock>("SelectHint").Text = preferences.SelectKey;
            string snip=preferences.MergeShortcuts ? preferences.SelectKey : preferences.SnipKey;
            Part<TextBlock>("SnipHint").Text=snip;
            Part<Button>("NewSnip").ToolTip=preferences.MergeShortcuts ? "截图翻译 · 未选中文字时按 "+snip : "截图翻译 · "+snip;
            Part<Button>("SnipHome").ToolTip=Part<Button>("NewSnip").ToolTip;
            Part<Button>("EditShortcut").ToolTip="划词翻译 · "+preferences.SelectKey+"，点击更改快捷键";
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
                GlassStats.Note("hotkey "+name+" capturing="+capturing+" recorder="+(shortcutCapture!=null));
                // A capture that waits on nothing visible for this long has lost its
                // continuation. Release the latch so the shortcut keeps working.
                if(capturing && activeSnip==null && (frozenScreen==null || frozenScreen.IsDisposed) &&
                    Environment.TickCount-captureStarted>8000)
                {
                    GlassStats.Note("capture latch released after "+(Environment.TickCount-captureStarted)+" ms");
                    capturing=false;
                }
                if (name==null) return IntPtr.Zero;
                if(shortcutCapture!=null && IsActive)return IntPtr.Zero;
                var kind=name==preferences.SnipKey ? CaptureKind.Screenshot : CaptureKind.Selection;
                var window=Native.GetForegroundWindow();
                var point=Forms.Cursor.Position;
                Dispatcher.BeginInvoke(new Action(async delegate { await CaptureSource(kind,window,point); }));
            }
            return IntPtr.Zero;
        }
        void Reveal(bool nearCursor,bool settings=false)
        {
            if (quitting) return;
            EnsureWorkspace();
            if(!nearCursor && !settings)PrepareDesktopIntro();
            if(!IsVisible)Show();
            if(WindowState==WindowState.Minimized)SystemCommands.RestoreWindow(this);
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
            if(!IsActive)Activate();
        }
        internal void RequestOpen(bool settings)
        {
            if (quitting) return;
            EnsureWorkspace();
            if (capturing)
            {
                openAfterCapture = true;
                settingsAfterCapture |= settings;
                if(frozenScreen!=null)frozenScreen.Close();
                return;
            }
            Reveal(false,settings);
            if(settings){CloseRecent();CloseUsageHistory();CloseStudy();if(!editing)Settings();}
        }
        void ShowHome()
        {
            EnsureWorkspace();
            CloseRecent();
            CloseUsageHistory();
            CloseStudy();
            Part<Grid>("Home").Visibility = Visibility.Visible;
            Part<Grid>("Reader").Visibility = Visibility.Collapsed;
            var unavailable = preferences.ActiveShortcuts.FirstOrDefault(n=>!registered.ContainsKey(n));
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
            if(!keepSource && (!showPopup || !IsVisible))ReplaceReading(source);
            if(source.Result!=null && next.Image==null){
                var saved=RecentTranslation.Text(familyWord==null?"本地复用":"词族翻译",next,source.Result,source.RecentId);
                source.RecentId=saved.Id;
                RecentStore.Local.Save(saved);
            }
            if(showPopup)ShowBubble(source,point,parent,familyWord!=null);
            if(next.Image!=null){CloseUsageHistory();CloseStudy();Reveal(true);}
            if(source.Result==null)await SendFor(source,null);
        }
        void ShowBubble(Reading source,System.Drawing.Point point,TranslationBubble parent,bool openDictionary=false)
        {
            var popup=new TranslationBubble(point,delegate {
                EnsureWorkspace();
                SuspendSettings();CloseRecent();CloseUsageHistory();CloseStudy();ReplaceReading(source);ShowReader();Reveal(false);
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input,new Action(delegate {
                    if(!quitting && IsVisible && question!=null && question.IsEnabled && Part<Grid>("Reader").Visibility==Visibility.Visible)
                    {
                        question.Focus();
                        question.CaretIndex=question.Text.Length;
                    }
                }));
            },CopyText,LoadEntry,speech);
            popup.Regenerate=()=>SendFor(source,null,true);
            popup.SetRequestBusy(requests.ContainsKey(source));
            popup.GenerateMorph=(word,token)=>{
                var profile=preferences.Active;
                if(profile==null || !profile.HasCredentials())throw new InvalidOperationException(ApiHint());
                return GeneratedMorphology.Generate(word,profile,token);
            };
            popup.GenerateExample=(word,pos,meaning,count,token)=>LoadExamples(source,word,pos,meaning,count,token);
            popup.GenerateGrammar=(input,token)=>AnalyzeGrammar(source,input,token);
            popup.AutoMorph=preferences.AutoMorph;
            popup.ExampleCount=preferences.ExampleCount;
            popup.OpenDictionaryOnDisplay=openDictionary;
            popup.SetShowTokenUsage(preferences.ShowTokenUsage);
            popup.AtlasRequested+=(word,gloss,index,generated)=>{
                var bounds=popup.ScreenBounds;
                var origin=new System.Drawing.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
                OpenWordAtlas(word,gloss,index,generated,origin,popup);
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

        TranslationBubble OpenWordAtlas(string word,string gloss,MorphIndex index,MorphLesson generated,
                                        System.Drawing.Point origin,TranslationBubble parent)
        {
            var atlas = new TranslationBubble(origin,delegate{},null,null,speech);
            atlas.ConfigureAtlas(word,gloss,index,generated);
            PlaceBubble(atlas,origin,parent);
            atlas.Show();
            return atlas;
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
            SyncViewerWatch();
            popup.Closed+=delegate {
                bubbleOrder.Remove(popup);
                SyncViewerWatch();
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
        async Task<SenseExamples> LoadExamples(Reading source,string word,string pos,string meaning,int count,CancellationToken token)
        {
            var profile=preferences.Active;
            if(profile==null) throw new InvalidOperationException(ApiHint());
            string model=profile.Route;
            string key=(pos??"").ToLowerInvariant()+"\t"+meaning+"\t"+count;
            SenseExamples cached;
            if(source.SenseExamples!=null && source.SenseExamples.TryGetValue(key,out cached) && cached.Model==model)
                return cached;
            if(!profile.HasCredentials()) throw new InvalidOperationException("请先在设置中填写 API Key。");
            var result=await Gemini.Examples(source,word,pos,meaning,count,profile,token);
            token.ThrowIfCancellationRequested();
            if(source.SenseExamples==null)source.SenseExamples=new Dictionary<string,SenseExamples>();
            source.SenseExamples[key]=result;
            return result;
        }
        async Task<Gemini.Answer> TranslateScreen(ImageBlock[] blocks,string activity,CancellationToken token)
        {
            var profile=preferences.Active;
            if(profile==null || !profile.HasCredentials())throw new InvalidOperationException(ApiHint());
            var answer=await ScreenTranslation.Translate(blocks,preferences.FirstLanguage,preferences.SecondLanguage,profile,token,activity);
            token.ThrowIfCancellationRequested();
            return answer;
        }
        bool ScreenshotWhenEmpty(Window source=null)
        {
            if(preferences.MergeShortcuts)return true;
            if(preferences.EmptySelection==EmptySelectionAction.OpenMain)RequestOpen(false);
            else if(preferences.EmptySelection==EmptySelectionAction.Notify)
                WorkspaceSelection.Notice(source,"没有选中文字。请先选中要翻译的文字。");
            return false;
        }
        async Task<Reading> ReadExternalSelection(IntPtr window,System.Drawing.Point point)
        {
            bool expand=preferences.ExpandWords;
            bool copyKey=registered.ContainsKey("Ctrl+C"),insertKey=registered.ContainsKey("Ctrl+Insert");
            using(var capture=new CancellationTokenSource())
            {
                try
                {
                    var token=capture.Token;
                    var read=Task.Run(()=>SelectionCapture.ReadForHotkey(window,point,expand,token,copyKey,insertKey));
                    var completed=await Task.WhenAny(read,Task.Delay(5000,token));
                    if(Native.GetForegroundWindow()!=window)return null;
                    if(completed!=read)
                        throw new InvalidOperationException("读取选区超时，请重试。");
                    return await read;
                }
                finally {capture.Cancel();}
            }
        }
        async Task CaptureSource(CaptureKind kind,IntPtr hotkeyWindow=default(IntPtr),System.Drawing.Point? hotkeyPoint=null)
        {
            if(quitting)return;
            var foreground=Native.GetForegroundWindow();
            var point=hotkeyPoint ?? Forms.Cursor.Position;
            if(kind==CaptureKind.Selection && hotkeyWindow!=IntPtr.Zero && hotkeyWindow!=foreground)return;
            if(capturing)
            {
                if(kind==CaptureKind.Selection && frozenScreen!=null && !frozenScreen.IsDisposed && foreground==frozenScreen.Handle)
                {
                    Reading selected;
                    try {selected=frozenScreen.ReadPanelSelection(preferences.ExpandWords);}
                    catch(ArgumentException ex){WorkspaceSelection.Notice(null,ex.Message);return;}
                    if(selected!=null)await StartTranslation(selected,selected.Anchor.Value,null,true);
                    else if(ScreenshotWhenEmpty()){snipAfterCapture=true;frozenScreen.Close();}
                }
                return;
            }
            capturing=true;
            captureStarted=Environment.TickCount;
            GlassStats.Note("capture start "+kind);
            Reading next=null;
            var hiddenForScreenshot=new Tuple<TranslationBubble,System.Drawing.Rectangle>[0];
            TranslationBubble parent=null;
            bool keepSource=false;
            try
            {
                if(kind==CaptureKind.Selection)
                {
                    var visible=bubbleOrder.Where(b=>b.IsVisible && !b.ClosingNow);
                    parent=visible.FirstOrDefault(b=>b.OpenedAt(point) && b.ActiveWordSelection()!=null)
                        ?? visible.FirstOrDefault(b=>new WindowInteropHelper(b).Handle==foreground);
                    Window local=host!=null && host.Handle==foreground ? (Window)this :
                        about!=null && new WindowInteropHelper(about).Handle==foreground ? (Window)about :
                        updateWindow!=null && new WindowInteropHelper(updateWindow).Handle==foreground ? updateWindow : null;
                    if(parent!=null)
                    {
                        next=parent.ActiveWordSelection();
                        var bounds=parent.ScreenBounds;
                        point=new System.Drawing.Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
                    }
                    else if(local!=null)
                    {
                        try {next=WorkspaceSelection.Read(local,foreground,point,preferences.ExpandWords);}
                        catch(ArgumentException ex){WorkspaceSelection.Notice(local,ex.Message);return;}
                        keepSource=true;
                    }
                    else
                    {
                        next=await ReadExternalSelection(foreground,point);
                        GlassStats.Note("selection "+(next==null ? "none" : next.Selection.Length+" chars")+(foreground!=Native.GetForegroundWindow() ? " (focus moved)" : ""));
                        if(quitting || foreground!=Native.GetForegroundWindow())return;
                    }
                    if(next==null)
                    {
                        if(!ScreenshotWhenEmpty(local))return;
                        kind=CaptureKind.Screenshot;
                    }
                }
                if(kind==CaptureKind.Screenshot)
                {
                    hiddenForScreenshot=bubbleOrder.Where(b=>b.IsVisible && !b.ClosingNow)
                        .Select(b=>Tuple.Create(b,b.ScreenBounds)).ToArray();
                    if(hiddenForScreenshot.Length>0)
                    {
                        GlassStats.Note("capture hiding "+hiddenForScreenshot.Length);
                        await Task.WhenAll(hiddenForScreenshot.Select(item=>item.Item1.HideForCapture()));
                        await Task.Run(()=>Native.DwmFlush());
                        GlassStats.Note("capture hidden");
                    }
                    if(quitting)return;
                    using(var picker=new Snip())
                    {
                        activeSnip=picker;
                        if(picker.ShowDialog()==Forms.DialogResult.OK && !quitting)
                            frozenScreen=new FrozenScreen(picker.SelectedScreen,picker.TakeScreenCopy(),picker.SelectedArea,preferences.FirstLanguage,preferences.SecondLanguage,TranslateScreen){
                                ShowUsage=preferences.ShowTokenUsage,SelectKey=preferences.SelectKey};
                        activeSnip=null;
                    }
                    if(frozenScreen!=null)
                    {
                        var bounds=frozenScreen.MonitorBounds;
                        foreach(var item in hiddenForScreenshot)
                            if(bubbleOrder.Contains(item.Item1) && !item.Item1.ClosingNow && !bounds.IntersectsWith(item.Item2))item.Item1.Show();
                        frozenScreen.Show();
                        await frozenScreen.ClosedTask;
                    }
                    return;
                }
                if(kind==CaptureKind.ClipboardText)
                {
                    string value;
                    try {value=await Task.Run(()=>CopySelection.ReadClipboardText());}
                    catch(System.Runtime.InteropServices.ExternalException){throw new InvalidOperationException("剪贴板正被占用，请稍后再试。");}
                    if(String.IsNullOrWhiteSpace(value))throw new InvalidOperationException("请先在原应用中复制要翻译的文字。");
                    if(value.Length>SelectionCapture.MaxSelection)throw new ArgumentException("复制的文字超过 4096 字符，请缩短后重试。");
                    next=new Reading {Selection=value,Before="",After="",UsageActivity="剪贴板翻译"};
                }
            }
            catch(Exception ex)
            {
                string message=ex is ArgumentException || ex is InvalidOperationException ? ex.Message : "读取失败，请重选或使用截图。";
                WorkspaceSelection.Notice(IsVisible ? this : null,message);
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
                capturing=false;
                GlassStats.Note("capture end");
                foreach(var item in hiddenForScreenshot)
                    if(!quitting && bubbleOrder.Contains(item.Item1) && !item.Item1.ClosingNow && !item.Item1.IsVisible)item.Item1.Show();
                if(openAfterCapture)
                {
                    bool settings=settingsAfterCapture;
                    openAfterCapture=settingsAfterCapture=snipAfterCapture=false;
                    QueueOpen(settings);
                }
                else if(snipAfterCapture && !quitting)
                {
                    snipAfterCapture=false;
                    QueueSnip();
                }
            }
            if(next!=null && !quitting)await StartTranslation(next,parent==null ? next.Anchor ?? point : point,parent,true,keepSource:keepSource);
        }
        void QueueSnip()
        {
            Dispatcher.BeginInvoke(new Action(()=>CaptureFromTray(true,IntPtr.Zero,Forms.Cursor.Position)));
        }
        void QueueOpen(bool settings)
        {
            Dispatcher.BeginInvoke(new Action(()=>RequestOpen(settings)));
        }
        void ReplaceReading(Reading next)
        {
            if(reading==next)return;
            var previous=reading;
            if(previous!=null && question!=null)previous.Draft=question.Text;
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
            if(view!=null)PresentReading();
        }
        void PresentReading()
        {
            question.Text=reading.Draft ?? "";
            ShowReader();
            parkedScroll=0;
            Render();
            Part<ScrollViewer>("Scroll").ScrollToTop();
            status.Text=reading.Status ?? "";
        }
        static readonly Brush SourceCardBg=Frozen(Color.FromRgb(241, 247, 243));
        static readonly Brush SourceCardBorder=Frozen(Color.FromRgb(216, 232, 223));

        FrameworkElement BuildSourceCard(string before,string selection,string after)
        {
            var paragraph=new Paragraph { Margin=new Thickness(0), LineHeight=23 };
            if(!String.IsNullOrEmpty(before))paragraph.Inlines.Add(new Run(before) { Foreground=Muted });
            var selected=new Run(selection) {
                Foreground=SystemParameters.HighContrast ? (Brush)view.FindResource("Ink") : UserBubbleInk,
                Background=String.IsNullOrEmpty(before) && String.IsNullOrEmpty(after) ? Brushes.Transparent : Tint,
                FontWeight=String.IsNullOrEmpty(before) && String.IsNullOrEmpty(after) ? FontWeights.Normal : FontWeights.Medium
            };
            paragraph.Inlines.Add(selected);
            if(!String.IsNullOrEmpty(after))paragraph.Inlines.Add(new Run(after) { Foreground=Muted });
            var source=new RichTextBox(new FlowDocument(paragraph) { FontFamily=UiFonts.Text,PagePadding=new Thickness(0) }) {
                IsReadOnly=true, IsReadOnlyCaretVisible=false, FontSize=14, Padding=new Thickness(0),
                BorderThickness=new Thickness(0), Background=Brushes.Transparent,
                HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility=ScrollBarVisibility.Disabled
            };
            return new Border {
                Child=source,
                Background=SystemParameters.HighContrast ? Brushes.Transparent : SourceCardBg,
                BorderBrush=SystemParameters.HighContrast ? (Brush)view.FindResource("Line") : SourceCardBorder,
                BorderThickness=new Thickness(1),
                CornerRadius=new CornerRadius(10),
                Padding=new Thickness(13,9,13,9),
                Margin=new Thickness(0,0,0,14)
            };
        }
        static TextBox Selectable(string text, double size)
        {
            return new TextBox { Text = text, FontSize = size, IsReadOnly = true, IsReadOnlyCaretVisible = false,
                TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                Padding = new Thickness(0), VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        }
        // Live readings and saved translations should follow the same layout,
        // including context, pronunciation and tables.
        void AddExcerpt(StackPanel page,string before,string original,string after,string translated,
            string expansion,string ipa,string language)
        {
            if(RhineActive){
                AddRhineExcerpt(page,before,original,after,translated,expansion,ipa,language);
                return;
            }
            if(!String.IsNullOrWhiteSpace(original))
                page.Children.Add(BuildSourceCard(before,original,after));
            if(!String.IsNullOrWhiteSpace(translated))
                TableLayout.Populate(page,translated,text=>Selectable(text,18));
            if(!String.IsNullOrWhiteSpace(expansion))
                page.Children.Add(new TextBlock{ Text=expansion, Foreground=Muted, FontSize=14,
                    TextWrapping=TextWrapping.Wrap, Margin=new Thickness(0,3,0,0) });
            if(!String.IsNullOrWhiteSpace(ipa))
                page.Children.Add(new TextBlock{ FontFamily=UiFonts.Phonetic,Text=language=="en"?Pronunciation.EnglishDisplay(ipa):ipa,
                    Foreground=Muted, Margin=new Thickness(0,3,0,4) });
        }
        void Render()
        {
            if(Content==null)return;
            paper.Children.Clear();
            if(reading==null)return;
            var result=reading.Result;
            bool positioned=screenshot!=null && result!=null && result.blocks.All(b=>b.Positioned);
            if(positioned)
                paper.Children.Add(new BlockPanel(result.blocks,(double)screenshot.PixelHeight/screenshot.PixelWidth));
            else if(screenshot!=null)
                paper.Children.Add(new Image{Source=screenshot,Stretch=Stretch.Uniform,Margin=new Thickness(0,0,0,12)});
            AddExcerpt(paper,reading.Before,screenshot==null?reading.Selection:null,reading.After,
                result==null || positioned?null:result.Plain,result==null?null:result.expansion,
                result==null?null:result.ipa,reading.SecondLanguage);
            if(result!=null)
                for(int i=1;i+1<reading.History.Count;i+=2)
                    AppendTurn(new KeyValuePair<string,string>(reading.History[i].Value,reading.History[i+1].Value),false,(i+1)/2);
            UpdateControls();
        }
        static readonly Brush UserBubbleBg=Frozen(Color.FromRgb(231, 241, 235));
        static readonly Brush UserBubbleInk=Frozen(Color.FromRgb(28, 47, 40));

        List<FrameworkElement> BuildTurnElements(string questionText,string answerText,int number)
        {
            if(RhineActive)return RhineDialogue(questionText,answerText,number);
            var ink=(Brush)view.FindResource("Ink");
            var line=(Brush)view.FindResource("Line");
            bool first=number==1;
            var parts=new List<FrameworkElement>();
            if(first)
                parts.Add(new Border { BorderThickness = new Thickness(0,1,0,0), BorderBrush = Tint, Margin = new Thickness(0,16,0,16) });

            // User message: right-aligned borderless soft rounded pill (uniform corners)
            var userText=new TextBox {
                Text = questionText,
                IsReadOnly = true,
                IsTabStop = false,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Foreground = SystemParameters.HighContrast ? ink : UserBubbleInk,
                FontSize = 14,
                Padding = new Thickness(0),
                MinHeight = 0,
                TextWrapping = TextWrapping.Wrap,
                Cursor = Cursors.IBeam
            };
            var userBubble=new Border {
                Child = userText,
                HorizontalAlignment = HorizontalAlignment.Right,
                Background = SystemParameters.HighContrast ? Brushes.Transparent : UserBubbleBg,
                BorderBrush = SystemParameters.HighContrast ? line : Brushes.Transparent,
                BorderThickness = new Thickness(SystemParameters.HighContrast ? 1 : 0),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(13,8,13,8),
                Margin = new Thickness(72, first ? 0 : 18, 0, 12)
            };
            parts.Add(userBubble);

            // Assistant message: clean full-width Markdown (no avatar) + subtle icon-only copy button
            var replyStack=new StackPanel { Margin = new Thickness(0,0,0,2) };
            replyStack.Children.Add(MarkdownDocument.CreateViewer(answerText, ink, Muted, line));

            var copyBtn=new Button {
                Content = "\uE8C8",
                Style = (Style)view.FindResource("Quiet"),
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13,
                Foreground = Muted,
                Width = 26, Height = 26,
                Padding = new Thickness(0),
                Focusable = false,
                IsTabStop = false,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0,4,0,0),
                Opacity = 0.45,
                ToolTip = "复制回答"
            };
            replyStack.MouseEnter+=delegate { copyBtn.Opacity=0.85; };
            replyStack.MouseLeave+=delegate { if(!copyBtn.IsMouseOver)copyBtn.Opacity=0.45; };
            copyBtn.MouseEnter+=delegate { copyBtn.Opacity=1; copyBtn.Foreground=Accent; };
            copyBtn.MouseLeave+=delegate { copyBtn.Opacity=replyStack.IsMouseOver ? 0.85 : 0.45; if((string)copyBtn.Content=="\uE8C8")copyBtn.Foreground=Muted; };
            copyBtn.Click+=async delegate {
                var result=await CopyText(answerText);
                if(result==CopySelection.WriteResult.Superseded)return;
                copyBtn.Content=result==CopySelection.WriteResult.Copied?"\uE73E":"\uE7BA";
                copyBtn.ToolTip=CopySelection.Message(result,"回答已复制");
                copyBtn.Foreground=Accent;
                copyBtn.Opacity=1;
                var reset=new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) };
                reset.Tick+=delegate {
                    reset.Stop();
                    copyBtn.Content="\uE8C8";
                    copyBtn.ToolTip="复制回答";
                    copyBtn.Foreground=copyBtn.IsMouseOver ? Accent : Muted;
                    copyBtn.Opacity=copyBtn.IsMouseOver ? 1 : (replyStack.IsMouseOver ? 0.85 : 0.45);
                };
                reset.Start();
            };
            replyStack.Children.Add(copyBtn);
            parts.Add(replyStack);
            return parts;
        }

        void AppendTurn(KeyValuePair<string,string> turn,bool reveal,int number)
        {
            var parts=BuildTurnElements(turn.Key,turn.Value,number);
            foreach(var part in parts)
            {
                paper.Children.Add(part);
                // A fresh answer rises into place instead of appearing all at once.
                if(!reveal || !WorkspaceMotion)continue;
                if(RhineActive){
                    if(paper.IsVisible)ExposeRhinePlate(part,part==parts[0]?5:75,false,part==parts[0]?"right":"down");
                    continue;
                }
                var rise=new TranslateTransform();
                part.RenderTransform=rise;
                rise.BeginAnimation(TranslateTransform.YProperty,Transition(PeerShift,0,280));
                part.BeginAnimation(OpacityProperty,Transition(0,1,220));
            }
        }
        void UpdateControls()
        {
            if(view==null)return;
            UpdateWorkbench();
            UpdateSpeechButton();
            bool done = reading != null && reading.Result != null;
            bool busy = reading!=null && requests.ContainsKey(reading);
            question.IsEnabled = done;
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
        async Task Send()
        {
            var source=reading;
            if(source==null || quitting || requests.ContainsKey(source))return;
            string ask=source.Result==null?null:question.Text.Trim();
            if(ask=="")return;
            if(preferences.Active!=null && preferences.Active.HasCredentials())UiSound.Cue(this,"send");
            var sent=await SendFor(source,ask);
            if(!quitting && IsActive && source==reading && view!=null && Part<Grid>("Reader").IsVisible)
                SoundResponse(sent);
        }
        enum SendOutcome { Ignored, Complete, Failed }
        void SoundResponse(SendOutcome outcome)
        {
            if(outcome==SendOutcome.Complete)UiSound.Cue(this,"result");
            else if(outcome==SendOutcome.Failed)UiSound.Cue(this,"reject");
        }
        void Report(Reading source,string message)
        {
            source.Status=message;
            if(source==reading && status!=null)status.Text=message;
            if(source==workbenchReading && view!=null)UpdateWorkbench();
        }
        void TranslationError(Reading source,string message)
        {
            foreach(var popup in WindowsFor(source))
                if(source.Result==null)popup.DisplayMessage(message);
                else popup.ActionNotice(message);
        }
        async Task<SendOutcome> SendFor(Reading current,string ask,bool regenerate=false)
        {
            if (requests.ContainsKey(current) || quitting || ask=="") return SendOutcome.Ignored;
            var profile=preferences.Active;
            if (profile==null || !profile.HasCredentials())
            {
                string hint=ApiHint();
                Report(current,hint);
                if(ask==null)TranslationError(current,hint);
                return SendOutcome.Failed;
            }
            using (var operation = new CancellationTokenSource())
            {
                requests.Add(current,operation);
                if(ask!=null && current==reading && question!=null)
                {
                    current.Draft="";
                    question.Clear();
                }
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
                    if (quitting || operation.IsCancellationRequested) return SendOutcome.Ignored;
                    string reply = response.Text;
                    current.LastUsage = response.Tokens;
                    if (ask == null)
                    {
                        string oldWord=current.DictionaryWord;
                        if(speech.Current==current)speech.Stop();
                        current.Result = response.Translation;
                        if(current.Image==null){
                            var saved=RecentTranslation.Text(regenerate?"重新生成":(current.UsageActivity??"划词翻译"),current,current.Result,current.RecentId);
                            current.RecentId=saved.Id;
                            var _=Task.Run(()=>RecentStore.Local.Save(saved));
                        }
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
                        if(current==reading && view!=null)Render();
                        foreach(var popup in WindowsFor(current))popup.Display(current,current.LastUsage.Label(true),regenerate);
                    }
                    else
                    {
                        var turn = new KeyValuePair<string,string>(ask,reply);
                        current.History.Add(Reading.Turn("user_input", ask));
                        current.History.Add(Reading.Turn("model_output", reply));
                        current.Draft="";
                        if(current.Image==null && current.Result!=null){
                            var saved=RecentTranslation.Text(current.UsageActivity??"划词翻译",current,current.Result,current.RecentId);
                            current.RecentId=saved.Id;
                            var _=Task.Run(()=>RecentStore.Local.Save(saved));
                        }
                        if(current==reading)
                        {
                            if(Content!=null)AppendTurn(turn,true,(current.History.Count-1)/2);
                            // Wait for the new answer's layout, then glide down to it.
                            var glide=Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(delegate {
                                if(readerScroll!=null)readerScroll.ToEnd();
                                else Part<ScrollViewer>("Scroll").ScrollToEnd();
                            }));
                        }
                    }
                    Report(current,"");
                    return SendOutcome.Complete;
                }
                catch (Exception ex)
                {
                    if (quitting || operation.IsCancellationRequested) return SendOutcome.Ignored;
                    string error=ex is OperationCanceledException ? "请求超时，请重试。" :
                        ex is System.Net.Http.HttpRequestException ? "无法连接当前 API，请检查网络后重试。" : ex.Message;
                    Report(current,error);
                    if(ask==null)TranslationError(current,error);
                    else if(current==reading && question!=null && String.IsNullOrWhiteSpace(question.Text))
                    {
                        question.Text=ask;
                        question.CaretIndex=question.Text.Length;
                    }
                    return SendOutcome.Failed;
                }
                finally
                {
                    requests.Remove(current);
                    if(!quitting)
                    {
                        foreach(var popup in WindowsFor(current))popup.SetRequestBusy(false);
                        UpdateControls();
                        if(ask!=null && current==reading && IsActive && view!=null && Part<Grid>("Reader").Visibility==Visibility.Visible && !question.IsKeyboardFocused)
                            question.Focus();
                    }
                }
            }
        }
        async void CopyTranslation()
        {
            if (reading == null || reading.Result == null) return;
            var translation=reading.Result;
            var message=CopySelection.Message(await CopyText(translation.Plain));
            if(message!=null && reading!=null && reading.Result==translation)status.Text=message;
        }
        static async Task<CopySelection.WriteResult> CopyText(string plain)
        {
            var result=await CopySelection.WriteClipboardText(plain);
            if(result!=CopySelection.WriteResult.Superseded)UiSound.Copy(result==CopySelection.WriteResult.Copied);
            return result;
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
            CloseStudy();
            editing = true;
            if(draft==null)LoadSettingsDraft();
            Part<Grid>("SettingsPanel").Visibility = Visibility.Visible;
            ApplyUiSoundPreview();
            Part<RadioButton>("Tab"+settingsSection).Focus();
            UpdateWorkspace();
        }
        void LoadSettingsDraft()
        {
            OpenApiSettings();
            OpenSpeechSettings();
            Part<ComboBox>("FirstLanguagePicker").SelectedValue=preferences.FirstLanguage;
            Part<ComboBox>("SecondLanguagePicker").SelectedValue=preferences.SecondLanguage;
            Part<CheckBox>("MergeShortcuts").IsChecked=preferences.MergeShortcuts;
            Part<ComboBox>("EmptySelectionPicker").SelectedIndex=(int)preferences.EmptySelection;
            RefreshShortcutButtons();
            Part<CheckBox>("ExpandWords").IsChecked = preferences.ExpandWords;
            Part<ComboBox>("AutoMorphPicker").SelectedIndex=(int)preferences.AutoMorph;
            Part<ComboBox>("ExampleCountPicker").SelectedIndex=preferences.ExampleCount==2 ? 1 : 0;
            Part<CheckBox>("ShowTokenUsage").IsChecked = preferences.ShowTokenUsage;
            Part<CheckBox>("DesktopMotion").IsChecked=!preferences.ReduceDesktopMotion;
            Part<CheckBox>("RhineTheme").IsChecked=preferences.RhineTheme;
            LoadUiSoundFields();
            Part<CheckBox>("DesktopGlass").IsChecked=!preferences.SolidDesktopBackground;
            Part<ComboBox>("GlassPicker").SelectedIndex=(int)preferences.Glass;
            Part<ComboBox>("CapturePicker").SelectedIndex=(int)preferences.Capture;
            Part<TextBlock>("SettingsError").Text = "";
            var autoStart=Part<CheckBox>("AutoStart");
            try {autoStart.IsChecked=StartupRegistration.Enabled;autoStart.IsEnabled=true;}
            catch {autoStart.IsEnabled=false;Part<TextBlock>("SettingsError").Text="无法读取 Windows 启动项。";}
        }
        void SaveSettings()
        {
            if(choosingProvider && settingsSection=="Models")return;
            try
            {
                StoreProfileFields();
                var next=draft;
                next.ActiveId=edited==null?null:edited.Id;
                next.FirstLanguage=Part<ComboBox>("FirstLanguagePicker").SelectedValue as string;
                next.SecondLanguage=Part<ComboBox>("SecondLanguagePicker").SelectedValue as string;
                next.ExpandWords=Part<CheckBox>("ExpandWords").IsChecked==true;
                next.EmptySelection=(EmptySelectionAction)Part<ComboBox>("EmptySelectionPicker").SelectedIndex;
                next.AutoMorph=(AutoMorphMode)Part<ComboBox>("AutoMorphPicker").SelectedIndex;
                next.ExampleCount=Part<ComboBox>("ExampleCountPicker").SelectedIndex==1 ? 2 : 1;
                next.ShowTokenUsage=Part<CheckBox>("ShowTokenUsage").IsChecked==true;
                next.ReduceDesktopMotion=Part<CheckBox>("DesktopMotion").IsChecked!=true;
                next.RhineTheme=Part<CheckBox>("RhineTheme").IsChecked==true;
                StoreUiSoundFields(next);
                next.SolidDesktopBackground=Part<CheckBox>("DesktopGlass").IsChecked!=true;
                next.Glass=(GlassMode)Math.Max(0,Part<ComboBox>("GlassPicker").SelectedIndex);
                next.Capture=(CaptureMode)Math.Max(0,Part<ComboBox>("CapturePicker").SelectedIndex);
                next.UseBailianSpeech=Part<ComboBox>("SpeechSource").SelectedIndex==1;
                next.SpeechKey=Part<PasswordBox>("SpeechSecret").Password;
                next.SpeechHost=Part<ComboBox>("SpeechRegion").SelectedValue as string;
                next.EnglishSpeechVoice=Part<ComboBox>("EnglishSpeechVoice").SelectedIndex==1 ? "loongandy_v3" : null;
                next.WordSpeech=(WordSpeechMode)Part<ComboBox>("WordSpeechPicker").SelectedIndex;
                try {next.Validate();}
                catch(ArgumentException) { LocateSettingsError(next);throw; }
                foreach (var name in next.ActiveShortcuts)
                    if (!Reserve(name)) {
                        FocusSetting("Keys",name==next.SelectKey?"SelectShortcut":"SnipShortcut");
                        throw new ArgumentException(name+" 已被占用或被系统保留，请换一个组合键。");
                    }
                var autoStart=Part<CheckBox>("AutoStart");
                if(autoStart.IsEnabled)
                    StartupRegistration.Save(autoStart.IsChecked==true,delegate{Credentials.Save(next.Encode());});
                else Credentials.Save(next.Encode());
                preferences = next;
                ApplyDesktopAppearance();
                GlassQuality.Configure(preferences.Glass,preferences.Capture);
                SyncViewerWatch();
                speech.Configure(preferences);
                foreach(var popup in bubbles.Keys){popup.AutoMorph=preferences.AutoMorph;popup.ExampleCount=preferences.ExampleCount;popup.SetShowTokenUsage(preferences.ShowTokenUsage);}
                UpdateControls();
                UpdateHints();
                CloseSettings();
                UiSound.Cue(this,"save");
                status.Text = next.Active==null?"已保存，暂无 API 配置。":!next.Active.HasCredentials()?ApiHint():"已启用 "+next.Active.Name+" · "+next.Active.Model;
            }
            catch (ArgumentException ex) { Part<TextBlock>("SettingsError").Text = ex.Message; }
            catch { Part<TextBlock>("SettingsError").Text = "保存失败，请检查账户配置目录权限。"; }
            finally { ReleaseUnused();RegisterConfiguredShortcuts(); }
        }
        void CloseSettings()
        {
            SuspendSettings();
            EndApiSettings();
            SetRhine(preferences.RhineTheme,true);
            Part<PasswordBox>("Secret").Clear();
            Part<PasswordBox>("SpeechSecret").Clear();
            Part<ComboBox>("SpeechKeyProfiles").ItemsSource=null;
            Part<ComboBox>("SpeechKeyProfiles").Visibility=Visibility.Collapsed;
            Part<Button>("Config").Focus();
        }
        protected override void OnClosing(CancelEventArgs e)
        {
            if (!quitting)
            {
                e.Cancel = true;
                if(view!=null){CloseRecent();CloseUsageHistory();CloseStudy();}
                if (draft!=null) CloseSettings();
                if(Content!=null)parkedScroll=Part<ScrollViewer>("Scroll").VerticalOffset;
                Hide();
                if(Content!=null){
                    Content=null;
                    paper.Children.Clear();
                }
            }
            base.OnClosing(e);
        }
        protected override void OnClosed(EventArgs e)
        {
            viewerWatch.Stop();
            shortcutRetry.Stop();
            StopShortcutRecording();
            updateLifetime.Cancel();
            updateLifetime.Dispose();
            quitting = true;
            if(view!=null){CloseRecent();CloseUsageHistory();}
            if(frozenScreen!=null)frozenScreen.Close();
            if(activeSnip!=null)activeSnip.Close();
            speech.Changed-=UpdateSpeechButton;
            speech.Stop();
            if(view!=null)EndApiSettings();
            foreach(var popup in bubbleOrder.ToArray())popup.Close();
            foreach(var operation in requests.Values.ToArray())operation.Cancel();
            CloseWorkbenchGrammar();
            foreach (var id in registered.Values) Native.UnregisterHotKey(host.Handle, id);
            base.OnClosed(e);
        }
    }
}
