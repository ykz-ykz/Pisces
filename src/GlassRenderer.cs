using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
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
        readonly GlassCaptureThread captureThread;
        readonly Action printReady;
        readonly WeakReference<Action> printObserver;
        int wakeQueued;
        volatile bool disposed;
        bool available,busy,pending,pendingSnapshot,active,parkSampler,tracking,resizing;
        int displayVersion,samplerVersion,lensWidth,lensHeight,unchangedCaptures;
        Rectangle latestBounds, captureArea, tileBounds, lastCrop,previousTravelBounds;
        Size latestSize;
        int[] tile,spare,previousTravel;
        long lastStart,retryAfter,lastSourceChange;
        Rectangle failedArea;
        bool freshTile;
        BackdropSampler sampler,travelSampler;
        long retryTravelAt;
        LiquidLens lens;
        public GlassRenderer(IntPtr exclude,bool animate,Action ready,Action<Rectangle,int,int,LiquidLens,bool> present)
        {
            this.exclude=exclude;this.animate=animate;this.ready=ready;this.present=present;
            printReady=OnWindowPrinted;
            printObserver=new WeakReference<Action>(printReady);
            captureThread=GlassCaptureThread.Acquire();
            ui.BeginInvoke(new Action(delegate {
                if(disposed)return;
                available=true;this.ready();
            }));
        }
        public void Request(Rectangle bounds,int width,int height,Rectangle preferred,bool uncovered=false,bool park=false,bool moving=false,bool sizeChanging=false)
        {
            if(disposed || width<1 || height<1)return;
            latestBounds=bounds;latestSize=new Size(width,height);
            tracking=moving;
            if(!moving)previousTravel=null;
            resizing=sizeChanging;
            captureArea=preferred.Contains(bounds) && (long)preferred.Width*preferred.Height<=16777216 ? preferred : bounds;
            active=true;
            if(uncovered && tile==null)
            {
                tile=ReadDesktop(bounds);
                if(tile!=null){tileBounds=bounds;freshTile=true;}
            }
            Poll(park);
        }
        public void Poll(bool park)
        {
            if(disposed || !active)return;
            parkSampler=park;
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
        static int[] ReadDesktop(Rectangle bounds)
        {
            if(bounds.Width<1 || bounds.Height<1 || (long)bounds.Width*bounds.Height>16777216)return null;
            int count=bounds.Width*bounds.Height;
            var pixels=new int[count];
            var pin=GCHandle.Alloc(pixels,GCHandleType.Pinned);
            try
            {
                using(var bitmap=new Bitmap(bounds.Width,bounds.Height,bounds.Width*4,PixelFormat.Format32bppRgb,pin.AddrOfPinnedObject()))
                using(var graphics=Graphics.FromImage(bitmap))
                    graphics.CopyFromScreen(bounds.Location,Point.Empty,bounds.Size);
                return pixels;
            }
            catch(Win32Exception){return null;}
            catch(ExternalException){return null;}
            finally {pin.Free();}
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
            bool movingAtSubmit=tracking;
            bool prefetch=tracking && !retained && capture!=viewport;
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
            bool park=parkSampler || quietDrag || quietSource;
            var previous=freshTile || lastCrop!=viewport ? null : tile;
            var previousBounds=tileBounds;
            // During resize the viewport can change while this read is in flight.
            // Comparing the retained transition tile also covers the next layout frame.
            var compareBounds=resizing && previousBounds==capture ? capture : viewport;
            Action<Rectangle,int[]> sample=delegate(Rectangle sharedArea,int[] sharedPixels) {
                if(disposed)return;
                if(!cachedOnly && (sampler==null || samplerVersion!=version))
                {
                    ReleaseTravelSampler();
                    if(sampler!=null){sampler.Dispose();captureThread.Windows.Reset();}
                    sampler=new BackdropSampler(exclude);samplerVersion=version;
                }
                var current=samplerVersion==version ? sampler : null;
                // Keep separate native sizes for occasional lookahead and live patches.
                // Alternating both sizes on one Magnifier makes Windows reallocate its surface.
                if(!movingAtSubmit)ReleaseTravelSampler();
                int[] pixels=null;
                var published=capture;
                if(prefetch && !cachedOnly && current!=null && current.CanShareIdle && Stopwatch.GetTimestamp()>=retryTravelAt)
                {
                    if(travelSampler==null)travelSampler=new BackdropSampler(exclude);
                    if(travelSampler.Available)
                    {
                        current.Suspend();
                        buffer=CaptureBuffer(buffer,capture);
                        if(travelSampler.TryReadParked(capture,buffer))pixels=buffer;
                        else retryTravelAt=Stopwatch.GetTimestamp()+Stopwatch.Frequency;
                    }
                }
                if(sharedPixels!=null)
                {
                    pixels=CaptureBuffer(buffer,capture);
                    CopyRegion(sharedPixels,sharedArea,pixels,capture,capture);
                }
                else if(current!=null && pixels==null)
                {
                    pixels=current.Read(capture,buffer,captureThread.Windows,printObserver,cachedOnly);
                    if(pixels==null && capture!=viewport)
                    {
                        published=viewport;
                        pixels=current.Read(published,buffer,captureThread.Windows,printObserver,cachedOnly);
                    }
                    if(pixels!=null)pixels=current.DetachPixels();
                }
                if(!cachedOnly && current!=null && (park || pixels==null))current.Suspend();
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
                        else if(!cachedOnly)
                            present(latestBounds,latestSize.Width,latestSize.Height,null,false);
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
            };
            if(!cachedOnly && park && !tracking && !resizing && previous!=null && captureThread.HasPeers)
                captureThread.Idle.Enqueue(capture,delegate {
                    return !disposed && Volatile.Read(ref displayVersion)==version && samplerVersion==version &&
                        sampler!=null && sampler.CanShareIdle ? sampler : null;
                },sample);
            else
                captureThread.Worker.BeginInvoke(new Action(delegate {sample(Rectangle.Empty,null);}));
        }
        static int[] CaptureBuffer(int[] buffer,Rectangle area)
        {
            int count=area.Width*area.Height;
            return buffer!=null && buffer.Length>=count && buffer.Length<=Math.Max(32768,count*3)
                ? buffer : new int[(count+4095)&~4095];
        }
        void ReleaseTravelSampler()
        {
            // Both native handles are owned exclusively by the capture dispatcher.
            if(travelSampler!=null){travelSampler.Dispose();travelSampler=null;}
            retryTravelAt=0;
        }
        public void DisplayChanged()
        {
            displayVersion++;active=pending=pendingSnapshot=false;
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
            captureThread.Worker.BeginInvoke(new Action(delegate {ReleaseTravelSampler();if(sampler!=null)sampler.Suspend();}));
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            tile=spare=previousTravel=null;lens=null;
            captureThread.Release(delegate {
                ReleaseTravelSampler();
                if(sampler!=null){sampler.Dispose();sampler=null;}
            });
        }
    }
}
