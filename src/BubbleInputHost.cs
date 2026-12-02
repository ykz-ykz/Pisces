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
            var settings=new HwndSourceParameters("Pisces glass") {
                ParentWindow=owner.Handle, WindowStyle=unchecked((int)0x80000000), // WS_POPUP
                ExtendedWindowStyle=0x08000000|0x80|0x20, // NOACTIVATE | TOOLWINDOW | TRANSPARENT
                UsesPerPixelOpacity=true, Width=1, Height=1
            };
            display=new HwndSource(settings);
            display.CompositionTarget.BackgroundColor=Colors.Transparent;
            display.RootVisual=painting;
            displayHandle=display.Handle;
            BackdropSampler.RegisterPopup(displayHandle);
            owner.AddHook(OwnerMessage);
            owner.DpiChanged+=DpiChanged;
            display.DpiChanged+=DpiChanged;
            SyncWindow();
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
                    try { if(EndDeferWindowPos(batch)){lastBounds=next;return;} }
                    finally { movingPair=false; }
                }
            }
            Native.SetWindowPos(owner.Handle,IntPtr.Zero,position.X,position.Y,0,0,flags);
            SyncWindow();
        }

        void DpiChanged(object sender,HwndDpiChangedEventArgs args)
        {
            // Both HWNDs must finish applying their new composition scales first.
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
            if(lastBounds!=bounds || shown!=visible)
            {
                lastBounds=bounds;
                shown=visible;
                Native.SetWindowPos(display.Handle,IntPtr.Zero,bounds.X,bounds.Y,bounds.Width,bounds.Height,
                    0x214u | (visible ? 0x40u : 0x80u)); // no activate, z-order or owner reordering
            }
            if(!visible || display==null || display.IsDisposed || owner.IsDisposed)return;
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
