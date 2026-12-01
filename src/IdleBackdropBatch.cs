using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Windows.Threading;

namespace Pisces
{
    // The shared idle tick offers every quiet bubble before returning to the UI
    // dispatcher. Merge only this turn's requests, without a timer or an extra frame.
    internal sealed class IdleBackdropBatch
    {
        const int MaxPixels=768*1024;
        readonly Dispatcher ui,worker;
        readonly WindowBackdrop windows;
        List<Request> pending;
        int[] scratch;
        long retryAfter;

        sealed class Request
        {
            public Rectangle Area;
            public Func<BackdropSampler> Native;
            public Action<Rectangle,int[]> Complete;
        }
        internal IdleBackdropBatch(Dispatcher ui,Dispatcher worker,WindowBackdrop windows)
        {
            this.ui=ui;this.worker=worker;this.windows=windows;
        }
        internal void Enqueue(Rectangle area,Func<BackdropSampler> native,Action<Rectangle,int[]> complete)
        {
            if(pending==null)
            {
                pending=new List<Request>();
                ui.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                    var requests=pending;
                    pending=null;
                    worker.BeginInvoke(new Action(delegate { Capture(requests); }));
                }));
            }
            pending.Add(new Request {Area=area,Native=native,Complete=complete});
        }
        static long Pixels(Rectangle area) { return (long)area.Width*area.Height; }
        internal void ReleaseBuffer() { scratch=null; }

        void Capture(List<Request> requests)
        {
            long now=Stopwatch.GetTimestamp();
            while(requests.Count!=0)
            {
                var first=requests[0];
                requests.RemoveAt(0);
                var sampler=first.Native();
                var union=first.Area;
                long total=Pixels(union);
                List<Request> members=null;
                if(requests.Count!=0 && sampler!=null && total<=MaxPixels && now>=retryAfter)
                {
                    var monitor=Screen.FromRectangle(union).Bounds;
                    for(int i=0;i<requests.Count;i++)
                    {
                        var next=requests[i];
                        var combined=Rectangle.Union(union,next.Area);
                        long combinedPixels=Pixels(combined),sum=total+Pixels(next.Area);
                        if(combinedPixels>MaxPixels || 2*combinedPixels>3*sum ||
                            !monitor.Contains(combined) || next.Native()==null)continue;
                        if(members==null)members=new List<Request> {first};
                        members.Add(next);
                        requests.RemoveAt(i--);
                        union=combined;
                        total=sum;
                    }
                }
                if(members==null){first.Complete(Rectangle.Empty,null);continue;}
                int count=(int)Pixels(union);
                if(scratch==null || scratch.Length<count || scratch.Length>Math.Max(32768,count*3))
                    scratch=new int[(count+4095)&~4095];
                bool captured=sampler.TryReadParked(union,scratch);
                if(captured)windows.Trim(now);
                else retryAfter=now+Stopwatch.Frequency;
                foreach(var member in members)
                    member.Complete(union,captured ? scratch : null);
            }
        }
    }
}
