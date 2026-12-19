using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Pisces
{
    internal static class CopySelection
    {
        [StructLayout(LayoutKind.Sequential)] struct Rect { public int left,top,right,bottom; }
        [StructLayout(LayoutKind.Sequential)] struct GuiInfo
        {
            public int size,flags;
            public IntPtr active,focus,capture,menu,move,caret;
            public Rect caretRect;
        }
        [StructLayout(LayoutKind.Sequential)] struct KeyboardInput
        {
            public ushort key,scan;
            public uint flags,time;
            public UIntPtr extra;
        }
        [StructLayout(LayoutKind.Sequential)] struct MouseInput
        {
            public int x,y;
            public uint data,flags,time;
            public UIntPtr extra;
        }
        [StructLayout(LayoutKind.Explicit)] struct DeviceInput
        {
            [FieldOffset(0)] public KeyboardInput keyboard;
            [FieldOffset(0)] public MouseInput mouse;
        }
        [StructLayout(LayoutKind.Sequential)] struct Input
        {
            public uint type;
            public DeviceInput device;
            public Input(ushort vk,bool up)
            {
                // Insert, right Alt/Ctrl and the Windows keys are extended keys.
                bool extended=vk==0x2d || vk==0xa3 || vk==0xa5 || vk==0x5b || vk==0x5c;
                type=1; device=new DeviceInput {keyboard=new KeyboardInput {key=vk,flags=(up?2u:0u)|(extended?1u:0u)}};
            }
        }
        [DllImport("user32.dll")] static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr hwnd,uint msg,IntPtr w,IntPtr l,uint flags,uint milliseconds,out IntPtr result);
        [DllImport("user32.dll")] static extern uint SendInput(uint count,Input[] input,int size);
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
        [DllImport("user32.dll")] static extern bool CloseClipboard();
        [DllImport("user32.dll")] static extern bool EmptyClipboard();
        [DllImport("user32.dll")] static extern uint EnumClipboardFormats(uint previous);
        [DllImport("user32.dll")] static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] static extern IntPtr SetClipboardData(uint format,IntPtr data);
        [DllImport("user32.dll")] static extern bool IsClipboardFormatAvailable(uint format);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClipboardFormatName(uint format,StringBuilder name,int capacity);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern uint RegisterClipboardFormat(string name);
        [DllImport("ole32.dll")] static extern IntPtr OleDuplicateData(IntPtr data,ushort format,uint flags);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr data);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalAlloc(uint flags,UIntPtr size);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr data);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr data);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr data);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr data);
        [DllImport("gdi32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CopyEnhMetaFile(IntPtr data,string file);
        [DllImport("ole32.dll")] static extern void ReleaseStgMedium(ref System.Runtime.InteropServices.ComTypes.STGMEDIUM medium);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex,string cls,string title,int style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr module,IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);

        static IntPtr ClipboardWindow()
        {
            return CreateWindowEx(0,"STATIC","",0,0,0,0,0,new IntPtr(-3),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
        }

        internal static string ClassName(IntPtr hwnd)
        {
            var name=new StringBuilder(80);
            Native.GetClassName(hwnd,name,name.Capacity);
            return name.ToString();
        }
        internal static IntPtr FocusIn(IntPtr window)
        {
            if(window!=Native.GetForegroundWindow())return IntPtr.Zero;
            var g=new GuiInfo {size=Marshal.SizeOf(typeof(GuiInfo))};
            if(!GetGUIThreadInfo(0,ref g))return IntPtr.Zero;
            if(g.focus==IntPtr.Zero)return g.active==window ? window : IntPtr.Zero;
            return Native.GetAncestor(g.focus,2)==window ? g.focus : IntPtr.Zero;
        }
        static IntPtr QQSurface(IntPtr window,Point point)
        {
            if(ClassName(window)!="TXGuiFoundation")return IntPtr.Zero;
            int pid;Native.GetWindowThreadProcessId(window,out pid);
            try {using(var process=Process.GetProcessById(pid))
                    if(!process.ProcessName.Equals("QQMusic",StringComparison.OrdinalIgnoreCase))return IntPtr.Zero;}
            catch(ArgumentException){return IntPtr.Zero;}
            catch(InvalidOperationException){return IntPtr.Zero;}
            IntPtr surface=IntPtr.Zero,windowless=IntPtr.Zero;
            int count=0;
            Native.EnumChildWindows(window,delegate(IntPtr child,IntPtr unused){
                Rect r;
                if(Native.IsWindowVisible(child) && ClassName(child)=="QBCoreAx" && GetWindowRect(child,out r))
                {
                    count++;
                    if(r.left==r.right && r.top==r.bottom)windowless=child;
                    if(point.X>=r.left && point.X<r.right && point.Y>=r.top && point.Y<r.bottom)
                    {surface=child;return false;}
                }
                return true;
            },IntPtr.Zero);
            // Windowless pages paint into the TXGuiFoundation parent. Only use an
            // unambiguous host belonging to this exact foreground window.
            return surface==IntPtr.Zero && count==1 ? windowless : surface;
        }
        static bool ModifierDown(ushort key)
        {
            return GetAsyncKeyState(0x10)<0 || GetAsyncKeyState(0x11)<0 || GetAsyncKeyState(0x12)<0 ||
                GetAsyncKeyState(0x5b)<0 || GetAsyncKeyState(0x5c)<0 || GetAsyncKeyState(key)<0;
        }
        // Windows sometimes keeps a modifier logically down after its physical release,
        // typically Alt after a Ctrl+Alt shortcut. Once the user has had time to let go,
        // treat any modifier still reported down as stuck and release it, so the copy
        // keystroke is not turned into Ctrl+Alt+C and the system state is repaired.
        static void ReleaseStuckKeys(ushort key)
        {
            var keys=new List<Input>();
            bool menuKey=GetAsyncKeyState(0x12)<0 || GetAsyncKeyState(0x5b)<0 || GetAsyncKeyState(0x5c)<0;
            // A lone Alt or Windows key release opens a menu. An unassigned key between
            // the press and the release tells Windows it was part of a chord.
            if(menuKey){keys.Add(new Input(0xe8,false));keys.Add(new Input(0xe8,true));}
            foreach(var vk in new ushort[]{0xa4,0xa5,0xa0,0xa1,0xa2,0xa3,0x5b,0x5c,key})
                if(GetAsyncKeyState(vk)<0)keys.Add(new Input(vk,true));
            if(GetAsyncKeyState(0x12)<0 && !keys.Exists(k=>k.device.keyboard.key==0xa4 || k.device.keyboard.key==0xa5))keys.Add(new Input(0x12,true));
            if(GetAsyncKeyState(0x10)<0 && !keys.Exists(k=>k.device.keyboard.key==0xa0 || k.device.keyboard.key==0xa1))keys.Add(new Input(0x10,true));
            if(GetAsyncKeyState(0x11)<0 && !keys.Exists(k=>k.device.keyboard.key==0xa2 || k.device.keyboard.key==0xa3))keys.Add(new Input(0x11,true));
            if(keys.Count==0)return;
            SendInput((uint)keys.Count,keys.ToArray(),Marshal.SizeOf(typeof(Input)));
            Thread.Sleep(15);
        }
        internal static bool TerminalClass(string name)
        {
            return !String.IsNullOrEmpty(name) && (name.IndexOf("terminal",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("xterm",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.IndexOf("console",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.StartsWith("CASCADIA_",StringComparison.OrdinalIgnoreCase) ||
                name.IndexOf("wezterm",StringComparison.OrdinalIgnoreCase)>=0 ||
                name.Equals("Alacritty",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("mintty",StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("PuTTY",StringComparison.OrdinalIgnoreCase));
        }
        static bool PasswordEdit(IntPtr focus)
        {
            string name=ClassName(focus);
            if(name.IndexOf("edit",StringComparison.OrdinalIgnoreCase)<0)return false;
            if((name.Equals("Edit",StringComparison.OrdinalIgnoreCase) || name.StartsWith("RichEdit",StringComparison.OrdinalIgnoreCase)) &&
                (GetWindowLong(focus,-16)&0x20)!=0)return true; // ES_PASSWORD
            IntPtr mask;
            return SendMessageTimeout(focus,0x00D2,IntPtr.Zero,IntPtr.Zero,2,60,out mask)!=IntPtr.Zero && mask!=IntPtr.Zero; // EM_GETPASSWORDCHAR
        }
        public static Reading Read(IntPtr window,Point cursor,CancellationToken token,Func<bool> sameControl,
            bool terminal,bool ctrlCReserved,bool ctrlInsertReserved)
        {
            if(token.IsCancellationRequested)return null;
            var focus=FocusIn(window);
            if(focus==IntPtr.Zero || PasswordEdit(focus))return null;
            var surface=focus==window ? QQSurface(window,cursor) : IntPtr.Zero;
            if(surface==IntPtr.Zero)surface=focus;
            int app,renderer;
            Native.GetWindowThreadProcessId(window,out app);
            Native.GetWindowThreadProcessId(surface,out renderer);
            using(var current=Process.GetCurrentProcess())if(app==current.Id)return null;
            bool insert=terminal || TerminalClass(ClassName(window)) || TerminalClass(ClassName(focus)) || ctrlCReserved;
            ushort copyKey=insert ? (ushort)0x2d : (ushort)0x43;
            // All copied formats are native handles. This runs on the existing capture
            // worker and does not marshal delayed OLE objects back to the WPF thread.
            var owner=ClipboardWindow();
            if(owner==IntPtr.Zero)return null;
            try
            {
                using(var saved=new ClipboardSnapshot())
                {
                    if(!saved.Capture(owner) || token.IsCancellationRequested || FocusIn(window)!=focus || !sameControl() ||
                        GetClipboardSequenceNumber()!=saved.Sequence)return null;
                    IntPtr ignored;
                    SendMessageTimeout(surface,0x0301,IntPtr.Zero,IntPtr.Zero,2,90,out ignored);
                    if(!WaitForChange(saved.Sequence,65))
                    {
                        var clock=Stopwatch.StartNew();
                        while(!token.IsCancellationRequested && ModifierDown(copyKey) && GetClipboardSequenceNumber()==saved.Sequence && clock.ElapsedMilliseconds<850)
                            Thread.Sleep(12);
                        if(GetClipboardSequenceNumber()==saved.Sequence)
                        {
                            if(!token.IsCancellationRequested && ModifierDown(copyKey))ReleaseStuckKeys(copyKey);
                            if(token.IsCancellationRequested || (insert && ctrlInsertReserved) || ModifierDown(copyKey) ||
                                FocusIn(window)!=focus || PasswordEdit(focus) || !sameControl() ||
                                GetClipboardSequenceNumber()!=saved.Sequence)return null;
                            var keys=new[]{new Input(0x11,false),new Input(copyKey,false),new Input(copyKey,true),new Input(0x11,true)};
                            int size=Marshal.SizeOf(typeof(Input));
                            uint sent=SendInput((uint)keys.Length,keys,size);
                            if(sent==0)return null;
                            if(sent<keys.Length)
                            {
                                var release=sent==2 ? new[]{new Input(copyKey,true),new Input(0x11,true)} : new[]{new Input(0x11,true)};
                                SendInput((uint)release.Length,release,size);
                            }
                        }
                    }
                    if(!WaitForChange(saved.Sequence,500))return null;
                    string selection=saved.TakeCopyAndRestore(owner,app,renderer,ClassName(window)=="ApplicationFrameWindow");
                    if(token.IsCancellationRequested || FocusIn(window)!=focus || !sameControl() || String.IsNullOrWhiteSpace(selection))return null;
                    if(selection.Length>SelectionCapture.MaxSelection)throw new ArgumentException("选区超过 4096 字符，请缩小选区。");
                    return new Reading { Selection=selection,Before="",After="",Anchor=cursor,SourceWindow=window };
                }
            }
            finally {DestroyWindow(owner);}
        }
        static bool WaitForChange(uint previous,int milliseconds)
        {
            var clock=Stopwatch.StartNew();
            while(GetClipboardSequenceNumber()==previous && clock.ElapsedMilliseconds<milliseconds)Thread.Sleep(10);
            return GetClipboardSequenceNumber()!=previous;
        }

        internal enum WriteResult { Copied, Busy, Failed, Superseded }
        static int latestWrite;

        internal static string Message(WriteResult result,string success="译文已复制")
        {
            switch(result){
                case WriteResult.Copied:return success;
                case WriteResult.Busy:return "剪贴板正被占用，请再试一次。";
                case WriteResult.Superseded:return null;
                default:return "复制失败，请再试一次。";
            }
        }

        // Publish eagerly. WPF SetText uses OLE and can fail in Flush after
        // the new text is already pasteable and a clipboard reader has opened it.
        internal static async Task<WriteResult> WriteClipboardText(string text)
        {
            if(String.IsNullOrEmpty(text) || text.IndexOf('\0')>=0)return WriteResult.Failed;
            int request=Interlocked.Increment(ref latestWrite);
            uint sequence=GetClipboardSequenceNumber();
            const uint movableZeroed=0x0002|0x0040;
            var data=GlobalAlloc(movableZeroed,new UIntPtr(((ulong)text.Length+1)*2));
            if(data==IntPtr.Zero)return WriteResult.Failed;
            try
            {
                // Prepare the entire NUL-terminated buffer before touching the old data.
                var ptr=GlobalLock(data);
                if(ptr==IntPtr.Zero)return WriteResult.Failed;
                try {Marshal.Copy(text.ToCharArray(),0,ptr,text.Length);}
                finally {GlobalUnlock(data);}

                // Only retry acquisition. Never hold the lock or a thread-owned
                // HWND across an await, or overwrite the user's next copy.
                var clock=Stopwatch.StartNew();
                for(int delay=10;;delay=Math.Min(40,delay+10))
                {
                    var result=PublishText(request,sequence,ref data);
                    if(result!=WriteResult.Busy)return result;
                    await Task.Delay(delay);
                    if(request!=Volatile.Read(ref latestWrite))return WriteResult.Superseded;
                    if(clock.ElapsedMilliseconds>=250)return WriteResult.Busy;
                }
            }
            finally {if(data!=IntPtr.Zero)GlobalFree(data);}
        }

        static WriteResult PublishText(int request,uint sequence,ref IntPtr data)
        {
            const uint unicodeText=13;
            var owner=ClipboardWindow();
            if(owner==IntPtr.Zero)return WriteResult.Failed;
            try
            {
                if(!OpenClipboard(owner))return WriteResult.Busy;
                try
                {
                    if(request!=Volatile.Read(ref latestWrite) || GetClipboardSequenceNumber()!=sequence)
                        return WriteResult.Superseded;
                    if(!EmptyClipboard() || SetClipboardData(unicodeText,data)==IntPtr.Zero)
                        return WriteResult.Failed;
                    data=IntPtr.Zero; // Windows owns the memory from this point.
                    return WriteResult.Copied;
                }
                finally {CloseClipboard();}
            }
            finally {DestroyWindow(owner);}
        }

        internal static string ReadClipboardText()
        {
            if(!ClipboardSnapshot.Open(IntPtr.Zero,300))throw new InvalidOperationException("剪贴板正被占用，请稍后再试。");
            Func<string> toText;
            try {toText=ClipboardSnapshot.CaptureText();}
            finally {CloseClipboard();}
            return toText();
        }

        sealed class ClipboardSnapshot : IDisposable
        {
            sealed class Item { public uint Format; public IntPtr Data; }
            readonly List<Item> items=new List<Item>();
            internal uint Sequence;
            internal static bool Open(IntPtr owner,int timeout)
            {
                var clock=Stopwatch.StartNew();
                do {if(OpenClipboard(owner))return true;Thread.Sleep(8);} while(clock.ElapsedMilliseconds<timeout);
                return false;
            }
            internal bool Capture(IntPtr owner)
            {
                if(!Open(owner,100))return false;
                try
                {
                    long bytes=0;
                    for(uint f=EnumClipboardFormats(0);f!=0;f=EnumClipboardFormats(f))
                    {
                        if(f>=0x80 && f<0xc000)return false;
                        string format=null;
                        if(f>=0xc000)
                        {
                            var name=new StringBuilder(256);GetClipboardFormatName(f,name,name.Capacity);
                            format=name.ToString();
                            // These describe the old OLE server. Replaying them as bytes
                            // would refer to an invalid object once the clipboard changes.
                            if(format=="DataObject" || format=="Ole Private Data")continue;
                            if(format=="FileContents" || format=="FileGroupDescriptorW" || format=="FileGroupDescriptor")return false;
                        }
                        var handle=GetClipboardData(f);
                        // Some OLE sources advertise legacy presentations that they
                        // never render (e.g. Native alongside a working Embed Source).
                        if(handle==IntPtr.Zero)
                        {
                            if(format=="Native" || format=="ObjectLink")continue;
                            return false;
                        }
                        if(f!=2 && f!=3 && f!=9 && f!=14)
                        {
                            var length=GlobalSize(handle).ToUInt64();
                            if(length==0 || length>64*1024*1024 || (bytes+=(long)length)>64*1024*1024)return false;
                        }
                        var copy=f==14 ? CopyEnhMetaFile(handle,null) : OleDuplicateData(handle,(ushort)f,2);
                        if(copy==IntPtr.Zero)return false;
                        items.Add(new Item{Format=f,Data=copy});
                    }
                    Sequence=GetClipboardSequenceNumber();
                    return items.Count>0 || EnumClipboardFormats(0)==0;
                }
                finally {CloseClipboard();}
            }
            internal string TakeCopyAndRestore(IntPtr owner,int app,int renderer,bool appFrameHost)
            {
                if(!Open(owner,350))return null;
                Func<string> toText;
                try
                {
                    var clipOwner=GetClipboardOwner();
                    int writer=0;
                    if(clipOwner!=IntPtr.Zero)Native.GetWindowThreadProcessId(clipOwner,out writer);
                    if(GetClipboardSequenceNumber()==Sequence ||
                        (!appFrameHost && clipOwner!=IntPtr.Zero && writer!=app && writer!=renderer))return null;
                    // Holding the lock across verification, read and restore keeps
                    // another application's newer clipboard from being overwritten.
                    try {toText=CaptureText();}
                    finally
                    {
                        bool restored=EmptyClipboard();
                        if(restored)
                            foreach(var item in items)
                            {
                                if(SetClipboardData(item.Format,item.Data)!=IntPtr.Zero)item.Data=IntPtr.Zero;
                                else restored=false;
                            }
                        if(!restored)throw new InvalidOperationException("读取选区后未能完整恢复原剪贴板。");
                    }
                }
                finally {CloseClipboard();}
                return toText();
            }
            internal static Func<string> CaptureText()
            {
                string plain=ReadUnicode();
                if(!String.IsNullOrEmpty(plain))return ()=>plain;
                var html=ReadPayload(RegisterClipboardFormat("HTML Format"));
                var rtf=html==null ? ReadPayload(RegisterClipboardFormat("Rich Text Format")) : null;
                // Parse after restoring and unlocking the clipboard.
                return delegate {
                    if(html!=null)return HtmlText(html);
                    if(rtf==null)return null;
                    try
                    {
                        using(var stream=new MemoryStream(rtf,false))
                        using(var box=new System.Windows.Forms.RichTextBox {DetectUrls=false})
                        {
                            box.LoadFile(stream,System.Windows.Forms.RichTextBoxStreamType.RichText);
                            return box.Text;
                        }
                    }
                    catch(ArgumentException){return null;}
                };
            }
            static byte[] ReadPayload(uint format)
            {
                if(!IsClipboardFormatAvailable(format))return null;
                var handle=GetClipboardData(format);
                if(handle==IntPtr.Zero)return null;
                ulong size=GlobalSize(handle).ToUInt64();
                if(size==0 || size>8*1024*1024)return null;
                var pointer=GlobalLock(handle);
                if(pointer==IntPtr.Zero)return null;
                try
                {
                    var bytes=new byte[(int)size];
                    Marshal.Copy(pointer,bytes,0,bytes.Length);
                    return bytes;
                }
                finally {GlobalUnlock(handle);}
            }
            static string HtmlText(byte[] bytes)
            {
                string header=Encoding.ASCII.GetString(bytes,0,Math.Min(bytes.Length,1024));
                int start=HtmlOffset(header,"StartFragment:"),end=HtmlOffset(header,"EndFragment:");
                string html;
                if(start>=0 && end>=start && end<=bytes.Length)html=Encoding.UTF8.GetString(bytes,start,end-start);
                else
                {
                    html=Encoding.UTF8.GetString(bytes).TrimEnd('\0');
                    const string begin="<!--StartFragment-->",finish="<!--EndFragment-->";
                    start=html.IndexOf(begin,StringComparison.OrdinalIgnoreCase);
                    end=html.IndexOf(finish,StringComparison.OrdinalIgnoreCase);
                    if(start>=0 && end>=start+begin.Length)html=html.Substring(start+begin.Length,end-start-begin.Length);
                    else if((start=html.IndexOf('<'))>=0)html=html.Substring(start);
                    else return null;
                }
                EmbeddedHtmlParser.EnsureLoaded();
                return ClipboardHtml.PlainText(html);
            }
            static int HtmlOffset(string header,string key)
            {
                int pos=header.IndexOf(key,StringComparison.OrdinalIgnoreCase);
                if(pos<0)return -1;
                int start=pos+key.Length,end=start;
                while(end<header.Length && header[end]>='0' && header[end]<='9')end++;
                int value;
                return int.TryParse(header.Substring(start,end-start),out value) ? value : -1;
            }
            static string ReadUnicode()
            {
                if(!IsClipboardFormatAvailable(13))return null;
                var handle=GetClipboardData(13);
                var ptr=GlobalLock(handle);
                if(ptr==IntPtr.Zero)return null;
                try
                {
                    int n=(int)Math.Min((ulong)SelectionCapture.MaxSelection+1,GlobalSize(handle).ToUInt64()/2);
                    string s=Marshal.PtrToStringUni(ptr,n);
                    int zero=s.IndexOf('\0');
                    return zero<0 ? s : s.Substring(0,zero);
                }
                finally {GlobalUnlock(handle);}
            }
            public void Dispose()
            {
                foreach(var item in items)
                    if(item.Data!=IntPtr.Zero)
                    {
                        if(item.Format==3 || item.Format==14)
                        {
                            var medium=new System.Runtime.InteropServices.ComTypes.STGMEDIUM {
                                tymed=item.Format==3 ? System.Runtime.InteropServices.ComTypes.TYMED.TYMED_MFPICT :
                                    System.Runtime.InteropServices.ComTypes.TYMED.TYMED_ENHMF,
                                unionmember=item.Data};
                            ReleaseStgMedium(ref medium);
                        }
                        else if(item.Format==2 || item.Format==9)DeleteObject(item.Data);
                        else GlobalFree(item.Data);
                    }
            }
        }
    }
}
