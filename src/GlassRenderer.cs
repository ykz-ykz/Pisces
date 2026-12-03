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
        bool freshTile;
        LiquidLens lens;
        public GlassRenderer(bool animate,Action ready,Action<Rectangle,int,int,LiquidLens,bool> present)
        {
            this.animate=animate;this.ready=ready;this.present=present;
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
            if(workerDrawing || tile==null || tileBounds.IsEmpty)return;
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
            long lensStart=GlassStats.Now;
            bool changed=lens.Update(source,crop,sourceBounds.Size,geometry || (freshTile && !identicalInput));
            GlassStats.Lens(lensStart);
            freshTile=false;lastCrop=b;lensWidth=w;lensHeight=h;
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
            bool fast=GlassCaptureThread.Fast;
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
            // The worker owns the lens until it posts this frame back. Pointer and
            // layout events continue to update the latest viewport without waiting.
            var size=latestSize;
            var prepared=lens;
            bool prepare=!tracking && !resizing && capture.Contains(viewport);
            bool sameGeometry=lastCrop==viewport && lensWidth==size.Width && lensHeight==size.Height;
            workerDrawing=prepare;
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
                bool updated=false;
                if(captured && prepare)
                {
                    if(prepared==null)prepared=new LiquidLens(size.Width,size.Height,animate,null);
                    else prepared.Resize(size.Width,size.Height);
                    var crop=new Rectangle(viewport.X-capture.X,viewport.Y-capture.Y,viewport.Width,viewport.Height);
                    updated=prepared.Update(target,crop,capture.Size,!sameGeometry || !identical);
                }
                ui.BeginInvoke(DispatcherPriority.Render,new Action(delegate {
                    if(disposed)return;
                    workerDrawing=false;
                    if(active && version==displayVersion)
                    {
                        if(captured)
                        {
                            bool fits=prepare && latestBounds==viewport && latestSize==size;
                            if(prepare)
                            {
                                lens=prepared;lastCrop=fits ? viewport : Rectangle.Empty;
                                lensWidth=fits ? size.Width : 0;lensHeight=fits ? size.Height : 0;
                            }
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
                                if(!fits && !tracking)DrawCrop(unchanged);
                            }
                            if(fits)
                            {
                                freshTile=false;
                                present(viewport,size.Width,size.Height,lens,updated || !sameGeometry);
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
                    if(pending){pending=false;Schedule();}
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
        public void DisplayChanged()
        {
            Interlocked.Increment(ref displayVersion);active=pending=false;
            unchangedCaptures=misses=0;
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
