using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Drawing = System.Drawing;

namespace Pisces
{
    // Windows routes input to every nonzero-alpha pixel of a layered HWND, even a faint
    // shadow. The original WPF tree handles input; a mouse-transparent owned HWND paints
    // that same live scene, including its overflow. Only the rounded face has input pixels.
    internal sealed class BubbleInputHost : Decorator, IDisposable
    {
        static readonly Brush hitInk = new SolidColorBrush(Color.FromArgb(1,0,0,0));
        readonly RectangleGeometry face = new RectangleGeometry();
        readonly DrawingVisual painting = new DrawingVisual();
        readonly VisualBrush brush;
        HwndSource owner, display;
        IntPtr displayHandle;
        Drawing.Rectangle lastBounds;
        Rect lastViewport,paintCrop=Rect.Empty;
        bool shown, syncQueued, movingPair, acceptsInput, wasResizing;

        static BubbleInputHost() { hitInk.Freeze(); }

        [StructLayout(LayoutKind.Sequential)]
        struct ClientRect { public int left, top, right, bottom; }
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out ClientRect rect);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr hwnd, ref Drawing.Point point);
        [DllImport("user32.dll")] static extern IntPtr BeginDeferWindowPos(int count);
        [DllImport("user32.dll")] static extern IntPtr DeferWindowPos(IntPtr batch,IntPtr window,IntPtr insertAfter,
            int x,int y,int width,int height,uint flags);
        [DllImport("user32.dll")] static extern bool EndDeferWindowPos(IntPtr batch);
        [StructLayout(LayoutKind.Sequential)]
        struct Margins { public int left, right, top, bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct StyleChange { public uint before, after; }
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd,ref Margins margins);
        [DllImport("dwmapi.dll")] static extern int DwmIsCompositionEnabled(out bool enabled);
        [DllImport("user32.dll",EntryPoint="GetWindowLongW")] static extern int GetWindowLong(IntPtr hwnd,int index);
        [DllImport("user32.dll",EntryPoint="SetWindowLongW")] static extern int SetWindowLong(IntPtr hwnd,int index,int value);
        [DllImport("user32.dll",SetLastError=true)] static extern bool SetLayeredWindowAttributes(IntPtr hwnd,uint key,byte alpha,uint flags);
        delegate IntPtr SubclassProc(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,UIntPtr id,UIntPtr data);
        [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd,SubclassProc proc,UIntPtr id,UIntPtr data);
        [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd,SubclassProc proc,UIntPtr id);
        [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int left,int top,int right,int bottom,int width,int height);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int left,int top,int right,int bottom);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr handle);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd,IntPtr region,bool redraw);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
        const int ExStyle=-20,Layered=0x80000,ClickThrough=0x20;
        // Keeps the composed window's extended style after WPF tries to normalise it.
        sealed class StyleGuard
        {
            internal int Bits;
            internal SubclassProc Proc;
            internal IntPtr Run(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,UIntPtr id,UIntPtr data)
            {
                var result=DefSubclassProc(hwnd,msg,wParam,lParam);
                if(msg==0x007C && wParam.ToInt64()==ExStyle) // WM_STYLECHANGING
                {
                    var change=(StyleChange)Marshal.PtrToStructure(lParam,typeof(StyleChange));
                    change.after|=(uint)Bits;
                    Marshal.StructureToPtr(change,lParam,false);
                }
                else if(msg==0x0082)RemoveWindowSubclass(hwnd,Proc,UIntPtr.Zero); // WM_NCDESTROY
                return result;
            }
        }
        StyleGuard displayGuard,ownerGuard;
        // True when the visible glass is a DWM-composed surface instead of an
        // UpdateLayeredWindow bitmap that WPF reads back from the GPU every frame.
        internal bool Composed { get; private set; }
        // True when the input window is composed too. Its clickable area is then a
        // window region that follows the rounded glass face.
        bool shapedOwner;
        Drawing.Rectangle ownerShape=new Drawing.Rectangle(-1,-1,0,0);
        int ownerRadius=-1;
        // Decided before the owner window exists: a WPF window cannot drop
        // AllowsTransparency after its HWND is created.
        internal static bool CanCompose
        {
            get
            {
                bool enabled;
                try { return GlassQuality.ComposedWindow && GlassQuality.RenderTier>0 && DwmIsCompositionEnabled(out enabled)==0 && enabled; }
                catch(DllNotFoundException){return false;}
            }
        }

        public BubbleInputHost(UIElement body)
        {
            var scene=new Decorator { Child=body };
            Child=new Decorator { Child=scene, Opacity=0 };
            brush=new VisualBrush(scene) { AutoLayoutContent=false, ViewboxUnits=BrushMappingMode.Absolute };
            IsVisibleChanged+=delegate { SyncWindow(); };
        }

        public void SetFace(Rect bounds,Rect destination)
        {
            double radius=LiquidLens.Radius(bounds.Width,bounds.Height);
            if(face.Rect!=bounds)face.Rect=bounds;
            if(face.RadiusX!=radius)face.RadiusX=face.RadiusY=radius;
            // Reserve just the swept glass and its shadow once, including a reversal.
            var crop=bounds;
            bool resizing=bounds!=destination;
            if(resizing)crop.Union(destination);
            crop.Inflate(24,24);
            if(resizing && wasResizing && !paintCrop.IsEmpty)crop.Union(paintCrop);
            wasResizing=resizing;
            if(paintCrop!=crop){paintCrop=crop;QueueSync();}
            ShapeOwner();
        }
        // A composed input window has no per-pixel hit testing. Its region is the glass
        // face alone, so clicks on the shadow and margins reach the windows below.
        void ShapeOwner()
        {
            if(!shapedOwner || owner==null || owner.IsDisposed || owner.CompositionTarget==null)return;
            var device=owner.CompositionTarget.TransformToDevice;
            var r=face.Rect;
            var shape=acceptsInput && !r.IsEmpty ? Drawing.Rectangle.FromLTRB((int)Math.Floor(r.Left*device.M11),(int)Math.Floor(r.Top*device.M22),
                (int)Math.Ceiling(r.Right*device.M11),(int)Math.Ceiling(r.Bottom*device.M22)) : Drawing.Rectangle.Empty;
            int radius=shape.IsEmpty ? 0 : (int)Math.Round(face.RadiusX*device.M11);
            if(shape==ownerShape && radius==ownerRadius)return;
            ownerShape=shape;ownerRadius=radius;
            IntPtr region=shape.IsEmpty ? CreateRectRgn(0,0,0,0) :
                CreateRoundRectRgn(shape.Left,shape.Top,shape.Right+1,shape.Bottom+1,2*radius,2*radius);
            if(region!=IntPtr.Zero && SetWindowRgn(owner.Handle,region,false)==0)DeleteObject(region);
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            if(acceptsInput)dc.DrawGeometry(hitInk,null,face);
        }

        public void AcceptInput(bool enabled)
        {
            if(acceptsInput==enabled)return;
            acceptsInput=enabled;
            InvalidateVisual();
            ShapeOwner();
        }
        public bool ContainsFace(Point point) { return face.FillContains(point); }

        public void SetAppearanceScale(ScaleTransform scale,Point bodyOrigin)
        {
            if(scale==null){face.Transform=Transform.Identity;return;}
            // The face lives in host coordinates; the displayed scene and its WPF
            // controls scale around a point in the body's local coordinates.
            var transform=new TransformGroup();
            transform.Children.Add(new TranslateTransform(-bodyOrigin.X,-bodyOrigin.Y));
            transform.Children.Add(scale);
            transform.Children.Add(new TranslateTransform(bodyOrigin.X,bodyOrigin.Y));
            face.Transform=transform;
        }

        public void Attach(HwndSource source)
        {
            owner=source;
            if(!owner.CompositionTarget.UsesPerPixelOpacity)
            {
                // The owner was created without AllowsTransparency. Compose it like the
                // display window, but keep it clickable inside its region.
                ownerGuard=Compose(owner,false);
                shapedOwner=true;
                GlassQuality.InputWindow=ownerGuard!=null ? "composed" : "opaque";
                ShapeOwner();
            }
            else GlassQuality.InputWindow="layered";
            display=GlassQuality.ComposedWindow ? CreateComposed() : null;
            Composed=display!=null;
            if(display==null){display=CreateLayered();GlassQuality.Display="layered";}
            display.RootVisual=painting;
            displayHandle=display.Handle;
            BackdropSampler.RegisterPopup(displayHandle);
            owner.AddHook(OwnerMessage);
            owner.DpiChanged+=DpiChanged;
            display.DpiChanged+=DpiChanged;
            SyncWindow();
        }

        HwndSource CreateLayered()
        {
            var settings=new HwndSourceParameters("Pisces glass") {
                ParentWindow=owner.Handle, WindowStyle=unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle=0x08000000|0x80|ClickThrough, // NOACTIVATE | TOOLWINDOW | TRANSPARENT
                UsesPerPixelOpacity=true, Width=1, Height=1
            };
            var layered=new HwndSource(settings);
            layered.CompositionTarget.BackgroundColor=Colors.Transparent;
            return layered;
        }
        // A system-redirected layered window keeps hardware rendering. DWM composes its
        // alpha from the extended frame, so moves and new frames never read pixels back.
        // WS_EX_TRANSPARENT on a layered window lets clicks reach whatever lies below.
        HwndSource CreateComposed()
        {
            HwndSource composed=null;
            try
            {
                if(GlassQuality.RenderTier==0 || !CanCompose)return null;
                var settings=new HwndSourceParameters("Pisces glass") {
                    ParentWindow=owner.Handle, WindowStyle=unchecked((int)0x80000000),
                    ExtendedWindowStyle=0x08000000|0x80|ClickThrough, UsesPerPixelOpacity=false, Width=1, Height=1
                };
                composed=new HwndSource(settings);
                displayGuard=Compose(composed,true);
                if(displayGuard==null){composed.Dispose();return null;}
                GlassQuality.Display="composed";
                return composed;
            }
            catch(Exception ex)
            {
                if(ex is OutOfMemoryException)throw;
                GlassStats.Note("display: composed window unavailable ("+ex.GetType().Name+": "+ex.Message+")");
                if(composed!=null)composed.Dispose();
                return null;
            }
        }
        static StyleGuard Compose(HwndSource source,bool clickThrough)
        {
            IntPtr hwnd=source.Handle;
            int bits=Layered|(clickThrough ? ClickThrough : 0);
            try
            {
                // WPF strips WS_EX_LAYERED from a window that has no per-pixel opacity. A
                // native subclass sees the style change after WPF and restores the bits.
                var guard=new StyleGuard{Bits=bits};
                guard.Proc=guard.Run;
                if(!SetWindowSubclass(hwnd,guard.Proc,UIntPtr.Zero,UIntPtr.Zero))throw new InvalidOperationException("subclass");
                source.CompositionTarget.BackgroundColor=Colors.Transparent;
                var whole=new Margins {left=-1,right=-1,top=-1,bottom=-1};
                int hr=DwmExtendFrameIntoClientArea(hwnd,ref whole);
                if(hr<0)throw new InvalidOperationException("extend frame 0x"+hr.ToString("X8"));
                int square=1; // DWMWCP_DONOTROUND: Windows 11 must not clip the glass corners.
                DwmSetWindowAttribute(hwnd,33,ref square,4);
                int before=GetWindowLong(hwnd,ExStyle);
                SetWindowLong(hwnd,ExStyle,before|bits);
                int after=GetWindowLong(hwnd,ExStyle);
                if((after&bits)!=bits)throw new InvalidOperationException("style 0x"+before.ToString("X8")+" -> 0x"+after.ToString("X8"));
                if(!SetLayeredWindowAttributes(hwnd,0,255,2)) // LWA_ALPHA
                    throw new InvalidOperationException("alpha error "+Marshal.GetLastWin32Error());
                return guard;
            }
            catch(Exception ex)
            {
                if(ex is OutOfMemoryException)throw;
                GlassStats.Note((clickThrough ? "display" : "input")+": compose failed ("+ex.GetType().Name+": "+ex.Message+")");
                return null;
            }
        }

        IntPtr OwnerMessage(IntPtr hwnd,int msg,IntPtr wParam,IntPtr lParam,ref bool handled)
        {
            if(msg==0x0047 && !movingPair)SyncWindow(); // WM_WINDOWPOSCHANGED
            return IntPtr.Zero;
        }

        // Move the mouse target and its visible glass in one desktop transaction. Moving
        // the second HWND from inside the first HWND's position message incurs two commits.
        public void MoveTo(Drawing.Point position)
        {
            // Defer background erasure on a position-only transaction. Windows can
            // expose the retained desktop without synchronously repainting its owners.
            const uint flags=0x215 | 0x2000; // NOSIZE | NOZORDER | NOACTIVATE | NOOWNERZORDER | DEFERERASE
            Drawing.Point origin=new Drawing.Point();
            if(display!=null && shown && !syncQueued && ClientToScreen(owner.Handle,ref origin))
            {
                int dx=position.X-origin.X,dy=position.Y-origin.Y;
                if(dx==0 && dy==0)return;
                var next=lastBounds;
                next.Offset(dx,dy);
                IntPtr batch=BeginDeferWindowPos(2);
                if(batch!=IntPtr.Zero)batch=DeferWindowPos(batch,owner.Handle,IntPtr.Zero,position.X,position.Y,0,0,flags);
                if(batch!=IntPtr.Zero)batch=DeferWindowPos(batch,displayHandle,IntPtr.Zero,next.X,next.Y,0,0,flags);
                if(batch!=IntPtr.Zero)
                {
                    movingPair=true;
                    try
                    {
                        if(EndDeferWindowPos(batch))
                        {
                            lastBounds=next;
                            BackdropSampler.UpdatePopupMonitor(displayHandle,System.Windows.Forms.Screen.FromRectangle(next).Primary);
                            return;
                        }
                    }
                    finally { movingPair=false; }
                }
            }
            Native.SetWindowPos(owner.Handle,IntPtr.Zero,position.X,position.Y,0,0,flags);
            SyncWindow();
        }

        void DpiChanged(object sender,HwndDpiChangedEventArgs args)
        {
            // Both HWNDs must finish applying their new composition scales first.
            ownerShape=new Drawing.Rectangle(-1,-1,0,0);
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(ShapeOwner));
            QueueSync();
        }
        void QueueSync()
        {
            if(syncQueued || display==null)return;
            syncQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(delegate {
                syncQueued=false;
                SyncWindow();
            }));
        }

        void SyncWindow()
        {
            if(display==null || display.IsDisposed || owner.IsDisposed)return;
            // WM_WINDOWPOSCHANGED can arrive after WPF detaches either render target during shutdown.
            var ownerTarget=owner.CompositionTarget;
            var displayTarget=display.CompositionTarget;
            if(ownerTarget==null || displayTarget==null)return;
            Drawing.Point origin=new Drawing.Point();
            ClientRect client;
            if(!GetClientRect(owner.Handle,out client) || !ClientToScreen(owner.Handle,ref origin))return;
            var pixels=Drawing.Rectangle.Empty;
            var device=ownerTarget.TransformToDevice;
            var from=ownerTarget.TransformFromDevice;
            var to=displayTarget.TransformFromDevice;
            if(!paintCrop.IsEmpty)
                pixels=Drawing.Rectangle.Intersect(new Drawing.Rectangle(0,0,client.right,client.bottom),Drawing.Rectangle.FromLTRB(
                    (int)Math.Floor(paintCrop.Left*device.M11),(int)Math.Floor(paintCrop.Top*device.M22),
                    (int)Math.Ceiling(paintCrop.Right*device.M11),(int)Math.Ceiling(paintCrop.Bottom*device.M22)));
            var bounds=new Drawing.Rectangle(origin.X+pixels.X,origin.Y+pixels.Y,pixels.Width,pixels.Height);
            bool visible=IsVisible && bounds.Width>0 && bounds.Height>0;
            if(Composed && shown && !visible)
            {
                // DWM keeps a composed window's last frame and shows it again on the next
                // show, before WPF draws anything new. Present an empty frame, then hide.
                lastBounds=bounds;shown=false;
                using(painting.RenderOpen()){}
                lastViewport=Rect.Empty;
                EventHandler cleared=null;
                cleared=delegate {
                    CompositionTarget.Rendering-=cleared;
                    Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                        if(!shown && display!=null && !display.IsDisposed)
                            Native.SetWindowPos(displayHandle,IntPtr.Zero,0,0,0,0,0x217u|0x80u);
                    }));
                };
                CompositionTarget.Rendering+=cleared;
                return;
            }
            if(lastBounds!=bounds || shown!=visible)
            {
                lastBounds=bounds;
                shown=visible;
                Native.SetWindowPos(display.Handle,IntPtr.Zero,bounds.X,bounds.Y,bounds.Width,bounds.Height,
                    0x214u | (visible ? 0x40u : 0x80u)); // no activate, z-order or owner reordering
                if(visible)BackdropSampler.UpdatePopupMonitor(displayHandle,System.Windows.Forms.Screen.FromRectangle(bounds).Primary);
            }
            if(!visible || display==null || display.IsDisposed || owner.IsDisposed)return;
            ownerTarget=owner.CompositionTarget;
            displayTarget=display.CompositionTarget;
            if(ownerTarget==null || displayTarget==null)return;
            from=ownerTarget.TransformFromDevice;
            to=displayTarget.TransformFromDevice;
            var viewbox=new Rect(pixels.X*from.M11,pixels.Y*from.M22,bounds.Width*from.M11,bounds.Height*from.M22);
            var viewport=new Rect(0,0,bounds.Width*to.M11,bounds.Height*to.M22);
            if(brush.Viewbox==viewbox && lastViewport==viewport)return;
            brush.Viewbox=viewbox;
            lastViewport=viewport;
            using(var dc=painting.RenderOpen())dc.DrawRectangle(brush,null,viewport);
        }

        public void Dispose()
        {
            if(display==null)return;
            owner.DpiChanged-=DpiChanged;
            display.DpiChanged-=DpiChanged;
            if(!owner.IsDisposed)owner.RemoveHook(OwnerMessage);
            BackdropSampler.UnregisterPopup(displayHandle);
            if(!display.IsDisposed)display.Dispose();
            brush.Visual=null;
            display=null;
        }
    }
}
