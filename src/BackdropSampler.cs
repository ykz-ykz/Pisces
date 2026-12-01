using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Diagnostics;

namespace Pisces
{
    // The exclusions affect only our magnifiers. Normal desktop screenshots still see the bubbles.
    internal sealed class BackdropSampler : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int left, top, right, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct Header { public uint width,height; public Guid format; public uint stride,offset; public UIntPtr bytes; }
        delegate bool ImageCallback(IntPtr hwnd, IntPtr source, Header image, IntPtr dest, Header output, Rect dirty, Rect clip, IntPtr region);
        [DllImport("Magnification.dll")] static extern bool MagInitialize();
        [DllImport("Magnification.dll")] static extern bool MagUninitialize();
        [DllImport("Magnification.dll")] static extern bool MagSetImageScalingCallback(IntPtr hwnd, ImageCallback callback);
        [DllImport("Magnification.dll")] static extern bool MagSetWindowSource(IntPtr hwnd, Rect bounds);
        [DllImport("Magnification.dll")] static extern bool MagSetWindowFilterList(IntPtr hwnd, int mode, int count, IntPtr[] windows);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string title, uint style, int x,int y,int w,int h, IntPtr parent,IntPtr menu,IntPtr module,IntPtr data);
        [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint color, byte alpha, uint flags);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd,int command);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool InvalidateRect(IntPtr hwnd,IntPtr rect,bool erase);
        [DllImport("user32.dll")] static extern bool UpdateWindow(IntPtr hwnd);
        static readonly object filterGate=new object();
        static readonly HashSet<IntPtr> excludedWindows=new HashSet<IntPtr>();
        static volatile int filterVersion;
        // All samplers acquire and release the native runtime on GlassCaptureThread.
        static int runtimeUsers;
        readonly IntPtr exclude;
        int appliedVersion=-1;
        readonly ImageCallback copy;
        IntPtr host, magnifier;
        bool initialized, ready, sampling, captured,visible,usingFallback;
        Rectangle area;
        int[] pixels;
        long nextMagnifier;
        int retrySeconds;
        public bool Available { get { return ready; } }

        internal static void RegisterPopup(IntPtr hwnd)
        {
            lock(filterGate)if(hwnd!=IntPtr.Zero && excludedWindows.Add(hwnd))filterVersion++;
        }
        internal static void UnregisterPopup(IntPtr hwnd)
        {
            lock(filterGate)if(excludedWindows.Remove(hwnd))filterVersion++;
        }
        static HashSet<IntPtr> Exclusions(IntPtr extra,out int version)
        {
            lock(filterGate)
            {
                var list=new HashSet<IntPtr>(excludedWindows);
                if(extra!=IntPtr.Zero)list.Add(extra);
                version=filterVersion;
                return list;
            }
        }
        bool ApplyExclusions()
        {
            if(appliedVersion==filterVersion)return true;
            int version;
            var list=Exclusions(exclude,out version);
            var handles=new IntPtr[list.Count];
            list.CopyTo(handles);
            if(!MagSetWindowFilterList(magnifier,0,handles.Length,handles))return false;
            appliedVersion=version;
            return true;
        }
        public BackdropSampler(IntPtr exclude)
        {
            this.exclude=exclude;
            copy = Copy;
            try
            {
                initialized = runtimeUsers>0 || MagInitialize();
                if (!initialized) return;
                runtimeUsers++;
                // Non-activating, transparent tool window; never receives mouse input.
                host = CreateWindowEx(0x080800A8, "Static", "", 0x80000000, 0,0,1,1,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                if (host == IntPtr.Zero || !SetLayeredWindowAttributes(host,0,0,2)) return;
                RegisterPopup(host);
                magnifier = CreateWindowEx(0,"Magnifier","",0x50000000,0,0,1,1,host,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                ready = magnifier != IntPtr.Zero && MagSetImageScalingCallback(magnifier,copy);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            finally {if(!ready)Dispose();}
        }
        public int[] Read(Rectangle bounds,int[] reusable,WindowBackdrop windows,WeakReference<Action> listener=null,bool cachedOnly=false)
        {
            if(bounds.Width<1 || bounds.Height<1 || (long)bounds.Width*bounds.Height>16777216)return null;
            if(cachedOnly && !usingFallback)return null;
            int count=bounds.Width*bounds.Height;
            if(Fits(reusable,count))pixels=reusable;
            else if(!Fits(pixels,count))pixels=new int[(count+4095)&~4095];
            long now=Stopwatch.GetTimestamp();
            if(!cachedOnly && ready && now>=nextMagnifier)
            {
                if(ReadMagnifier(bounds))
                {
                    retrySeconds=0;
                    usingFallback=false;
                    windows.Trim(now);
                    return pixels;
                }
                Suspend();
                retrySeconds=retrySeconds==0 ? 1 : Math.Min(30,retrySeconds*3);
                nextMagnifier=now+Stopwatch.Frequency*retrySeconds;
            }
            int version;
            var exclusions=Exclusions(exclude,out version);
            usingFallback=true;
            return windows.Read(bounds,exclusions,pixels,listener,cachedOnly) && version==filterVersion ? pixels : null;
        }
        static bool Fits(int[] buffer,int count)
        {
            // Reuse neighbouring tile sizes, but release a large drag tile at rest.
            return buffer!=null && buffer.Length>=count && buffer.Length<=Math.Max(32768,count*3);
        }
        // Only native captures can be combined. Each PrintWindow consumer needs
        // its own notification region and must retain its normal retry schedule.
        internal bool CanShareIdle { get { return ready && !usingFallback; } }
        internal bool TryReadParked(Rectangle bounds,int[] target)
        {
            pixels=target;
            try { return ReadMagnifier(bounds); }
            finally { pixels=null;Suspend(); }
        }
        bool ReadMagnifier(Rectangle bounds)
        {
            if (!ApplyExclusions()) return false;
            bool resized=bounds.Size!=area.Size;
            bool moved=bounds!=area;
            if (resized || bounds.Location!=area.Location)
            {
                if (!Native.SetWindowPos(host,IntPtr.Zero,bounds.X,bounds.Y,bounds.Width,bounds.Height,0x14)) return false;
                if (resized)
                {
                    if (!Native.SetWindowPos(magnifier,IntPtr.Zero,0,0,bounds.Width,bounds.Height,0x14)) return false;
                }
            }
            area = bounds;
            if(!visible){ShowWindow(host,4);visible=true;}
            captured = false;
            sampling = true;
            try
            {
                if (!MagSetWindowSource(magnifier,new Rect{left=bounds.Left,top=bounds.Top,right=bounds.Right,bottom=bounds.Bottom})) return false;
                // The synchronous callback during a geometry change can be the previous paint.
                if(moved)captured=false;
                if (!captured) { InvalidateRect(magnifier,IntPtr.Zero,false); UpdateWindow(magnifier); }
                return captured && appliedVersion==filterVersion;
            }
            finally { sampling = false; }
        }
        public void Suspend()
        {
            // A visible Magnifier control continues to participate in desktop composition
            // even between callbacks. Wake it only for the next requested sample.
            if(!visible)return;
            ShowWindow(host,0);
            visible=false;
        }
        public int[] DetachPixels()
        {
            var capturedPixels=pixels;
            pixels=null;
            return capturedPixels;
        }
        bool Copy(IntPtr hwnd,IntPtr source,Header image,IntPtr dest,Header output,Rect dirty,Rect clip,IntPtr region)
        {
            if (!sampling || captured || source == IntPtr.Zero || image.width != area.Width || image.height != area.Height) return true;
            if (image.stride < image.width*4 || image.bytes.ToUInt64() < image.offset+(ulong)(image.height-1)*image.stride+image.width*4) return true;
            var first = IntPtr.Add(source,(int)image.offset);
            int count=area.Width*area.Height;
            if (image.stride == image.width*4) Marshal.Copy(first,pixels,0,count);
            else for (int y=0; y<area.Height; y++) Marshal.Copy(IntPtr.Add(first,y*(int)image.stride),pixels,y*area.Width,area.Width);
            // Magnifier can acknowledge a moved/resized host with a cleared RGBA surface
            // before the desktop is composed. Real opaque black has a nonzero alpha byte.
            // Do not publish that surface or overwrite the retained desktop with it.
            for(int i=0;i<count;i++)
                if((pixels[i]&unchecked((int)0xff000000))==0)return true;
            captured=true;
            return true;
        }
        public void Dispose()
        {
            ready = sampling = visible = false;
            if (magnifier != IntPtr.Zero) MagSetImageScalingCallback(magnifier,null);
            if (host != IntPtr.Zero) {UnregisterPopup(host);DestroyWindow(host);}
            if (initialized && --runtimeUsers==0) MagUninitialize();
            initialized=false; host=magnifier=IntPtr.Zero; pixels=null;
        }
    }
}
