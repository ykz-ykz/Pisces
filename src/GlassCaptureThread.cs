using System;
using System.Collections.Generic;
using System.Drawing;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Pisces
{
    // All visible bubbles share one desktop sampler on its owning STA.
    internal sealed class GlassCaptureThread
    {
        static readonly object gate=new object();
        static GlassCaptureThread current;
        int users;
        internal readonly Dispatcher Worker;
        readonly Dispatcher ui=Dispatcher.CurrentDispatcher;
        BackdropSampler sampler;
        long firstMiss,recreateAfter;
        sealed class Request
        {
            internal Rectangle Area;
            internal Action<Rectangle,int[]> Complete;
        }
        List<Request> pending;
        int[] batchPixels;
        internal bool HasPeers {get{return Volatile.Read(ref users)>1;}}
        internal void EnqueueIdle(Rectangle area,Action<Rectangle,int[]> complete)
        {
            if(pending==null)
            {
                pending=new List<Request>();
                ui.BeginInvoke(DispatcherPriority.Input,new Action(Flush));
            }
            pending.Add(new Request{Area=area,Complete=complete});
        }
        void Flush()
        {
            var requests=pending;pending=null;
            if(requests!=null)Worker.BeginInvoke(new Action(()=>CaptureBatch(requests)));
        }
        // Nearby quiet panes share one compositor read. Sparse or cross-monitor
        // panes keep their own capture so a wide desktop never becomes a full-frame copy.
        void CaptureBatch(List<Request> requests)
        {
            while(requests.Count>0)
            {
                var first=requests[0];requests.RemoveAt(0);
                var area=first.Area;
                long sum=(long)area.Width*area.Height;
                List<Request> group=null;
                if(requests.Count>0)
                {
                    var monitor=System.Windows.Forms.Screen.FromRectangle(area).Bounds;
                    for(int i=0;i<requests.Count;i++)
                    {
                        var next=requests[i];
                        var both=Rectangle.Union(area,next.Area);
                        long pixels=(long)both.Width*both.Height,total=sum+(long)next.Area.Width*next.Area.Height;
                        if(pixels>768*1024 || 2*pixels>3*total || !monitor.Contains(both))continue;
                        if(group==null)group=new List<Request>{first};
                        group.Add(next);requests.RemoveAt(i--);area=both;sum=total;
                    }
                }
                if(group==null){first.Complete(Rectangle.Empty,null);continue;}
                int count=area.Width*area.Height;
                if(batchPixels==null || batchPixels.Length<count)batchPixels=new int[count];
                bool captured=Read(area,batchPixels);
                foreach(var member in group)member.Complete(area,captured ? batchPixels : null);
            }
        }
        DesktopDuplication duplication;
        bool duplicationBroken;
        // True while reads come from Desktop Duplication. A read then costs a few
        // milliseconds instead of a Magnification round trip, so callers may sample often.
        internal static volatile bool Fast;
        internal bool Read(System.Drawing.Rectangle bounds,int[] target,bool keepWarm=false)
        {
            if(GlassQuality.Duplication && !duplicationBroken)
            {
                if(duplication==null)duplication=new DesktopDuplication();
                if(duplication.TryRead(bounds,target))
                {
                    firstMiss=0;Fast=true;
                    if(sampler!=null){sampler.Dispose();sampler=null;}
                    return true;
                }
                if(duplication.Broken)
                {
                    GlassStats.Note("capture: duplication unavailable, using magnifier ("+duplication.Problem+")");
                    duplication.Dispose();duplication=null;duplicationBroken=true;
                }
            }
            else if(duplication!=null){duplication.Dispose();duplication=null;}
            Fast=false;GlassQuality.Capture="magnifier";
            if(sampler==null)sampler=new BackdropSampler();
            if(sampler.TryReadExact(bounds,target,keepWarm)){firstMiss=0;recreateAfter=0;return true;}
            long now=Stopwatch.GetTimestamp();
            if(firstMiss==0)firstMiss=now;
            else if(now-firstMiss>Stopwatch.Frequency*2 && now>=recreateAfter)
            {
                // Recreate the same capture surface after a display/driver reset, with a
                // cooldown so continuous failures cannot thrash DWM / Magnification.dll.
                sampler.Dispose();sampler=null;firstMiss=0;
                recreateAfter=now+Stopwatch.Frequency*10;
            }
            return false;
        }

        GlassCaptureThread()
        {
            var started=new TaskCompletionSource<Dispatcher>();
            var thread=new Thread(delegate() {
                started.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { IsBackground=true,Name="Pisces glass" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Worker=started.Task.GetAwaiter().GetResult();
        }
        internal static GlassCaptureThread Acquire()
        {
            lock(gate)
            {
                if(current==null)current=new GlassCaptureThread();
                current.users++;
                return current;
            }
        }
        internal void Release()
        {
            Flush();
            Worker.BeginInvoke(new Action(delegate {
                lock(gate)
                {
                    if(--users==0)
                    {
                        if(sampler!=null)sampler.Dispose();
                        if(duplication!=null){duplication.Dispose();duplication=null;}
                        current=null;
                        Worker.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }
            }));
        }
    }
}
