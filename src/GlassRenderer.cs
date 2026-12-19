using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed class GlassRenderer : IDisposable
    {
        readonly Dispatcher ui=Dispatcher.CurrentDispatcher;
        readonly Action ready;
        readonly Action<Rectangle,int,int,LiquidLens,bool> present;
        readonly Func<DesktopDuplication.GlassFrame,bool> presentDirect;
        readonly Action directUnavailable;
        DesktopDuplication.GpuLens gpu;
        bool drawingDirect,queuedDirect,drainCpu;
        internal bool FollowDesktop;
        internal bool CanFollow {get{return gpu!=null && !tracking && !resizing && !captureThread.HasPeers;}}
        long retryDirect;
        int directFailures;

        readonly bool animate;
        GlassCaptureThread captureThread;
        volatile bool disposed;
        bool available,busy,pending,active,tracking,resizing,workerDrawing;
        int displayVersion,lensWidth,lensHeight,unchangedCaptures,misses;
        Rectangle latestBounds, captureArea, tileBounds, lastCrop,previousTravelBounds;
        Size latestSize;
        int[] tile,spare,previousTravel;
        long lastStart,retryAfter,lastSourceChange;
        Rectangle failedArea;
        bool freshTile,fast;
        Action deferredCapture;
        LiquidLens lens;
        public GlassRenderer(bool animate,Action ready,Action<Rectangle,int,int,LiquidLens,bool> present,
            Func<DesktopDuplication.GlassFrame,bool> presentDirect=null,Action directUnavailable=null)
        {
            this.animate=animate;this.ready=ready;this.present=present;
            this.presentDirect=presentDirect;
            this.directUnavailable=directUnavailable;
            ui.BeginInvoke(new Action(delegate {
                if(disposed)return;
                available=true;this.ready();
            }));
        }
        internal void Prepare(Point anchor)
        {
            if(disposed || captureThread!=null || presentDirect==null)return;
            captureThread=GlassCaptureThread.Acquire();
            captureThread.Prepare(anchor);
        }
        public void Request(Rectangle bounds,int width,int height,Rectangle preferred,bool moving=false,bool sizeChanging=false)
        {
            if(disposed || width<1 || height<1)return;
            if(captureThread==null)captureThread=GlassCaptureThread.Acquire();
            latestBounds=bounds;latestSize=new Size(width,height);
            tracking=moving;
            if(!moving)previousTravel=null;
            resizing=sizeChanging;
            captureArea=preferred.Contains(bounds) && (long)preferred.Width*preferred.Height<=16777216 ? preferred : bounds;
            active=true;
            Poll();
        }
        public void Poll()
        {
            if(disposed || !active)return;
            if(available && PresentOnGpu())return;
            DrawCrop();
            Schedule();
        }
        bool PresentOnGpu()
        {
            drainCpu=false;
            if(presentDirect==null || Stopwatch.GetTimestamp()<retryDirect)return false;
            var screen=System.Windows.Forms.Screen.FromRectangle(latestBounds);
            if(!BackdropSampler.CanDuplicate(screen.Primary) || !screen.Bounds.Contains(latestBounds)){
                if(gpu!=null && directUnavailable!=null)directUnavailable();
                ReleaseDirect();
                return false;
            }
            // The chain belongs to one display generation. At most one frame may
            // be in flight. While it renders, replace the pending crop in place.
            if(drawingDirect){queuedDirect=true;return true;}
            if(gpu==null){
                // Drain one compatibility frame before switching. Scheduling more
                // CPU work here can indefinitely delay recovery during a drag.
                if(workerDrawing || busy){pending=false;drainCpu=true;return true;}
                gpu=new DesktopDuplication.GpuLens(animate);
                tile=spare=previousTravel=null;lens=null;
                lastCrop=tileBounds=Rectangle.Empty;
            }
            var current=gpu;
            var worker=captureThread;
            var bounds=latestBounds;
            var size=latestSize;
            // A stationary, transparent WPF window can be clocked at 60 Hz
            // even on a much faster output. While its backdrop is moving,
            // follow actual desktop events. Never block input, a drag, a resize
            // or the sampler serving other windows on an advance frame wait.
            bool paced=FollowDesktop && CanFollow;
            drawingDirect=true;
            queuedDirect=false;
            worker.Worker.BeginInvoke(new Action(delegate {
                if(disposed)return;
                DesktopDuplication.GlassFrame frame=default(DesktopDuplication.GlassFrame);
                long begin=GlassStats.Now;
                try{frame=worker.Render(current,bounds,size,paced ? 7u : 0u);}
                catch(Exception ex){
                    if(ex is OutOfMemoryException)throw;
                    GlassStats.Note("glass GPU: "+ex.Message);
                }
                long spent=GlassStats.Now-begin;
                ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                    if(disposed || current!=gpu)return;
                    GlassStats.DirectFrame(spent,frame.Changed);
                    drawingDirect=false;
                    if(frame.Chain==IntPtr.Zero || !presentDirect(frame)){
                        if(directUnavailable!=null)directUnavailable();
                        ReleaseDirect();
                        int seconds=Math.Min(15,1<<directFailures);
                        directFailures=Math.Min(4,directFailures+1);
                        retryDirect=Stopwatch.GetTimestamp()+Stopwatch.Frequency*seconds;
                        Poll();
                    }
                    else {
                        directFailures=0;
                        if(queuedDirect || (FollowDesktop && CanFollow))Poll();
                    }
                }));
            }));
            return true;
        }
        void ReleaseDirect()
        {
            var old=gpu;
            gpu=null;drawingDirect=queuedDirect=drainCpu=FollowDesktop=false;
            if(old!=null)captureThread.Worker.BeginInvoke(new Action(old.Dispose));
        }
        bool Covers(Rectangle bounds){return tile!=null && tileBounds.Contains(bounds);}
        static void CopyRegion(int[] source,Rectangle src,int[] target,Rectangle dst,Rectangle region)
        {
            int from=(region.Y-src.Y)*src.Width+region.X-src.X,to=(region.Y-dst.Y)*dst.Width+region.X-dst.X;
            for(int y=0;y<region.Height;y++,from+=src.Width,to+=dst.Width)
                Array.Copy(source,from,target,to,region.Width);
        }
        void DrawCrop(bool identicalInput=false)
        {
            var b=latestBounds;
            int w=latestSize.Width,h=latestSize.Height;
            if(workerDrawing || drainCpu || tile==null || tileBounds.IsEmpty)return;
            var source=tile;
            var sourceBounds=tileBounds;
            bool covered=sourceBounds.Contains(b);
            if(!covered && tracking && previousTravel!=null && previousTravelBounds.Contains(b))
            {
                source=previousTravel;
                sourceBounds=previousTravelBounds;
                covered=true;
            }
            if(!covered)return;
            var work=lens;
            bool sizeChanged=work==null || lensWidth!=w || lensHeight!=h;
            bool geometry=lastCrop!=b || sizeChanged;
            if(!geometry && work.Tone==(work.Dark ? 1 : 0))
            {
                if(!freshTile)return;
                if(identicalInput)
                {
                    freshTile=false;
                    present(b,w,h,work,false);
                    return;
                }
            }
            // The capture STA may be inside a long Magnification callback. Keep
            // sampling the retained tile independently, never on the input thread.
            var crop=new Rectangle(b.X-sourceBounds.X,b.Y-sourceBounds.Y,b.Width,b.Height);
            int version=displayVersion;
            bool read=geometry || (freshTile && !identicalInput);
            freshTile=false;
            workerDrawing=true;
            ThreadPool.QueueUserWorkItem(delegate {
                long start=GlassStats.Now;
                if(work==null)work=new LiquidLens(w,h,animate,null);
                else work.Resize(w,h);
                bool changed=work.Update(source,crop,sourceBounds.Size,read);
                long spent=GlassStats.Now-start;
                ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                    if(disposed)return;
                    workerDrawing=false;
                    GlassStats.LensElapsed(spent);
                    bool current=version==displayVersion && active;
                    if(current){
                        lens=work;lastCrop=b;lensWidth=w;lensHeight=h;
                        present(b,w,h,work,changed || sizeChanged);
                    }
                    var complete=deferredCapture;
                    deferredCapture=null;
                    if(complete!=null)complete();
                    if(drainCpu){Poll();return;}
                    if(active && (!current || b!=latestBounds || latestSize.Width!=w || latestSize.Height!=h))
                        DrawCrop();
                }));
            });
        }
        // Compare only the visible crop on the capture thread. Keep the rest of the new
        // tile for immediate redraw when the user drags into a neighbouring region.
        static bool SameCrop(int[] previous,Rectangle oldTile,int[] captured,Rectangle newTile,Rectangle crop)
        {
            if(!oldTile.Contains(crop) || !newTile.Contains(crop))return false;
            int a=(crop.Y-oldTile.Y)*oldTile.Width+crop.X-oldTile.X;
            int b=(crop.Y-newTile.Y)*newTile.Width+crop.X-newTile.X;
            for(int y=0;y<crop.Height;y++,a+=oldTile.Width,b+=newTile.Width)
                for(int x=0;x<crop.Width;x++)
                    if(previous[a+x]!=captured[b+x])return false;
            return true;
        }
        void Schedule()
        {
            if(!available || !active || disposed)return;
            long now=Stopwatch.GetTimestamp();
            Rectangle capture=captureArea,viewport=latestBounds;
            bool retained=tracking && Covers(capture);
            if(retained)
            {
                // Only the pixels immediately under the lens need live updates.
                var patch=viewport;
                patch.Inflate(24,24);
                capture=Rectangle.Intersect(tileBounds,patch);
            }
            if(capture==failedArea && now<retryAfter)return;
            // A moving lens still draws from the tile at pointer speed. Sampling the same
            // static desktop at that rate only wakes the compositor. Retargeting a
            // capture must respect the budget even when crossing successive tiles.
            bool quietDrag=tracking && unchangedCaptures>=2;
            // A tint transition still needs smooth display frames. It does not
            // need a new desktop capture for every one of those frames.
            bool quietSource=!tracking && !resizing && unchangedCaptures>=2 &&
                now-lastSourceChange>=Stopwatch.Frequency/8 && tileBounds==capture;
            // The live timer is nominally 15 ms. Leave jitter headroom so a tick just
            // before a 16.7 ms boundary does not skip a whole display frame.
            bool uncovered=tracking && !Covers(viewport) && (previousTravel==null || !previousTravelBounds.Contains(viewport));
            // A desktop read costs tens of milliseconds and wakes the compositor. While the
            // retained tile still covers a moving lens, refresh only slowly for live video.
            int maxRate=uncovered ? 60 : tracking && retained ? (fast ? (GlassQuality.Light ? 15 : 30) : GlassQuality.Light || quietDrag ? 3 : 6) :
                quietSource ? (fast ? 10 : 5) : tracking || resizing ? 30 : fast && !GlassQuality.Light ? 90 : 75;
            bool idle=quietSource && !tracking && !resizing;
            long period=Stopwatch.Frequency/maxRate;
            if(idle ? now/period==lastStart/period :
                ((tracking && tile!=null) || tileBounds==capture) && now-lastStart<period)return;
            if(busy)
            {
                pending=true;
                return;
            }
            busy=true;
            lastStart=now;
            int version=displayVersion;
            var buffer=spare;spare=null;
            var previous=freshTile || lastCrop!=viewport ? null : tile;
            var previousBounds=tileBounds;
            // During resize the viewport can change while this read is in flight.
            // Comparing the retained transition tile also covers the next layout frame.
            var compareBounds=resizing && previousBounds==capture ? capture : viewport;
            var worker=captureThread;
            Action<Rectangle,int[]> sample=delegate(Rectangle sharedArea,int[] shared) {
                if(disposed)return;
                // Compare a shared desktop frame in place. Quiet panes can keep their
                // entire existing tile, including the pixels reserved for the next drag.
                bool reuse=shared!=null && previous!=null && previousBounds==capture &&
                    SameCrop(previous,previousBounds,shared,sharedArea,capture);
                var target=reuse ? previous : CaptureBuffer(buffer,capture);
                long readStart=GlassStats.Now;
                bool captured=sharedArea.IsEmpty ? worker.Read(capture,target,!idle) : shared!=null;
                if(sharedArea.IsEmpty)GlassStats.Capture(readStart);
                if(shared!=null && !reuse)CopyRegion(shared,sharedArea,target,capture,capture);
                bool identical=reuse || (captured && previous!=null && SameCrop(previous,previousBounds,target,capture,compareBounds));
                bool readFast=worker.Fast;
                Action complete=delegate {
                    if(disposed)return;
                    if(active && version==displayVersion)
                    {
                        if(captured)
                        {
                            fast=readFast;
                            var pixels=target;
                            var published=capture;
                            failedArea=Rectangle.Empty;misses=0;
                            unchangedCaptures=identical ? Math.Min(2,unchangedCaptures+1) : 0;
                            if(!identical)lastSourceChange=Stopwatch.GetTimestamp();
                            if(tracking && tile!=null && tileBounds!=published &&
                                (tileBounds.Contains(published) || (retained && Covers(latestBounds))))
                            {
                                // A driver may return only its old viewport. Update that patch
                                // without throwing away the rest of the clean travel tile.
                                var overlap=Rectangle.Intersect(published,tileBounds);
                                if(overlap.Width>0 && overlap.Height>0)CopyRegion(pixels,published,tile,tileBounds,overlap);
                                spare=pixels;freshTile=true;
                                // The pointer's next render tick consumes the newest pixels.
                            }
                            else if(tracking && !published.Contains(latestBounds) && Covers(latestBounds))
                            {
                                spare=previousTravel;previousTravel=pixels;previousTravelBounds=published;
                            }
                            else
                            {
                                bool unchanged=identical && compareBounds.Contains(latestBounds) && ReferenceEquals(previous,tile);
                                // Keep one adjacent filtered tile for a reversal, separate
                                // from the spare buffer used for the next capture.
                                if(tracking && tile!=null && tileBounds!=published && !published.Contains(tileBounds))
                                {
                                    spare=previousTravel;previousTravel=tile;previousTravelBounds=tileBounds;
                                }
                                else spare=reuse ? buffer : tile;
                                tile=pixels;tileBounds=published;freshTile=true;
                                if(!tracking || lastCrop!=latestBounds)DrawCrop(unchanged);
                            }
                        }
                        else
                        {
                            // A missed desktop frame changes neither the texture nor its palette.
                            misses=Math.Min(5,misses+1);
                            failedArea=capture;
                            retryAfter=Stopwatch.GetTimestamp()+Stopwatch.Frequency*(1<<misses)/120;
                            spare=target;
                        }
                    }
                    busy=false;
                    if(drainCpu)Poll();
                    else if(pending){pending=false;Schedule();}
                };
                ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                    // A patch or buffer swap must not recycle the tile being read.
                    // busy stays set until this single outstanding result is consumed.
                    if(workerDrawing)deferredCapture=complete;
                    else complete();
                }));
            };
            if(idle && worker.HasPeers)worker.EnqueueIdle(capture,sample);
            else worker.Worker.BeginInvoke(new Action(()=>sample(Rectangle.Empty,null)));
        }
        static int[] CaptureBuffer(int[] buffer,Rectangle area)
        {
            int count=area.Width*area.Height;
            return buffer!=null && buffer.Length>=count && buffer.Length<=Math.Max(32768,count*3)
                ? buffer : new int[(count+4095)&~4095];
        }
        public void DisplayChanged(bool resetOutputs=false)
        {
            ReleaseDirect();
            if(resetOutputs && captureThread!=null)captureThread.ResetOutputs();
            retryDirect=directFailures=0;
            Interlocked.Increment(ref displayVersion);active=pending=false;
            unchangedCaptures=misses=0;
            fast=freshTile=false;
            lens=null;lastStart=0;
            tileBounds=lastCrop=failedArea=Rectangle.Empty;tile=spare=previousTravel=null;
        }
        public void Pause()
        {
            DisplayChanged();
            lens=null;
            if(captureThread!=null){captureThread.Release();captureThread=null;}
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            Pause();
        }
    }
}
