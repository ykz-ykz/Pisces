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
        int users,resetQueued;
        DispatcherTimer expiry;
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
        readonly Dictionary<string,DesktopDuplication> duplications=new Dictionary<string,DesktopDuplication>();
        readonly Dictionary<string,long> retryDuplication=new Dictionary<string,long>();
        long nextTrim;
        void Trim(string name,long now)
        {
            if(now<nextTrim || duplications.Count==0)return;
            nextTrim=now+Stopwatch.Frequency;
            // A live pane on one monitor must not keep an old monitor's desktop
            // texture or duplication session indefinitely after crossing displays.
            string expired=null;
            foreach(var entry in duplications){
                if(entry.Key!=name && now-entry.Value.LastUse>3*Stopwatch.Frequency){
                    expired=entry.Key;break;
                }
            }
            if(expired!=null){duplications[expired].Dispose();duplications.Remove(expired);}
        }
        DesktopDuplication ForDisplay(string name)
        {
            long now=Stopwatch.GetTimestamp();
            Trim(name,now);
            DesktopDuplication duplication;
            if(!duplications.TryGetValue(name,out duplication))
                duplications.Add(name,duplication=new DesktopDuplication{DisplayName=name});
            duplication.LastUse=now;
            return duplication;
        }
        internal static void Warm(Point anchor)
        {
            // The constructor and first WPF measure can overlap cold driver
            // startup. A window that is never shown must not keep a worker alive.
            lock(gate){if(current!=null)return;}
            var thread=Acquire();
            thread.Prepare(anchor);
            thread.Release();
        }
        internal void Prepare(Point anchor)
        {
            Worker.BeginInvoke(new Action(delegate{
                try{
                    var display=System.Windows.Forms.Screen.FromPoint(anchor);
                    if(GlassQuality.DuplicateDisplay(display.Primary))
                        ForDisplay(display.DeviceName).Prepare(new Rectangle(display.Bounds.Location,new Size(1,1)));
                }catch(Exception ex){
                    if(ex is OutOfMemoryException)throw;
                    GlassStats.Note("glass prepare: "+ex.Message);
                }
            }));
        }
        internal void ResetOutputs()
        {
            if(Interlocked.Exchange(ref resetQueued,1)!=0)return;
            Worker.BeginInvoke(new Action(delegate{
                Interlocked.Exchange(ref resetQueued,0);
                FreeOutputs();
            }));
        }
        void FreeOutputs()
        {
            if(sampler!=null){sampler.Dispose();sampler=null;}
            firstMiss=recreateAfter=0;
            foreach(var capture in duplications.Values)capture.Dispose();
            duplications.Clear();retryDuplication.Clear();
            batchPixels=null;
        }
        internal DesktopDuplication.GlassFrame Render(DesktopDuplication.GpuLens lens,Rectangle bounds,Size size,uint waitMs)
        {
            var display=System.Windows.Forms.Screen.FromRectangle(bounds);
            long retry;
            if(!display.Bounds.Contains(bounds) || !BackdropSampler.CanDuplicate(display.Primary) ||
                (retryDuplication.TryGetValue(display.DeviceName,out retry) && Stopwatch.GetTimestamp()<retry))
                return default(DesktopDuplication.GlassFrame);
            var source=ForDisplay(display.DeviceName);
            var result=lens.Draw(source,bounds,size,waitMs);
            if(result.Chain!=IntPtr.Zero)GlassQuality.Capture="DXGI+D3D11";
            return result;
        }
        // True while reads come from Desktop Duplication. A read then costs a few
        // milliseconds instead of a Magnification round trip, so callers may sample often.
        internal bool Fast {get;private set;}
        internal bool Read(System.Drawing.Rectangle bounds,int[] target,bool keepWarm=false)
        {
            var display=System.Windows.Forms.Screen.FromRectangle(bounds);
            bool useDuplication=BackdropSampler.CanDuplicate(display.Primary);
            long retry;
            if(useDuplication &&
                (!retryDuplication.TryGetValue(display.DeviceName,out retry) || Stopwatch.GetTimestamp()>=retry))
            {
                var duplication=ForDisplay(display.DeviceName);
                if(duplication.TryRead(bounds,target))
                {
                    Fast=true;
                    GlassQuality.Capture="duplication";
                    return true;
                }
                if(duplication.Broken)
                {
                    GlassStats.Note("capture: duplication unavailable on "+display.DeviceName+" ("+duplication.Problem+")");
                    duplication.Dispose();
                    duplications.Remove(display.DeviceName);
                    retryDuplication[display.DeviceName]=Stopwatch.GetTimestamp()+15*Stopwatch.Frequency;
                }
            }
            else if(!useDuplication)
            {
                Trim(display.DeviceName,Stopwatch.GetTimestamp());
                DesktopDuplication previous;
                if(duplications.TryGetValue(display.DeviceName,out previous))
                {
                    previous.Dispose();
                    duplications.Remove(display.DeviceName);
                }
                retryDuplication.Remove(display.DeviceName);
            }
            // Some secondary outputs support filtered Magnification. Try the
            // exact local crop there too. The sampler rejects cleared surfaces.
            if(!display.Bounds.Contains(bounds))return false;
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
                lock(gate){if(--users!=0)return;}
                if(sampler!=null){sampler.Dispose();sampler=null;}
                batchPixels=null;
                foreach(var capture in duplications.Values)capture.Park();
                if(expiry==null){
                    expiry=new DispatcherTimer {Interval=TimeSpan.FromSeconds(3)};
                    expiry.Tick+=Expire;
                }
                expiry.Stop();expiry.Start();
            }));
        }
        void Expire(object sender,EventArgs args)
        {
            expiry.Stop();
            lock(gate){
                if(users!=0)return;
                current=null;
            }
            // Never hold the UI's acquisition lock during driver shutdown.
            FreeOutputs();
            Worker.BeginInvokeShutdown(DispatcherPriority.Background);
        }
    }
}
