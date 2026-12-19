using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Drawing;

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
        static readonly Dictionary<IntPtr,bool> duplicateExclusions=new Dictionary<IntPtr,bool>();
        static readonly Dictionary<IntPtr,long> exclusionRetry=new Dictionary<IntPtr,long>();
        static readonly Dictionary<IntPtr,bool> primaryWindows=new Dictionary<IntPtr,bool>();
        static volatile int filterVersion;
        // All samplers acquire and release the native runtime on GlassCaptureThread.
        static int runtimeUsers;
        int appliedVersion=-1;
        readonly ImageCallback copy;
        IntPtr host, magnifier;
        bool initialized, ready, sampling, captured,visible;
        readonly System.Windows.Threading.DispatcherTimer park;
        Rectangle area;
        int[] pixels;


        internal static void RegisterPopup(IntPtr hwnd,bool trackDuplication=true)
        {
            lock(filterGate)if(hwnd!=IntPtr.Zero && excludedWindows.Add(hwnd))filterVersion++;
            if(trackDuplication)UpdatePopupMonitor(hwnd,true);
        }
        internal static void UpdatePopupMonitor(IntPtr hwnd,bool primary)
        {
            if(hwnd==IntPtr.Zero || !DesktopDuplication.Supported)return;
            lock(filterGate)
            {
                if(!excludedWindows.Contains(hwnd))return;
                primaryWindows[hwnd]=primary;
                ApplyDuplicationExclusion(hwnd,primary);
            }
        }
        static void ApplyDuplicationExclusion(IntPtr hwnd,bool primary)
        {
            bool exclude=GlassQuality.DuplicateDisplay(primary), previous;
            if(duplicateExclusions.TryGetValue(hwnd,out previous) && previous==exclude){
                exclusionRetry.Remove(hwnd);
                return;
            }
            long retry;
            if(exclude && exclusionRetry.TryGetValue(hwnd,out retry) && System.Diagnostics.Stopwatch.GetTimestamp()<retry)return;
            if(!DesktopDuplication.Exclude(hwnd,exclude)){
                if(exclude)exclusionRetry[hwnd]=System.Diagnostics.Stopwatch.GetTimestamp()+System.Diagnostics.Stopwatch.Frequency*3;
                exclude=false;
            }else exclusionRetry.Remove(hwnd);
            duplicateExclusions[hwnd]=exclude;
        }
        // Check what Windows actually accepted, including during asynchronous
        // viewer policy changes. Never feed a picture of a popup back into itself.
        internal static bool CanDuplicate(bool primary)
        {
            if(!GlassQuality.DuplicateDisplay(primary))return false;
            lock(filterGate){
                foreach(var entry in primaryWindows){
                    bool excluded;
                    if(entry.Value==primary && (!duplicateExclusions.TryGetValue(entry.Key,out excluded) || !excluded))
                        return false;
                }
            }
            return true;
        }
        internal static void RefreshDuplicationExclusion()
        {
            if(!DesktopDuplication.Supported)return;
            lock(filterGate)
                foreach(var window in primaryWindows)ApplyDuplicationExclusion(window.Key,window.Value);
        }
        internal static void UnregisterPopup(IntPtr hwnd)
        {
            lock(filterGate)
            {
                if(excludedWindows.Remove(hwnd))filterVersion++;
                duplicateExclusions.Remove(hwnd);
                exclusionRetry.Remove(hwnd);
                primaryWindows.Remove(hwnd);
            }
        }
        static IntPtr[] Exclusions(out int version)
        {
            lock(filterGate)
            {
                var list=new IntPtr[excludedWindows.Count];
                excludedWindows.CopyTo(list);
                version=filterVersion;
                return list;
            }
        }
        bool ApplyExclusions()
        {
            if(appliedVersion==filterVersion)return true;
            int version;
            var handles=Exclusions(out version);
            if(!MagSetWindowFilterList(magnifier,0,handles.Length,handles))return false;
            appliedVersion=version;
            return true;
        }
        public BackdropSampler()
        {
            copy=Copy;
            park=new System.Windows.Threading.DispatcherTimer {Interval=TimeSpan.FromMilliseconds(100)};
            park.Tick+=delegate {Suspend();};
            try
            {
                initialized = runtimeUsers>0 || MagInitialize();
                if (!initialized) return;
                runtimeUsers++;
                // Non-activating, transparent tool window; never receives mouse input.
                host = CreateWindowEx(0x080800A8, "Static", "", 0x80000000, 0,0,1,1,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                if (host == IntPtr.Zero || !SetLayeredWindowAttributes(host,0,0,2)) return;
                RegisterPopup(host,false);
                magnifier = CreateWindowEx(0,"Magnifier","",0x50000000,0,0,1,1,host,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);
                ready = magnifier != IntPtr.Zero && MagSetImageScalingCallback(magnifier,copy);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            finally {if(!ready)Dispose();}
        }
        // Capture the composed desktop without asking the underlying application to repaint.
        internal bool TryReadExact(Rectangle bounds,int[] target,bool keepWarm)
        {
            if(!ready)return false;
            pixels=target;
            try {return ReadMagnifier(bounds);}
            finally {pixels=null;if(keepWarm && visible){park.Stop();park.Start();}else Suspend();}
        }

        bool ReadMagnifier(Rectangle bounds)
        {
            bool filterChanged=appliedVersion!=filterVersion;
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
            bool waking=!visible;
            if(waking){ShowWindow(host,4);visible=true;}
            captured = false;
            sampling = true;
            try
            {
                if(!MagSetWindowSource(magnifier,new Rect{left=bounds.Left,top=bounds.Top,right=bounds.Right,bottom=bounds.Bottom}))return false;
                // A synchronous callback while retargeting may still be the previous paint.
                if(moved || filterChanged)captured=false;
                if (!captured) { InvalidateRect(magnifier,IntPtr.Zero,false); UpdateWindow(magnifier); }
                return captured && appliedVersion==filterVersion;
            }
            finally { sampling = false; }
        }
        public void Suspend()
        {
            // Park the native control after a burst. It stays mapped between live
            // frames to avoid a show/hide composition stall for every sample.
            park.Stop();
            if(!visible)return;
            ShowWindow(host,0);
            visible=false;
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
            park.Stop();
            ready = sampling = visible = false;
            if (magnifier != IntPtr.Zero) MagSetImageScalingCallback(magnifier,null);
            if (host != IntPtr.Zero) {UnregisterPopup(host);DestroyWindow(host);}
            if (initialized && --runtimeUsers==0) MagUninitialize();
            initialized=false; host=magnifier=IntPtr.Zero; pixels=null;
        }
    }
}
