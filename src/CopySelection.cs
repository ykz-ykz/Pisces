using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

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
                type=1; device=new DeviceInput {keyboard=new KeyboardInput {key=vk,flags=(up?2u:0u)|(vk==0x2d?1u:0u)}};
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
        [DllImport("ole32.dll")] static extern IntPtr OleDuplicateData(IntPtr data,ushort format,uint flags);
        [DllImport("kernel32.dll")] static extern UIntPtr GlobalSize(IntPtr data);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalFree(IntPtr data);
        [DllImport("kernel32.dll")] static extern IntPtr GlobalLock(IntPtr data);
        [DllImport("kernel32.dll")] static extern bool GlobalUnlock(IntPtr data);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr data);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex,string cls,string title,int style,int x,int y,int w,int h,IntPtr parent,IntPtr menu,IntPtr module,IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);

        static string ClassName(IntPtr hwnd)
        {
            var name=new StringBuilder(80);
            Native.GetClassName(hwnd,name,name.Capacity);
            return name.ToString();
        }
        static IntPtr FocusIn(IntPtr window)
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
            var owner=CreateWindowEx(0,"STATIC","",0,0,0,0,0,new IntPtr(-3),IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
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

        sealed class ClipboardSnapshot : IDisposable
        {
            sealed class Item { public uint Format; public IntPtr Data; }
            readonly List<Item> items=new List<Item>();
            internal uint Sequence;
            static bool Open(IntPtr owner,int timeout)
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
                        // Owner-drawn, OLE virtual files, private/GDI handles and
                        // metafiles cannot be round-tripped as ordinary global bytes.
                        if(f==3 || f==14 || (f>=0x80 && f<0xc000))return false;
                        if(f>=0xc000)
                        {
                            var name=new StringBuilder(256);GetClipboardFormatName(f,name,name.Capacity);
                            string format=name.ToString();
                            if(format=="DataObject" || format=="Ole Private Data" || format=="FileContents")return false;
                        }
                        var handle=GetClipboardData(f);
                        if(handle==IntPtr.Zero)return false;
                        if(f!=2 && f!=9)
                        {
                            var length=GlobalSize(handle).ToUInt64();
                            if(length==0 || length>64*1024*1024 || (bytes+=(long)length)>64*1024*1024)return false;
                        }
                        var copy=OleDuplicateData(handle,(ushort)f,2);
                        if(copy==IntPtr.Zero)return false;
                        items.Add(new Item{Format=f,Data=copy});
                    }
                    Sequence=GetClipboardSequenceNumber();return true;
                }
                finally {CloseClipboard();}
            }
            internal string TakeCopyAndRestore(IntPtr owner,int app,int renderer,bool appFrameHost)
            {
                if(!Open(owner,350))return null;
                try
                {
                    var clipOwner=GetClipboardOwner();
                    int writer=0;
                    if(clipOwner!=IntPtr.Zero)Native.GetWindowThreadProcessId(clipOwner,out writer);
                    if(GetClipboardSequenceNumber()==Sequence ||
                        (!appFrameHost && clipOwner!=IntPtr.Zero && writer!=app && writer!=renderer))return null;
                    // Holding the lock across verification, read and restore keeps
                    // another application's newer clipboard from being overwritten.
                    try {return ReadUnicode();}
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
                        if(item.Format==2 || item.Format==9)DeleteObject(item.Data);
                        else GlobalFree(item.Data);
                    }
            }
        }
    }
}
