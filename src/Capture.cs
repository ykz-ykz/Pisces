using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UIA;
using System.Windows.Forms;

namespace Pisces
{
    internal static class Native
    {
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, Keys key);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr window, int id);
        [DllImport("dwmapi.dll")] internal static extern int DwmFlush();
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(Point point);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flag);
        internal delegate bool EnumWindow(IntPtr window, IntPtr data);
        [DllImport("user32.dll")] internal static extern bool EnumChildWindows(IntPtr parent, EnumWindow callback, IntPtr data);
        [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] internal static extern int GetClassName(IntPtr window, StringBuilder name, int size);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out int process);
        [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr value);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Point point, uint flags);
        [DllImport("shcore.dll")] static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
        internal static float MonitorScale(Rectangle bounds, float fallback)
        {
            try
            {
                var monitor = MonitorFromPoint(new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2), 2);
                uint x, y;
                if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out x, out y) == 0 && x > 0) return x / 96f;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return fallback;
        }
    }

    internal static class SelectionCapture
    {
        internal const int MaxSelection = 4096, MaxContext = 240;
        public static Reading Read(IntPtr window, Point cursor, bool expandWords)
        {
            return ReadForHotkey(window,cursor,expandWords,CancellationToken.None);
        }
        // Read the browser selection without synthesizing keyboard input or touching the clipboard.
        internal static Reading ReadBrowserSelection(IntPtr window, Point cursor)
        {
            if (window==IntPtr.Zero || Native.GetForegroundWindow()!=window) return null;
            IUIAutomation automation = new CUIAutomation8();
            var walker = automation.RawViewWalker;
            bool password=false;
            Reading result=null;
            var checkedDocuments = new HashSet<IntPtr>();
            try
            {
                var focus=automation.GetFocusedElement();
                result=Search(focus,walker,window,false,checkedDocuments,out password);
            }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            if(result==null && !password && Native.GetForegroundWindow()==window && Native.GetAncestor(Native.WindowFromPoint(cursor),2)==window)
            {
                try { result=Search(automation.ElementFromPoint(new tagPOINT { x=cursor.X, y=cursor.Y }),walker,window,false,checkedDocuments,out password); }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            }
            if(result==null && !password && Native.GetForegroundWindow()==window && IsChromium(window))
                result=ReadRendererSelection(automation,walker,window,false,checkedDocuments);
            return password || Native.GetForegroundWindow()!=window ? null : result;
        }
        // UIA can expose the host pane before the document on the first request.
        // Wait only for providers that cannot answer yet. A real caret or
        // a readable document with no selection follows the usual empty path.
        static readonly int[] DocumentWaitMs={24,48,90,150,220,260};
        const int DocumentRole=50030, PaneRole=50033, EditRole=50004;
        const int DocumentTimeoutMs=900;
        static bool IsChromium(IntPtr window)
        {
            return CopySelection.ClassName(window).StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal);
        }
        internal static Reading ReadForHotkey(IntPtr window, Point cursor, bool expandWords,CancellationToken token,
            bool ctrlCReserved=false,bool ctrlInsertReserved=false)
        {
            if (window==IntPtr.Zero || token.IsCancellationRequested || Native.GetForegroundWindow()!=window) return null;
            var nativeFocus=CopySelection.FocusIn(window);
            IUIAutomation automation = new CUIAutomation8();
            var walker = automation.RawViewWalker;
            bool password=false;
            Reading result=null;
            var checkedDocuments = new HashSet<IntPtr>();
            IUIAutomationElement originalFocus=null;
            bool webHost=IsChromium(window);
            int started=Environment.TickCount;
            bool copied=false;
            for(int attempt=0;;attempt++)
            {
                bool waiting=attempt!=0;
                if(token.IsCancellationRequested || Native.GetForegroundWindow()!=window ||
                    (waiting && CopySelection.FocusIn(window)!=nativeFocus))return null;
                checkedDocuments.Clear();
                int role=0;
                try
                {
                    var focus=automation.GetFocusedElement();
                    if(!waiting)originalFocus=focus;
                    if(focus!=null)role=focus.CurrentControlType;
                    if(waiting && role==EditRole && (originalFocus==null ||
                        automation.CompareElements(originalFocus,focus)==0))return null;
                    result=Search(focus,walker,window,expandWords,checkedDocuments,out password);
                }
                catch (InvalidOperationException) { }
                catch (COMException) { }
                if(result==null && !password && role!=EditRole && !waiting)
                {
                    Reading officeSelection;
                    if(OfficeSelection.TryRead(window,cursor,expandWords,token,out officeSelection))return officeSelection;
                }
                if(result==null && !password && Native.GetForegroundWindow()==window && Native.GetAncestor(Native.WindowFromPoint(cursor),2)==window)
                {
                    try { result=Search(automation.ElementFromPoint(new tagPOINT { x=cursor.X, y=cursor.Y }),walker,window,expandWords,checkedDocuments,out password); }
                    catch (InvalidOperationException) { }
                    catch (COMException) { }
                }
                if(result==null && !password && role!=EditRole && webHost && Native.GetForegroundWindow()==window)
                    result=ReadRendererSelection(automation,walker,window,expandWords,checkedDocuments);
                if(password || token.IsCancellationRequested || Native.GetForegroundWindow()!=window ||
                    (nativeFocus!=IntPtr.Zero && CopySelection.FocusIn(window)!=nativeFocus))return null;
                if(result!=null)break;
                bool pending=nativeFocus!=IntPtr.Zero && checkedDocuments.Count==0;
                int remaining=DocumentTimeoutMs-(Environment.TickCount-started);
                bool retry=pending && attempt<DocumentWaitMs.Length && remaining>0;
                // Web renderers frequently switch from the host to a document while
                // copying. Wait for them first. Native copy-only apps stay on their
                // fast path, with a read-only recheck if that single copy fails.
                if(!copied && (!retry || !webHost || role==EditRole))
                {
                    result=TryCopy(automation,walker,originalFocus,window,cursor,token,ctrlCReserved,ctrlInsertReserved);
                    copied=true;
                    if(result!=null || !pending)break;
                    // The document may have appeared during the guarded copy.
                    // Give it one last read, without another wait or keystroke.
                    if(!retry)continue;
                    remaining=DocumentTimeoutMs-(Environment.TickCount-started);
                }
                if(!retry || token.IsCancellationRequested)break;
                if(remaining>0 && token.WaitHandle.WaitOne(Math.Min(remaining,DocumentWaitMs[attempt])))return null;
            }
            if(result==null || token.IsCancellationRequested || Native.GetForegroundWindow()!=window ||
                (nativeFocus!=IntPtr.Zero && CopySelection.FocusIn(window)!=nativeFocus))return null;
            result.SourceWindow=window;
            if(!result.Anchor.HasValue)result.Anchor=cursor;
            return result;
        }
        static Reading TryCopy(IUIAutomation automation,IUIAutomationTreeWalker walker,IUIAutomationElement focus,
            IntPtr window,Point cursor,CancellationToken token,bool ctrlCReserved,bool ctrlInsertReserved)
        {
            try
            {
                bool terminal=false;
                var node=focus;
                for(int i=0;i<40 && node!=null;i++,node=walker.GetParentElement(node))
                {
                    if(node.CurrentIsPassword!=0)return null;
                    var hwnd=node.CurrentNativeWindowHandle;
                    if(hwnd!=IntPtr.Zero && Native.GetAncestor(hwnd,2)!=window)return null;
                    terminal|=CopySelection.TerminalClass(node.CurrentClassName) || CopySelection.TerminalClass(node.CurrentAutomationId);
                    if(hwnd==window)break;
                }
                Func<bool> sameControl=delegate {
                    var now=automation.GetFocusedElement();
                    return now==null ? focus==null :
                        focus!=null && now.CurrentIsPassword==0 && automation.CompareElements(focus,now)!=0;
                };
                return CopySelection.Read(window,cursor,token,sameControl,terminal,ctrlCReserved,ctrlInsertReserved);
            }
            catch(COMException) { return null; }
        }

        // The player and the comments can have separate renderer windows. Keyboard focus may stay in the player.
        static Reading ReadRendererSelection(IUIAutomation automation,IUIAutomationTreeWalker walker,IntPtr window,bool expandWords,HashSet<IntPtr> checkedDocuments)
        {
            var className=new StringBuilder(128);
            var renderers=new List<IntPtr>();
            Native.EnumChildWindows(window,delegate(IntPtr child,IntPtr unused) {
                if(!checkedDocuments.Contains(child) && Native.IsWindowVisible(child))
                {
                    Native.GetClassName(child,className,className.Capacity);
                    if(className.ToString()=="Chrome_RenderWidgetHostHWND") renderers.Add(child);
                }
                return true;
            },IntPtr.Zero);
            Reading found=null;
            foreach(var renderer in renderers)
            {
                if(Native.GetForegroundWindow()!=window) return null;
                try
                {
                    bool password;
                    var host=automation.ElementFromHandle(renderer);
                    // In Electron the focused toolbar button can be outside the
                    // document. The renderer HWND exposes a pane and its raw child
                    // supplies TextPattern. Never walk the full page tree.
                    if(host!=null && host.CurrentControlType==PaneRole && host.CurrentIsPassword==0)
                    {
                        var child=walker.GetFirstChildElement(host);
                        if(child!=null && child.CurrentControlType==DocumentRole)host=child;
                    }
                    var result=Search(host,walker,window,expandWords,checkedDocuments,out password);
                    if(result==null || password) continue;
                    if(found!=null) return null;
                    found=result;
                }
                catch(COMException) { }
            }
            return found;
        }
        static Reading Search(IUIAutomationElement element, IUIAutomationTreeWalker walker, IntPtr window, bool expandWords, HashSet<IntPtr> checkedDocuments, out bool password)
        {
            password=false;
            var path=new List<IUIAutomationElement>();
            bool inWindow=false;
            // A web renderer can belong to another process. Verify its native window ancestry.
            for(int i=0;i<40 && element!=null;i++)
            {
                var hwnd=element.CurrentNativeWindowHandle;
                if(hwnd!=IntPtr.Zero)
                {
                    if(Native.GetAncestor(hwnd,2)!=window) break;
                    inWindow=true;
                }
                if(element.CurrentIsPassword!=0) { password=true; return null; }
                path.Add(element);
                if(hwnd==window) break;
                element=walker.GetParentElement(element);
            }
            if(!inWindow) return null;
            Reading bare=null;
            foreach(var node in path)
            {
                try
                {
                    const int textPatternId = 10014; // UIA_TextPatternId
                    var text = node.GetCurrentPattern(textPatternId) as IUIAutomationTextPattern;
                    if (text==null) continue;
                    var ranges = text.GetSelection();
                    int count=ranges==null ? 0 : ranges.Length;
                    if(count==0 && ranges!=null)
                    {
                        // Chromium can advertise TextPattern while DocumentRange
                        // still reports UIA_E_ELEMENTNOTAVAILABLE. Check endpoints
                        // without retrieving any unselected document contents.
                        var body=text.DocumentRange;
                        if(body!=null && body.CompareEndpoints(TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start,
                            body,TextPatternRangeEndpoint.TextPatternRangeEndpoint_End)<0)
                            checkedDocuments.Add(node.CurrentNativeWindowHandle);
                    }
                    for (int i=0;i<count;i++)
                    {
                        var range=ranges.GetElement(i);
                        if(range==null) continue;
                        string selected = range.GetText(MaxSelection + 1);
                        checkedDocuments.Add(node.CurrentNativeWindowHandle);
                        if (String.IsNullOrWhiteSpace(selected)) continue;
                        if(bare!=null && bare.Selection!=selected) continue;
                        if (selected.Length > MaxSelection) throw new ArgumentException("选区超过 4096 字符，请缩小选区。");
                        var reading = new Reading { Selection = selected, Before = "", After = "" };
                        try { Enrich(range, reading, expandWords); }
                        catch (InvalidOperationException) { /* Some providers expose only the selection. */ }
                        catch (COMException) { }
                        catch (NotSupportedException) { }
                        if(bare!=null && (!bare.Anchor.HasValue || reading.Anchor!=bare.Anchor)) continue;
                        if(reading.Before.Length>0 || reading.After.Length>0 || selected.IndexOfAny(Breaks)>=0) return reading;
                        if(bare==null) bare=reading;
                        break;
                    }
                }
                catch(InvalidOperationException) { }
                catch(NotSupportedException) { }
                catch(COMException) { }
            }
            return bare;
        }
        static void Enrich(IUIAutomationTextRange range, Reading reading, bool expandWords)
        {
            string selected = reading.Selection;
            try
            {
                var rects = range.GetBoundingRectangles();
                if (rects!=null && rects.Length>=4 && rects[2]>0 && rects[3]>0)
                {
                    reading.Anchor = new Point((int)rects[0], (int)(rects[1]+rects[3]));
                    Rectangle extent=Rectangle.Empty;
                    for(int i=0;i+3<rects.Length;i+=4){
                        if(rects[i+2]<=0 || rects[i+3]<=0)continue;
                        var part=Rectangle.FromLTRB((int)Math.Floor(rects[i]),(int)Math.Floor(rects[i+1]),
                            (int)Math.Ceiling(rects[i]+rects[i+2]),(int)Math.Ceiling(rects[i+1]+rects[i+3]));
                        extent=extent.IsEmpty?part:Rectangle.Union(extent,part);
                    }
                    if(!extent.IsEmpty)reading.SelectionBounds=extent;
                }
            }
            catch (NotSupportedException) { }
            catch (InvalidOperationException) { }
            catch (COMException) { }
            // A multi-paragraph selection already supplies its own context.
            if (selected.TrimEnd().IndexOfAny(Breaks) >= 0) return;
            IUIAutomationTextRange paragraph;
            try { paragraph=range.Clone(); paragraph.ExpandToEnclosingUnit(TextUnit.TextUnit_Paragraph); }
            catch(NotSupportedException) { paragraph=null; }
            catch(InvalidOperationException) { paragraph=null; }
            catch(COMException) { paragraph=null; }
            int look = MaxContext / 2 + (expandWords ? WordBoundaries.Lookaround : 0);
            string left=Neighbor(range,paragraph,look,true), right=Neighbor(range,paragraph,look,false);
            int start = left.LastIndexOfAny(Breaks) + 1;
            int stop = right.IndexOfAny(Breaks);
            reading.Before = left.Substring(start);
            reading.After = selected.IndexOfAny(Breaks) >= 0 ? "" : stop < 0 ? right : right.Substring(0, stop);
            if (expandWords && selected.IndexOfAny(Breaks)<0) WordBoundaries.Complete(range,reading);
            reading.Before = reading.Before.Substring(Math.Max(0,reading.Before.Length-MaxContext/2));
            if (reading.After.Length>MaxContext/2) reading.After=reading.After.Substring(0,MaxContext/2);
            if(reading.Before.Length>0 && Char.IsLowSurrogate(reading.Before[0])) reading.Before=reading.Before.Substring(1);
            if(reading.After.Length>0 && Char.IsHighSurrogate(reading.After[reading.After.Length-1]))
                reading.After=reading.After.Substring(0,reading.After.Length-1);
            if(selected.IndexOfAny(Breaks)<0) SentenceContext.Trim(reading);
        }
        static string Neighbor(IUIAutomationTextRange selected, IUIAutomationTextRange paragraph, int limit, bool before)
        {
            var edge=before ? TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start : TextPatternRangeEndpoint.TextPatternRangeEndpoint_End;
            var opposite=before ? TextPatternRangeEndpoint.TextPatternRangeEndpoint_End : TextPatternRangeEndpoint.TextPatternRangeEndpoint_Start;
            try
            {
                for(int count=limit;count>0;count/=2)
                {
                    var range=selected.Clone();
                    range.MoveEndpointByRange(opposite,selected,edge);
                    range.MoveEndpointByUnit(edge,TextUnit.TextUnit_Character,before ? -count : count);
                    if(paragraph!=null && Math.Sign(range.CompareEndpoints(edge,paragraph,edge))==(before ? -1 : 1))
                        range.MoveEndpointByRange(edge,paragraph,edge);
                    string value=range.GetText(limit+1) ?? "";
                    if(value.Length<=limit) return value;
                    if(!before) return value.Substring(0,limit);
                    // GetText returns a prefix. Narrow an oversized left range to keep the end nearest the selection.
                }
            }
            catch(InvalidOperationException) { }
            catch(NotSupportedException) { }
            catch(COMException) { }
            return "";
        }
        static bool LatinLetter(char c)
        {
            return (c>='A' && c<='Z') || (c>='a' && c<='z') ||
                ((c>='\u00C0' && c<='\u024F' || c>='\u1E00' && c<='\u1EFF') && Char.IsLetter(c));
        }
        internal static string SingleWord(string selection)
        {
            if (String.IsNullOrWhiteSpace(selection)) return null;
            var word = selection.Trim().Trim('“','”','‘','’','\'','"',',','.','!','?',':',';','(',')','，','。','！','？');
            if (word.Length==0 || !LatinLetter(word[0])) return null;
            for (int i=1;i<word.Length;i++) if(!WordPart(word,i)) return null;
            return word;
        }
        static bool WordPart(string text, int i)
        {
            char c = text[i];
            if (LatinLetter(c)) return true;
            if (c>='\u0300' && c<='\u036F') return i>0 && (LatinLetter(text[i-1]) || Char.GetUnicodeCategory(text[i-1])==System.Globalization.UnicodeCategory.NonSpacingMark);
            return (c=='\'' || c=='’' || c=='-' || c=='‐' || c=='‑') &&
                i>0 && i+1<text.Length && LatinLetter(text[i-1]) && LatinLetter(text[i+1]);
        }
        static readonly char[] Breaks = { '\r', '\n', '\u2029', '\u2028' };
    }

    internal sealed class Snip : Form
    {
        readonly Rectangle virtualBounds;
        readonly Rectangle[] monitors;
        readonly Bitmap desktop;
        Point origin;
        Rectangle box, clickSlop;
        bool dragging, crossedThreshold;
        public Rectangle SelectedScreen { get; private set; }
        // Relative to SelectedScreen; empty means the entire monitor.
        public Rectangle SelectedArea { get; private set; }
        Rectangle MonitorAt(Point point)
        {
            point.Offset(virtualBounds.Location);
            return Array.Find(monitors,r=>r.Contains(point));
        }
        Rectangle DragArea(Point point)
        {
            var monitor=MonitorAt(origin);
            monitor.Offset(-virtualBounds.X,-virtualBounds.Y);
            return RegionTo(origin,point,monitor);
        }
        public Bitmap TakeScreenCopy()
        {
            var crop=SelectedScreen;
            crop.Offset(-virtualBounds.X,-virtualBounds.Y);
            return desktop.Clone(crop,PixelFormat.Format24bppRgb);
        }
        public Snip()
        {
            FormBorderStyle = FormBorderStyle.None;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.Manual;
            virtualBounds=SystemInformation.VirtualScreen;
            monitors=Array.ConvertAll(Screen.AllScreens,s=>s.Bounds);
            Bounds=virtualBounds;
            desktop=new Bitmap(virtualBounds.Width,virtualBounds.Height,PixelFormat.Format24bppRgb);
            using (var g = Graphics.FromImage(desktop))
                g.CopyFromScreen(virtualBounds.Location, Point.Empty, desktop.Size);
            DoubleBuffered = true;
            TopMost = true;
            ShowInTaskbar = false;
            Cursor = Cursors.Cross;
            KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
            if (e.Button != MouseButtons.Left) return;
            origin = e.Location;
            var threshold=SystemInformation.DragSize;
            clickSlop=new Rectangle(origin.X-threshold.Width/2,origin.Y-threshold.Height/2,threshold.Width,threshold.Height);
            crossedThreshold=false;
            box=Rectangle.Empty;
            dragging = Capture = true;
        }
        internal static Rectangle RegionTo(Point origin,Point point,Rectangle bounds)
        {
            return Rectangle.Intersect(bounds, Rectangle.FromLTRB(Math.Min(origin.X, point.X), Math.Min(origin.Y, point.Y),
                Math.Max(origin.X, point.X), Math.Max(origin.Y, point.Y)));
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                crossedThreshold |= !clickSlop.Contains(e.Location);
                if(crossedThreshold){box=DragArea(e.Location);Invalidate();}
            }
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (!dragging || e.Button != MouseButtons.Left) return;
            dragging = Capture = false;
            var screen=MonitorAt(origin);
            if(screen.IsEmpty || !virtualBounds.Contains(screen)){DialogResult=DialogResult.Cancel;return;}
            if(!crossedThreshold && clickSlop.Contains(e.Location))
            {
                SelectedScreen=screen;
                DialogResult=DialogResult.OK;
                return;
            }
            box=DragArea(e.Location);
            if (box.Width < 5 || box.Height < 5) { box=Rectangle.Empty; crossedThreshold=false; Invalidate(); return; }
            SelectedScreen=screen;
            SelectedArea=new Rectangle(box.X+virtualBounds.X-SelectedScreen.X,box.Y+virtualBounds.Y-SelectedScreen.Y,box.Width,box.Height);
            DialogResult=DialogResult.OK;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.DrawImageUnscaled(desktop, 0, 0);
            using (var shade = new SolidBrush(Color.FromArgb(95, 26, 21, 38))) g.FillRectangle(shade, ClientRectangle);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float fallback=g.DpiX/96f;
            if (!box.IsEmpty)
            {
                var screen=MonitorAt(origin);
                float scale=screen.IsEmpty ? fallback : Native.MonitorScale(screen,fallback);
                g.DrawImage(desktop, box, box, GraphicsUnit.Pixel);
                ScreenChrome.Frame(g,box,scale,true);
            }
            if(!crossedThreshold)foreach(var screen in monitors)
            {
                var local=screen;local.Offset(-virtualBounds.X,-virtualBounds.Y);
                ScreenChrome.PickerGuide(g,local,Native.MonitorScale(screen,fallback));
            }
        }
        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            Native.SetWindowPos(Handle,new IntPtr(-1),virtualBounds.X,virtualBounds.Y,virtualBounds.Width,virtualBounds.Height,0x10);
        }
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if(m.Msg==0x007e && Visible)DialogResult=DialogResult.Cancel;
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && desktop != null) desktop.Dispose();
            base.Dispose(disposing);
        }
    }
}

