using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Media;

namespace Pisces
{
    internal enum GlassMode { Auto, High, Saver, Off }
    internal enum CaptureMode { Auto, Compatible, Fast }

    // Chooses how much work the liquid glass may do on this machine. The automatic
    // mode starts from the WPF render tier and steps down after a slow drag.
    internal static class GlassQuality
    {
        static GlassMode mode;
        static bool slowDrag;
        internal static GlassMode Mode { get { return mode; } }
        internal static int RenderTier { get { return RenderCapability.Tier>>16; } }
        internal static bool HardwareShaders { get { return RenderTier>=2 && RenderCapability.IsPixelShaderVersionSupported(2,0); } }
        // Opaque material skips desktop capture entirely.
        internal static bool Transparent { get { return mode!=GlassMode.Off; } }
        // The light path keeps refraction but halves drag work and skips decorative motion.
        internal static bool Light
        {
            get { return mode==GlassMode.Saver || (mode==GlassMode.Auto && (RenderTier==0 || slowDrag)); }
        }
        // Use the standard layered WPF surface by default; DWM-composed D3D9Ex layered
        // windows can misalign or blank on hybrid-GPU / virtual-display setups. Create
        // glass-composed.on next to Pisces.exe to opt into the composed path.
        internal static readonly bool ComposedWindow=File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"glass-composed.on"));
        internal static string Display="?",InputWindow="?";
        internal static volatile string Capture="magnifier";
        static volatile int captureMode;
        static volatile bool viewerRunning;
        // Remote desktop tools and many recorders read the screen through Desktop
        // Duplication. A window excluded from it is invisible to anyone watching through
        // them, so automatic capture prefers magnification on the primary display
        // while a sharing tool runs. Secondary displays are handled separately.
        internal static bool NeedsViewerWatch {get{return mode!=GlassMode.Off && (CaptureMode)captureMode==CaptureMode.Auto && DesktopDuplication.Supported;}}
        internal static bool Duplication
        {
            get
            {
                var chosen=(CaptureMode)captureMode;
                return DesktopDuplication.Supported && mode!=GlassMode.Off && chosen!=CaptureMode.Compatible &&
                    (chosen==CaptureMode.Fast || !viewerRunning) &&
                    !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"glass-magnifier.on"));
            }
        }
        internal static bool DuplicateDisplay(bool primary)
        {
            if(Duplication)return true;
            // Magnification cannot supply the desktop image on some secondary outputs.
            return !primary && DesktopDuplication.Supported && mode!=GlassMode.Off &&
                (CaptureMode)captureMode==CaptureMode.Auto &&
                !File.Exists(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"glass-magnifier.on"));
        }
        static readonly string[] Viewers={"rustdesk","anydesk","teamviewer","teamviewer_service","todesk","todesk_service",
            "sunloginclient","awesun","parsecd","sunshine","obs64","obs32","obs","bdcam","bandicam","streamlabs obs",
            "xsplit.core","nvidia share","raysource","splashtop-streamer","srservice","remotepcservice","chrome_remote_desktop_host",
            "remoting_host"};
        // Called off the UI thread every few seconds. Returns true when the answer changed.
        internal static bool RefreshViewers()
        {
            bool running=false;
            try
            {
                foreach(var process in System.Diagnostics.Process.GetProcesses())
                {
                    using(process)
                    {
                        if(running)continue;
                        string name=process.ProcessName.ToLowerInvariant();
                        foreach(var viewer in Viewers)if(name==viewer){running=true;break;}
                    }
                }
            }
            catch(InvalidOperationException){return false;}
            catch(System.ComponentModel.Win32Exception){return false;}
            if(running==viewerRunning)return false;
            viewerRunning=running;
            Note("capture: "+(running ? "screen sharing or recording tool running, bubbles stay visible to it" : "no screen sharing tool, fast capture allowed"));
            return true;
        }
        internal static string Name
        {
            get
            {
                if(mode==GlassMode.Off)return "off";
                string path=Light ? "light" : "full";
                return mode==GlassMode.Auto ? path+"(auto"+(slowDrag ? ",slow" : "")+")" : path;
            }
        }
        internal static void Configure(GlassMode next,CaptureMode capture)
        {
            if(!Enum.IsDefined(typeof(GlassMode),next))next=GlassMode.Auto;
            if(!Enum.IsDefined(typeof(CaptureMode),capture))capture=CaptureMode.Auto;
            if(next!=mode)slowDrag=false;
            mode=next;
            captureMode=(int)capture;
            BackdropSampler.RefreshDuplicationExclusion();
        }
        static void Note(string line){GlassStats.Note(line);}
        internal static void Report(GlassStats.Drag drag)
        {
            if(mode!=GlassMode.Auto || slowDrag || drag.Ticks<40)return;
            // A frame stalled past two display intervals, or UI work that leaves no room for
            // input, is visible as stutter. One such drag selects the lighter path.
            if(drag.P95Interval>36 || drag.AverageWork>9)
            {
                slowDrag=true;
                GlassStats.Note("auto: light path after slow drag");
            }
        }
    }

    // Cheap counters for one drag. Logging is opt-in: create glass-perf.on next to
    // Pisces.exe, or set PISCES_GLASS_PERF=1, to append summaries to glass-perf.log.
    internal static class GlassStats
    {
        internal sealed class Drag
        {
            public int Ticks,Paints,Lenses,Uploads,LockMisses,Moves,Captures,Width,Height;
            public double Seconds,AverageInterval,P95Interval,MaxInterval,AverageWork,MaxWork,
                AverageLens,MaxLens,AverageUpload,MaxUpload,AverageMove,AverageCapture,MaxCapture;
        }
        static readonly string Folder=AppDomain.CurrentDomain.BaseDirectory;
        internal static readonly bool Logging=File.Exists(Path.Combine(Folder,"glass-perf.on")) ||
            Environment.GetEnvironmentVariable("PISCES_GLASS_PERF")=="1";
        static readonly double Ms=1000.0/Stopwatch.Frequency;
        static bool active;
        static long started,lastRender;
        static readonly double[] intervals=new double[2048];
        static int ticks,paints,lenses,uploads,lockMisses,moves,width,height;
        static double work,maxWork,lens,maxLens,upload,maxUpload,move;
        static long captureTicks,maxCaptureTicks;
        static int captures;
        internal static bool Active { get { return active; } }
        internal static long Now { get { return Stopwatch.GetTimestamp(); } }

        internal static void Begin()
        {
            active=true;started=Now;lastRender=0;
            ticks=paints=lenses=uploads=lockMisses=moves=0;
            work=maxWork=lens=maxLens=upload=maxUpload=move=0;
            Interlocked.Exchange(ref captureTicks,0);Interlocked.Exchange(ref maxCaptureTicks,0);
            Interlocked.Exchange(ref captures,0);
        }
        internal static void Render(long renderingTicks)
        {
            if(!active)return;
            if(lastRender!=0 && ticks<intervals.Length)intervals[ticks++]=(renderingTicks-lastRender)/10000.0;
            lastRender=renderingTicks;
        }
        internal static void Paint(long start,int w,int h)
        {
            if(!active)return;
            double ms=(Now-start)*Ms;
            paints++;work+=ms;maxWork=Math.Max(maxWork,ms);width=w;height=h;
        }
        internal static void Lens(long start)
        {
            if(!active)return;
            double ms=(Now-start)*Ms;
            lenses++;lens+=ms;maxLens=Math.Max(maxLens,ms);
        }
        internal static void Upload(long start)
        {
            if(!active)return;
            double ms=(Now-start)*Ms;
            uploads++;upload+=ms;maxUpload=Math.Max(maxUpload,ms);
        }
        internal static void LockMiss(){if(active)lockMisses++;}
        internal static void Move(long start)
        {
            if(!active)return;
            moves++;move+=(Now-start)*Ms;
        }
        // Called on the capture thread.
        internal static void Capture(long start)
        {
            if(!active)return;
            long spent=Now-start;
            Interlocked.Add(ref captureTicks,spent);Interlocked.Increment(ref captures);
            long seen;
            while(spent>(seen=Interlocked.Read(ref maxCaptureTicks)) &&
                Interlocked.CompareExchange(ref maxCaptureTicks,spent,seen)!=seen){}
        }
        internal static void End()
        {
            if(!active)return;
            active=false;
            var drag=new Drag {Ticks=ticks,Paints=paints,Lenses=lenses,Uploads=uploads,LockMisses=lockMisses,Moves=moves,
                Width=width,Height=height,Seconds=(Now-started)*Ms/1000,Captures=Interlocked.CompareExchange(ref captures,0,0)};
            if(ticks>0)
            {
                var sorted=new double[ticks];
                Array.Copy(intervals,sorted,ticks);
                Array.Sort(sorted);
                double sum=0;foreach(var v in sorted)sum+=v;
                drag.AverageInterval=sum/ticks;
                drag.P95Interval=sorted[Math.Min(ticks-1,(int)Math.Ceiling(ticks*.95)-1)];
                drag.MaxInterval=sorted[ticks-1];
            }
            if(paints>0){drag.AverageWork=work/paints;drag.MaxWork=maxWork;}
            if(lenses>0){drag.AverageLens=lens/lenses;drag.MaxLens=maxLens;}
            if(uploads>0){drag.AverageUpload=upload/uploads;drag.MaxUpload=maxUpload;}
            if(moves>0)drag.AverageMove=move/moves;
            if(drag.Captures>0)
            {
                drag.AverageCapture=Interlocked.Read(ref captureTicks)*Ms/drag.Captures;
                drag.MaxCapture=Interlocked.Read(ref maxCaptureTicks)*Ms;
            }
            if(Logging)Write(drag);
            GlassQuality.Report(drag);
        }
        static void Write(Drag d)
        {
            var c=CultureInfo.InvariantCulture;
            Note(String.Format(c,
                "drag {0:0.0}s {1}x{2} glass={3}/"+GlassQuality.Display+"+"+GlassQuality.InputWindow+"/"+GlassQuality.Capture+" tier={4} ps2={5} | frames {6} avg {7:0.0} p95 {8:0.0} max {9:0.0} ms"+
                " | paint {10} work {11:0.00}/{12:0.0} | lens {13} {14:0.00}/{15:0.0} | upload {16} {17:0.00}/{18:0.0} miss {19}"+
                " | move {20} {21:0.00} | capture {22} {23:0.00}/{24:0.0}",
                d.Seconds,d.Width,d.Height,GlassQuality.Name,GlassQuality.RenderTier,GlassQuality.HardwareShaders ? "hw" : "no",
                d.Ticks,d.AverageInterval,d.P95Interval,d.MaxInterval,d.Paints,d.AverageWork,d.MaxWork,
                d.Lenses,d.AverageLens,d.MaxLens,d.Uploads,d.AverageUpload,d.MaxUpload,d.LockMisses,
                d.Moves,d.AverageMove,d.Captures,d.AverageCapture,d.MaxCapture));
        }
        internal static void Note(string line)
        {
            if(!Logging)return;
            try
            {
                File.AppendAllText(Path.Combine(Folder,"glass-perf.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+" "+line+"\r\n",new UTF8Encoding(false));
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
        }
    }
}
