using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pisces
{
    // When the display driver stops supplying magnifier pixels, assemble the covered
    // desktop in z order from the backing stores of its visible top-level windows.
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
            public Size size;
            public int[] pixels,spare;
            public bool pending;
            public long lastUse,nextCapture;
            public List<Interest> waiting;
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

        public void Reset() {frames.Clear();}

        public bool Read(Rectangle area,HashSet<IntPtr> exclude,int[] target,WeakReference<Action> listener=null,bool cachedOnly=false)
        {
            long now=Stopwatch.GetTimestamp();
            Trim(now);
            var uncovered=new List<Rectangle> {area};
            bool complete=true;
            EnumWindows(delegate(IntPtr window,IntPtr unused) {
                Rect rect,visible;
                int cloaked;
                if(exclude.Contains(window) || !IsWindowVisible(window) || IsIconic(window) ||
                    !GetWindowRect(window,out rect) || !area.IntersectsWith(rect.Bounds) ||
                    (GetCloaked(window,14,out cloaked,4)==0 && cloaked!=0))return true;
                Rectangle bounds=rect.Bounds;
                Rectangle face=GetFrameBounds(window,9,out visible,16)==0 && !visible.Bounds.IsEmpty
                    ? Rectangle.Intersect(bounds,visible.Bounds) : bounds;
                int[] frame=null;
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
                        Array.Copy(frame,(y-bounds.Top)*bounds.Width+piece.Left-bounds.Left,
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
        int[] GetFrame(IntPtr window,Size size,Rectangle region,long now,WeakReference<Action> listener,bool cachedOnly)
        {
            if((long)size.Width*size.Height>MaxWindowPixels)return null;
            Frame frame;
            if(!frames.TryGetValue(window,out frame) || frame.size!=size)
            {
                if(cachedOnly)return null;
                frames[window]=frame=new Frame { size=size };
            }
            frame.lastUse=now;
            lock(frame)
            {
                if(cachedOnly)return frame.pixels;
                if(!frame.pending && now>=frame.nextCapture && ReservePrint(window))
                {
                    frame.pending=true;
                    var buffer=frame.spare;
                    frame.spare=null;
                    ThreadPool.QueueUserWorkItem(delegate {
                        int[] captured=null;
                        try {if(!IsHungAppWindow(window))captured=Print(window,size,buffer);}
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
                                if(captured!=null)
                                {
                                    if(waiting!=null && frame.pixels!=null)
                                        foreach(var interest in waiting)
                                            if(!Changed(frame.pixels,captured,size.Width,interest.region))interest.listener=null;
                                    frame.spare=frame.pixels;
                                    frame.pixels=captured;
                                }
                                else frame.spare=buffer;
                                frame.pending=false;
                                frame.nextCapture=captured==null ? Stopwatch.GetTimestamp()+Stopwatch.Frequency/2 : now+Stopwatch.Frequency/60;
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
                        return frame.pixels;
                    }
                    frame.waiting.Add(new Interest {listener=listener,region=region});
                }
                return frame.pixels;
            }
        }
        static bool Changed(int[] previous,int[] current,int stride,Rectangle region)
        {
            for(int y=region.Top;y<region.Bottom;y++)
                for(int i=y*stride+region.Left,end=i+region.Width;i<end;i++)
                    if(((previous[i]^current[i])&0xffffff)!=0)return true;
            return false;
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
        static int[] Print(IntPtr window,Size size,int[] buffer)
        {
            var pixels=buffer ?? new int[size.Width*size.Height];
            if(buffer!=null)Array.Clear(buffer,0,buffer.Length);
            var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            try
            {
                using(var bitmap=new Bitmap(size.Width,size.Height,size.Width*4,PixelFormat.Format32bppRgb,pin.AddrOfPinnedObject()))
                using(var graphics=Graphics.FromImage(bitmap))
                {
                    IntPtr dc=graphics.GetHdc();
                    try {if(!PrintWindow(window,dc,2))return null;}
                    finally {graphics.ReleaseHdc(dc);}
                }
                return pixels;
            }
            finally {pin.Free();}
        }
        internal void Trim(long now)
        {
            long pixels=0;
            foreach(var item in frames.Values)pixels+=(long)item.size.Width*item.size.Height;
            while(frames.Count!=0)
            {
                IntPtr oldest=IntPtr.Zero;
                long last=long.MaxValue;
                foreach(var pair in frames)
                    if(pair.Value.lastUse<last){oldest=pair.Key;last=pair.Value.lastUse;}
                if(now-last<Stopwatch.Frequency*3 && (pixels<=MaxCachedPixels || now-last<Stopwatch.Frequency/4))break;
                var size=frames[oldest].size;
                pixels-=(long)size.Width*size.Height;
                frames.Remove(oldest);
            }
        }
    }
}
