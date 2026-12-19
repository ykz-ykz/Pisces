using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace Pisces
{
    // DirectComposition is attached to the input HWND. Its owned click-through
    // HWND still paints the original WPF controls, glint and outside shadow.
    // The worker owns the DXGI back buffer. Only the UI thread edits this tree.
    internal sealed class GlassComposition : IDisposable
    {
        [DllImport("dcomp.dll")] static extern int DCompositionCreateDevice(IntPtr dxgi,ref Guid iid,out IntPtr device);
        static Guid dxgiId=new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        static Guid deviceId=new Guid("c37ea93a-e7aa-450d-b16f-9746cb0407f3");
        [StructLayout(LayoutKind.Sequential)]
        struct Affine {internal float X,SkewY,SkewX,Y,Left,Top;}
        delegate int DeviceFn(IntPtr self,ref Guid iid,out IntPtr value);
        delegate int TargetFn(IntPtr self,IntPtr hwnd,int top,out IntPtr value);
        delegate int CreateFn(IntPtr self,out IntPtr value);
        delegate int SetFn(IntPtr self,IntPtr value);
        delegate int MatrixFn(IntPtr self,ref Affine value);
        delegate int FloatFn(IntPtr self,float value);
        delegate int CommitFn(IntPtr self);
        IntPtr device,target,visual,clip,effect,chain;
        System.Drawing.Size pixels;
        Rect bounds=Rect.Empty;
        double opacity=-1;
        bool dirty;

        static T Slot<T>(IntPtr obj,int index) where T:class
        {
            var method=Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj),index*IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(method,typeof(T));
        }
        static void Check(int hr)
        {
            if(hr==unchecked((int)0x8007000E))throw new COMException("Composition allocation failed",hr);
            if(hr<0)Marshal.ThrowExceptionForHR(hr);
        }
        static void Release(ref IntPtr value){if(value!=IntPtr.Zero){Marshal.Release(value);value=IntPtr.Zero;}}

        internal readonly IntPtr SourceDevice;
        internal GlassComposition(IntPtr hwnd,DesktopDuplication.GlassFrame frame)
        {
            var swapChain=frame.Chain;
            SourceDevice=frame.Device;
            IntPtr dxgi=IntPtr.Zero;
            try{
                Check(Slot<DeviceFn>(swapChain,7)(swapChain,ref dxgiId,out dxgi));
                Check(DCompositionCreateDevice(dxgi,ref deviceId,out device));
                Check(Slot<TargetFn>(device,6)(device,hwnd,0,out target));
                Check(Slot<CreateFn>(device,7)(device,out visual));
                Check(Slot<CreateFn>(device,23)(device,out effect));
                Check(Slot<CreateFn>(device,24)(device,out clip));
                Check(Slot<SetFn>(visual,10)(visual,effect));
                Check(Slot<SetFn>(visual,13)(visual,clip));
                Check(Slot<SetFn>(target,3)(target,visual));
            }catch{Dispose();throw;}
            finally{Release(ref dxgi);}
        }
        internal bool BoundTo(DesktopDuplication.GlassFrame frame)
        {
            return chain==frame.Chain && SourceDevice==frame.Device && pixels==frame.Size;
        }
        internal void Bind(DesktopDuplication.GlassFrame frame)
        {
            if(chain!=frame.Chain){
                Check(Slot<SetFn>(visual,15)(visual,frame.Chain));
                chain=frame.Chain;
                dirty=true;
            }
            if(pixels==frame.Size)return;
            pixels=frame.Size;
            // Overloads appear in reverse declaration order in COM vtables.
            Check(Slot<FloatFn>(clip,8)(clip,pixels.Width));
            Check(Slot<FloatFn>(clip,10)(clip,pixels.Height));
            // Curvature is premultiplied in the shader. Some drivers discard
            // rounded DComp clips on a transformed layered window.
            dirty=true;
        }
        internal void Arrange(Rect rect,Matrix scale,double alpha)
        {
            rect.Transform(scale);
            if(dirty || bounds!=rect){
                var m=new Affine{X=(float)(rect.Width/pixels.Width),Y=(float)(rect.Height/pixels.Height),
                    Left=(float)rect.Left,Top=(float)rect.Top};
                Check(Slot<MatrixFn>(visual,8)(visual,ref m));
                bounds=rect;dirty=true;
            }
            if(opacity!=alpha){
                Check(Slot<FloatFn>(effect,4)(effect,(float)alpha));
                opacity=alpha;dirty=true;
            }
            if(!dirty)return;
            Check(Slot<CommitFn>(device,3)(device));
            dirty=false;
        }
        public void Dispose()
        {
            if(target!=IntPtr.Zero){
                Slot<SetFn>(target,3)(target,IntPtr.Zero);
                Slot<CommitFn>(device,3)(device);
            }
            Release(ref visual);Release(ref effect);Release(ref clip);Release(ref target);Release(ref device);
        }
    }
}
