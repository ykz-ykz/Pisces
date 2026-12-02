using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pisces
{
    // Assemble just the region behind the glass in desktop z order.
    // No popup is hidden and a moving popup can never feed its pixels back into the lens.
    internal sealed class WindowBackdrop
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Rect
        {
            public int left,top,right,bottom;
            public Rectangle Bounds { get { return Rectangle.FromLTRB(left,top,right,bottom); } }
        }
        sealed class Frame
        {
            public Size size,extent;
            public Surface pixels,spare;
            public bool pending,retired;
            public long lastUse,nextCapture;
            public List<Interest> waiting;
        }
        // Print into a reusable native DIB. GDI+ GetHdc on a managed bitmap stages
        // the entire window twice, even when the glass only needs a few scanlines.
        sealed class Surface : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)]
            struct Header {
                public uint bytes;public int width,height;public ushort planes,depth;
                public uint compression,imageSize;public int xResolution,yResolution;public uint used,important;
            }
            [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc,ref Header info,uint usage,out IntPtr bits,IntPtr section,uint offset);
            [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
            [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr obj);
            [DllImport("gdi32.dll")] static extern bool GdiFlush();
            [DllImport("msvcrt.dll",CallingConvention=CallingConvention.Cdecl)] static extern int memcmp(IntPtr a,IntPtr b,UIntPtr count);
            IntPtr bitmap,bits;
            internal readonly Size Size;
            public Surface(Size size)
            {
                Size=size;
                var header=new Header{bytes=40,width=size.Width,height=-size.Height,planes=1,depth=32};
                bitmap=CreateDIBSection(IntPtr.Zero,ref header,0,out bits,IntPtr.Zero,0);
            }
            public bool Capture(IntPtr window)
            {
                if(bitmap==IntPtr.Zero || bits==IntPtr.Zero)return false;
                var dc=CreateCompatibleDC(IntPtr.Zero);
                if(dc==IntPtr.Zero)return false;
                try{
                    var previous=SelectObject(dc,bitmap);
                    if(previous==IntPtr.Zero || previous==new IntPtr(-1))return false;
                    try{return PrintWindow(window,dc,2) && GdiFlush();}
                    finally{SelectObject(dc,previous);}
                }finally{DeleteDC(dc);}
            }
            public void Copy(int offset,int[] target,int start,int count)
            {
                Marshal.Copy(IntPtr.Add(bits,offset*4),target,start,count);
            }
            public bool Covers(Rectangle region){return Size.Width>=region.Right && Size.Height>=region.Bottom;}
            public bool Changed(Surface other,Rectangle region)
            {
                if(!Covers(region) || !other.Covers(region))return true;
                for(int y=region.Top;y<region.Bottom;y++){
                    int offset=(y*Size.Width+region.Left)*4,otherOffset=(y*other.Size.Width+region.Left)*4;
                    if(memcmp(IntPtr.Add(bits,offset),IntPtr.Add(other.bits,otherOffset),(UIntPtr)(uint)(region.Width*4))!=0)return true;
                }
                return false;
            }
            public void Dispose(){if(bitmap!=IntPtr.Zero){DeleteObject(bitmap);bitmap=IntPtr.Zero;}}
        }
        sealed class Interest
        {
            public WeakReference<Action> listener;
            public Rectangle region;
        }
        delegate bool EnumWindow(IntPtr hwnd,IntPtr context);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindow callback,IntPtr context);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")] static extern bool IsHungAppWindow(IntPtr window);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window,out Rect rect);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr window,IntPtr dc,uint flags);
        [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")]
        static extern int GetCloaked(IntPtr window,int attribute,out int value,int size);
        [DllImport("dwmapi.dll",EntryPoint="DwmGetWindowAttribute")]
        static extern int GetFrameBounds(IntPtr window,int attribute,out Rect rect,int size);

        // Accessed by all bubbles on their shared capture dispatcher. Prints run on
        // independent workers because the owner of an unrelated window may hang.
        readonly Dictionary<IntPtr,Frame> frames=new Dictionary<IntPtr,Frame>();
        static readonly Semaphore printSlots=new Semaphore(3,3);
        static readonly HashSet<IntPtr> printing=new HashSet<IntPtr>();
        const long MaxWindowPixels=16777216;
        const long MaxCachedPixels=25165824;

        static void Retire(Frame frame)
        {
            lock(frame){
                frame.retired=true;
                if(frame.pixels!=null)frame.pixels.Dispose();
                if(frame.spare!=null)frame.spare.Dispose();
                frame.pixels=frame.spare=null;
            }
        }
        public void Reset() {foreach(var frame in frames.Values)Retire(frame);frames.Clear();}

        public bool Read(Rectangle area,HashSet<IntPtr> exclude,IntPtr owner,int[] target,WeakReference<Action> listener=null,bool cachedOnly=false)
        {
            long now=Stopwatch.GetTimestamp();
            Trim(now);
            var uncovered=new List<Rectangle> {area};
            bool complete=true;
            EnumWindows(delegate(IntPtr window,IntPtr unused) {
                Rect rect,visible;
                int cloaked;
                if(window==owner || exclude.Contains(window) || !IsWindowVisible(window) || IsIconic(window) ||
                    !GetWindowRect(window,out rect) || !area.IntersectsWith(rect.Bounds) ||
                    (GetCloaked(window,14,out cloaked,4)==0 && cloaked!=0))return true;
                Rectangle bounds=rect.Bounds;
                Rectangle face=GetFrameBounds(window,9,out visible,16)==0 && !visible.Bounds.IsEmpty
                    ? Rectangle.Intersect(bounds,visible.Bounds) : bounds;
                Surface frame=null;
                bool requested=false;
                for(int i=uncovered.Count-1;i>=0;i--)
                {
                    var region=uncovered[i];
                    var piece=Rectangle.Intersect(face,region);
                    if(piece.Width<=0 || piece.Height<=0)continue;
                    if(!requested)
                    {
                        var regionInWindow=Rectangle.Intersect(area,face);
                        regionInWindow.Offset(-bounds.X,-bounds.Y);
                        frame=GetFrame(window,bounds.Size,regionInWindow,now,listener,cachedOnly);
                        requested=true;
                    }
                    if(frame==null)complete=false;
                    else for(int y=piece.Top;y<piece.Bottom;y++)
                        frame.Copy((y-bounds.Top)*frame.Size.Width+piece.Left-bounds.Left,
                            target,(y-area.Top)*area.Width+piece.Left-area.Left,piece.Width);
                    uncovered.RemoveAt(i);
                    if(region.Top<piece.Top)uncovered.Add(Rectangle.FromLTRB(region.Left,region.Top,region.Right,piece.Top));
                    if(region.Bottom>piece.Bottom)uncovered.Add(Rectangle.FromLTRB(region.Left,piece.Bottom,region.Right,region.Bottom));
                    if(region.Left<piece.Left)uncovered.Add(Rectangle.FromLTRB(region.Left,piece.Top,piece.Left,piece.Bottom));
                    if(region.Right>piece.Right)uncovered.Add(Rectangle.FromLTRB(piece.Right,piece.Top,region.Right,piece.Bottom));
                }
                return uncovered.Count!=0;
            },IntPtr.Zero);
            return complete && uncovered.Count==0;
        }
        Surface GetFrame(IntPtr window,Size size,Rectangle region,long now,WeakReference<Action> listener,bool cachedOnly)
        {
            if((long)size.Width*size.Height>MaxWindowPixels)return null;
            Frame frame;
            if(!frames.TryGetValue(window,out frame) || frame.size!=size)
            {
                if(cachedOnly)return null;
                if(frame!=null)Retire(frame);
                frames[window]=frame=new Frame { size=size };
            }
            frame.lastUse=now;
            lock(frame)
            {
                var ready=frame.pixels!=null && frame.pixels.Covers(region) ? frame.pixels : null;
                if(cachedOnly)return ready;
                // PrintWindow uses window-local coordinates. Keep the origin fixed and grow
                // the backing store in blocks only as far as a requested region actually reaches.
                frame.extent=new Size(Math.Max(frame.extent.Width,Math.Min(size.Width,(region.Right+127)/128*128)),
                    Math.Max(frame.extent.Height,Math.Min(size.Height,(region.Bottom+127)/128*128)));
                if(!frame.pending && now>=frame.nextCapture && ReservePrint(window))
                {
                    frame.pending=true;
                    var buffer=frame.spare;
                    var extent=frame.extent;
                    frame.spare=null;
                    ThreadPool.QueueUserWorkItem(delegate {
                        Surface captured=null;
                        try {
                            if(!IsHungAppWindow(window)){
                                if(buffer!=null && buffer.Size!=extent){buffer.Dispose();buffer=null;}
                                if(buffer==null)buffer=new Surface(extent);
                                if(buffer.Capture(window))captured=buffer;
                            }
                        }
                        catch(ExternalException) {}
                        catch(ArgumentException) {}
                        catch(OutOfMemoryException) {}
                        finally
                        {
                            List<Interest> waiting;
                            lock(frame)
                            {
                                waiting=frame.waiting;
                                frame.waiting=null;
                                bool changed=false;
                                if(frame.retired){
                                    if(buffer!=null)buffer.Dispose();
                                    waiting=null;
                                }else if(captured!=null)
                                {
                                    if(waiting!=null && frame.pixels!=null){
                                        foreach(var interest in waiting){
                                            if(!frame.pixels.Changed(captured,interest.region))interest.listener=null;
                                            else changed=true;
                                        }
                                    }
                                    frame.spare=frame.pixels;
                                    frame.pixels=captured;
                                }
                                else if(buffer!=null)buffer.Dispose();
                                frame.pending=false;
                                frame.nextCapture=captured==null ? Stopwatch.GetTimestamp()+Stopwatch.Frequency/2 :
                                    now+Stopwatch.Frequency/(changed || frame.spare==null ? 60 : 20);
                            }
                            lock(printing){printing.Remove(window);printSlots.Release();}
                            if(captured!=null && waiting!=null)
                                foreach(var interest in waiting)
                                {
                                    Action notify;
                                    if(interest.listener!=null && interest.listener.TryGetTarget(out notify))notify();
                                }
                        }
                    });
                }
                if(frame.pending && listener!=null)
                {
                    if(frame.waiting==null)frame.waiting=new List<Interest>();
                    foreach(var interest in frame.waiting)if(interest.listener==listener)
                    {
                        interest.region=Rectangle.Union(interest.region,region);
                        return ready;
                    }
                    frame.waiting.Add(new Interest {listener=listener,region=region});
                }
                return ready;
            }
        }
        static bool ReservePrint(IntPtr window)
        {
            lock(printing)
            {
                if(printing.Contains(window) || !printSlots.WaitOne(0))return false;
                printing.Add(window);
                return true;
            }
        }
        internal void Trim(long now)
        {
            long pixels=0;
            foreach(var item in frames.Values)pixels+=(long)item.extent.Width*item.extent.Height;
            while(frames.Count!=0)
            {
                IntPtr oldest=IntPtr.Zero;
                long last=long.MaxValue;
                foreach(var pair in frames)
                    if(pair.Value.lastUse<last){oldest=pair.Key;last=pair.Value.lastUse;}
                if(now-last<Stopwatch.Frequency*3 && (pixels<=MaxCachedPixels || now-last<Stopwatch.Frequency/4))break;
                var size=frames[oldest].extent;
                pixels-=(long)size.Width*size.Height;
                Retire(frames[oldest]);frames.Remove(oldest);
            }
        }
    }
}
