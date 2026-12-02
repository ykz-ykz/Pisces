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
        readonly IntPtr exclude;
        readonly bool animate;
        GlassCaptureThread captureThread;
        readonly Action printReady;
        readonly WeakReference<Action> printObserver;
        int wakeQueued;
        volatile bool disposed;
        bool available,busy,pending,pendingSnapshot,active,tracking,resizing;
        int displayVersion,windowVersion,lensWidth,lensHeight,unchangedCaptures;
        Rectangle latestBounds, captureArea, tileBounds, lastCrop,previousTravelBounds;
        Size latestSize;
        int[] tile,spare,previousTravel;
        long lastStart,retryAfter,lastSourceChange;
        Rectangle failedArea;
        bool freshTile;
        LiquidLens lens;
        public GlassRenderer(IntPtr exclude,bool animate,Action ready,Action<Rectangle,int,int,LiquidLens,bool> present)
        {
            this.exclude=exclude;this.animate=animate;this.ready=ready;this.present=present;
            printReady=OnWindowPrinted;
            printObserver=new WeakReference<Action>(printReady);
            ui.BeginInvoke(new Action(delegate {
                if(disposed)return;
                available=true;this.ready();
            }));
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
            DrawCrop();
            Schedule();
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
            if(tile==null || tileBounds.IsEmpty)return;
            // While growing past the retained desktop tile, rebuild the optics at the new
            // size using its nearest available pixels. Stretching finished glass produces
            // a second, differently curved edge until the larger capture arrives.
            var source=tile;
            var sourceBounds=tileBounds;
            bool covered=sourceBounds.Contains(b);
            if(!covered && tracking && previousTravel!=null && previousTravelBounds.Contains(b))
            {
                source=previousTravel;
                sourceBounds=previousTravelBounds;
                covered=true;
            }
            if(!covered && (lens==null || (lensWidth==w && lensHeight==h)))return;
            if(lens==null)lens=new LiquidLens(w,h,animate,null);
            bool sizeChanged=lensWidth!=w || lensHeight!=h;
            bool geometry=lastCrop!=b || sizeChanged;
            if(!geometry && lens.Tone==(lens.Dark ? 1 : 0))
            {
                if(!freshTile)return;
                if(identicalInput)
                {
                    freshTile=false;
                    present(b,w,h,lens,false);
                    return;
                }
            }
            lens.Resize(w,h);
            var crop=new Rectangle(b.X-sourceBounds.X,b.Y-sourceBounds.Y,b.Width,b.Height);
            bool changed=lens.Update(source,crop,sourceBounds.Size);
            freshTile=false;lastCrop=covered ? b : Rectangle.Empty;lensWidth=w;lensHeight=h;
            // Moving across identical desktop pixels only changes their screen address.
            // Uploading the same bitmap dirties the glass and its WPF effects again.
            present(b,w,h,lens,changed || sizeChanged);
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
        void OnWindowPrinted()
        {
            if(disposed || ui.HasShutdownStarted || Interlocked.Exchange(ref wakeQueued,1)!=0)return;
            ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                Interlocked.Exchange(ref wakeQueued,0);
                Schedule(true);
            }));
        }
        void Schedule(bool cachedOnly=false)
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
            if(capture==failedArea && now<retryAfter)capture=viewport;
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
            int maxRate=uncovered ? 60 : quietDrag && retained ? 10 : quietSource ? 20 : tracking || resizing ? 30 : 75;
            if(!cachedOnly && ((tracking && tile!=null) || tileBounds==capture) && now-lastStart<Stopwatch.Frequency/maxRate)return;
            if(busy)
            {
                if(cachedOnly)pendingSnapshot=true;else pending=true;
                return;
            }
            busy=true;
            if(!cachedOnly)lastStart=now;
            int version=displayVersion;
            var buffer=spare;spare=null;
            var previous=freshTile || lastCrop!=viewport ? null : tile;
            var previousBounds=tileBounds;
            // During resize the viewport can change while this read is in flight.
            // Comparing the retained transition tile also covers the next layout frame.
            var compareBounds=resizing && previousBounds==capture ? capture : viewport;
            var worker=captureThread;
            worker.Worker.BeginInvoke(new Action(delegate {
                if(disposed)return;
                if(windowVersion!=version){worker.Windows.Reset();windowVersion=version;}
                var exclusions=BackdropSampler.Exclusions;
                var published=capture;
                var target=CaptureBuffer(buffer,capture);
                bool captured=worker.Windows.Read(capture,exclusions,exclude,target,printObserver,cachedOnly);
                if(!captured && capture!=viewport)
                {
                    published=viewport;
                    captured=worker.Windows.Read(viewport,exclusions,exclude,target,printObserver,cachedOnly);
                }
                var pixels=captured && ReferenceEquals(exclusions,BackdropSampler.Exclusions) ? target : null;
                bool identical=pixels!=null && previous!=null && SameCrop(previous,previousBounds,pixels,published,compareBounds);
                ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                    if(disposed)return;
                    if(active && version==displayVersion)
                    {
                        if(!cachedOnly || pixels!=null)
                        {
                            unchangedCaptures=identical ? Math.Min(2,unchangedCaptures+1) : 0;
                            if(!identical)lastSourceChange=Stopwatch.GetTimestamp();
                        }
                        if(!cachedOnly && published!=capture){failedArea=capture;retryAfter=Stopwatch.GetTimestamp()+Stopwatch.Frequency/2;}
                        if(pixels!=null)
                        {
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
                                else spare=tile;
                                tile=pixels;tileBounds=published;freshTile=true;
                                if(!tracking)DrawCrop(unchanged);
                            }
                        }
                        else
                        {
                            spare=target;
                            if(!cachedOnly)present(latestBounds,latestSize.Width,latestSize.Height,null,false);
                        }
                    }
                    busy=false;
                    if(pending){pending=false;Schedule();}
                    if(pendingSnapshot)
                    {
                        pendingSnapshot=false;
                        // A regular read already in flight will see the just-published cache.
                        if(!busy)Schedule(true);
                    }
                }));
            }));
        }
        static int[] CaptureBuffer(int[] buffer,Rectangle area)
        {
            int count=area.Width*area.Height;
            return buffer!=null && buffer.Length>=count && buffer.Length<=Math.Max(32768,count*3)
                ? buffer : new int[(count+4095)&~4095];
        }
        public void DisplayChanged()
        {
            Interlocked.Increment(ref displayVersion);active=pending=pendingSnapshot=false;
            unchangedCaptures=0;
            tileBounds=lastCrop=failedArea=Rectangle.Empty;tile=spare=previousTravel=null;
        }
        public void DiscardMaterial()
        {
            lens=null;tileBounds=lastCrop=Rectangle.Empty;
        }
        public void Pause()
        {
            DisplayChanged();
            DiscardMaterial();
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
