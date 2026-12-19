using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace Pisces
{
    // All immediate-context operations, including Present, run on the capture STA.
    // One program set per output. A lens owns only its scratch textures and chain.
    internal sealed partial class DesktopDuplication
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Constants
        {
            internal int X,Y,Width,Height,W,H,Columns,Rows;
            internal float Radius;
            internal uint Tone,Rotation,Compare;
            internal int DesktopWidth,DesktopHeight,Unused1,Unused2;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BufferDesc {internal uint Bytes,Usage,BindFlags,CpuAccess,Misc,Stride;}
        [StructLayout(LayoutKind.Sequential)]
        struct ChainDesc
        {
            internal uint W,H,Format,Stereo,SampleCount,SampleQuality,Usage,BufferCount,Scaling,Effect,AlphaMode,Flags;
        }
        static Guid Factory2Id=new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
        delegate int BufferFn(IntPtr device,ref BufferDesc desc,IntPtr initial,out IntPtr buffer);
        delegate int ComputeFn(IntPtr device,byte[] code,UIntPtr length,IntPtr linkage,out IntPtr shader);
        delegate int ViewFn(IntPtr device,IntPtr resource,IntPtr desc,out IntPtr view);
        delegate void SetViewsFn(IntPtr ctx,uint slot,uint count,IntPtr[] views,IntPtr initialCounts);
        delegate void SetBufferFn(IntPtr ctx,uint slot,uint count,ref IntPtr buffer);
        delegate void SetShaderFn(IntPtr ctx,IntPtr shader,IntPtr instances,uint count);
        delegate void UpdateFn(IntPtr ctx,IntPtr dest,uint sub,IntPtr box,ref Constants data,uint row,uint depth);
        delegate void DispatchFn(IntPtr ctx,uint x,uint y,uint z);
        delegate void ClearFn(IntPtr ctx,IntPtr view,int[] values);
        delegate void ClearColorFn(IntPtr ctx,IntPtr view,float[] values);
        delegate int ChainFn(IntPtr factory,IntPtr device,ref ChainDesc desc,IntPtr restrictTo,out IntPtr chain);
        delegate int BackBufferFn(IntPtr chain,uint index,ref Guid iid,out IntPtr texture);
        delegate int PresentFn(IntPtr chain,uint sync,uint flags);

        static void Check(int hr)
        {
            // A driver may run out of *video* memory. Allow the compatibility
            // renderer to take over without swallowing managed OOM failures.
            if(hr==unchecked((int)0x8007000E))throw new COMException("D3D allocation failed",hr);
            if(hr<0)Marshal.ThrowExceptionForHR(hr);
        }
        static IntPtr Texture(Output o,int w,int h,uint format,bool staging)
        {
            var desc=new TextureDesc {Width=(uint)w,Height=(uint)h,Format=format,MipLevels=1,ArraySize=1,
                SampleCount=1,Usage=staging ? StagingUsage : 0u,BindFlags=staging ? 0u : 128u,CpuAccess=staging ? CpuRead : 0u};
            IntPtr t;
            Check(Slot<CreateTextureFn>(o.Device,5)(o.Device,ref desc,IntPtr.Zero,out t));
            return t;
        }
        sealed class Programs : IDisposable
        {
            internal readonly IntPtr[] Shaders=new IntPtr[4];
            internal IntPtr Source,Parameters;
            internal readonly SetViewsFn Views;
            internal readonly SetBufferFn Input,Uniform;
            internal readonly SetShaderFn Kernel;
            internal readonly DispatchFn Dispatch;
            internal readonly ClearFn Clear;
            internal readonly ClearColorFn ClearColor;
            internal readonly CopyRegionFn CopyRegion;
            internal readonly UpdateFn Update;
            internal readonly CopyResourceFn Copy;
            internal readonly MapFn Map;
            internal readonly UnmapFn Unmap;
            internal Programs(Output o)
            {
                var ctx=o.Context;
                Input=Slot<SetBufferFn>(ctx,67);Views=Slot<SetViewsFn>(ctx,68);
                Kernel=Slot<SetShaderFn>(ctx,69);Uniform=Slot<SetBufferFn>(ctx,71);
                Dispatch=Slot<DispatchFn>(ctx,41);Clear=Slot<ClearFn>(ctx,51);
                ClearColor=Slot<ClearColorFn>(ctx,52);CopyRegion=Slot<CopyRegionFn>(ctx,46);
                Update=Slot<UpdateFn>(ctx,48);Copy=Slot<CopyResourceFn>(ctx,47);
                Map=Slot<MapFn>(ctx,14);Unmap=Slot<UnmapFn>(ctx,15);
                try{
                    var desc=new BufferDesc{Bytes=(uint)Marshal.SizeOf(typeof(Constants)),BindFlags=4};
                    Check(Slot<BufferFn>(o.Device,3)(o.Device,ref desc,IntPtr.Zero,out Parameters));
                    var create=Slot<ComputeFn>(o.Device,18);
                    using(var reader=new BinaryReader(typeof(Programs).Assembly.GetManifestResourceStream("Pisces.Glass.bin")))
                    for(int i=0;i<Shaders.Length;i++){
                        byte[] code=reader.ReadBytes(reader.ReadInt32());
                        Check(create(o.Device,code,(UIntPtr)code.Length,IntPtr.Zero,out Shaders[i]));
                    }
                }catch{Dispose();throw;}
            }
            public void Dispose()
            {
                for(int i=0;i<Shaders.Length;i++)Release(ref Shaders[i]);
                Release(ref Parameters);Release(ref Source);
            }
        }

        internal struct GlassFrame
        {
            internal IntPtr Chain,Device;
            internal double Tone;
            internal bool Dark,Changed;
            internal Size Size;
            internal Rectangle Bounds;
        }

        internal sealed class GpuLens : IDisposable
        {
            const uint R32UInt=42,Rgba=28;
            const int StillDrawing=unchecked((int)0x887A000A);
            static readonly int[] zeros=new int[4];
            static readonly float[] transparent=new float[4];
            static readonly IntPtr[] unbound=new IntPtr[6];
            readonly IntPtr[] textures=new IntPtr[6],views=new IntPtr[6];
            readonly int[] counts=new int[17];
            readonly bool animate;
            IntPtr chain,backBuffer,statistics;
            PresentFn present;
            int capacityW,capacityH,clearBuffers;
            Output output;
            long revision,toneStart;
            double startTone;
            GlassFrame last;
            bool pending;
            internal GpuLens(bool animate){this.animate=animate;}

            void Allocate(Output o,Size size)
            {
                if(o==output && chain!=IntPtr.Zero && size.Width<capacityW && size.Height<capacityH)return;
                Dispose();
                output=o;
                // Reserve the swept face for expansion. Never re-create a swap chain
                // for each intermediate shape in a dictionary animation.
                capacityW=Math.Max(448,(size.Width+64)&~63);
                capacityH=Math.Max(448,(size.Height+128)&~127);
                int columns=(capacityW+5)/6,rows=(capacityH+5)/6;
                var view=Slot<ViewFn>(o.Device,8);
                for(int i=0;i<6;i++){
                    bool full=i==0 || i==5;
                    textures[i]=Texture(o,full?capacityW:i==4?17:columns,full?capacityH:i==4?1:rows,i==5?Rgba:R32UInt,false);
                    Check(view(o.Device,textures[i],IntPtr.Zero,out views[i]));
                }
                statistics=Texture(o,17,1,R32UInt,true);
                IntPtr factory;
                Check(CreateDXGIFactory1(ref Factory2Id,out factory));
                try{
                    var desc=new ChainDesc{W=(uint)capacityW,H=(uint)capacityH,Format=Rgba,SampleCount=1,Usage=32,
                        BufferCount=2,Effect=3,AlphaMode=1};
                    Check(Slot<ChainFn>(factory,24)(factory,o.Device,ref desc,IntPtr.Zero,out chain));
                    Check(Slot<BackBufferFn>(chain,9)(chain,0,ref TextureId,out backBuffer));
                    present=Slot<PresentFn>(chain,8);
                }finally{Release(ref factory);}
            }
            void Run(int index,int x,int y)
            {
                var p=output.Shaders;
                p.Kernel(output.Context,p.Shaders[index],IntPtr.Zero,0);
                p.Dispatch(output.Context,(uint)x,(uint)y,1);
            }
            // Only 17 counters (68 bytes) travel to the CPU: luminance for the
            // WPF text palette and a change bit. No desktop or lens pixels do.
            bool Sample(ref Constants k,ref GlassFrame frame)
            {
                var p=output.Shaders;
                var ctx=output.Context;
                p.Update(ctx,p.Parameters,0,IntPtr.Zero,ref k,0,0);
                p.Clear(ctx,views[4],zeros);
                Run(0,k.Columns,k.Rows);
                p.Copy(ctx,statistics,textures[4]);
                Mapped data;
                Check(p.Map(ctx,statistics,0,1,0,out data));
                try{Marshal.Copy(data.Data,counts,0,counts.Length);}
                finally{p.Unmap(ctx,statistics,0);}
                if(counts[16]==0)return false;
                long sum=0;
                for(int i=0;i<16;i++)sum+=unchecked((uint)counts[i]);
                double mean=sum/(k.W*k.H*256.0);
                bool first=last.Chain==IntPtr.Zero;
                bool dark=mean<(first?128:frame.Dark?143:113);
                if(first)frame.Tone=dark?1:0;
                if(first || dark!=frame.Dark){
                    startTone=frame.Tone;toneStart=Stopwatch.GetTimestamp();frame.Dark=dark;
                }
                int x=(k.Columns+7)/8,y=(k.Rows+7)/8;
                Run(1,x,y);Run(2,x,y);
                return true;
            }
            internal GlassFrame Draw(DesktopDuplication capture,Rectangle bounds,Size size,uint waitMs)
            {
                if(size.Width<8 || size.Height<8 || size.Width>1024 || size.Height>2048 ||
                    ((size.Width+95)/96)*6L*size.Height*255*256>uint.MaxValue ||
                    bounds.Width>8192 || bounds.Height>8192)return default(GlassFrame);
                long begin=GlassStats.Now;
                if(capture.CoolingDown)return default(GlassFrame);
                var o=capture.Find(bounds);
                if(o==null || o.Level<0xb000 || (o.Duplication==IntPtr.Zero && !capture.Duplicate(o)) ||
                    !capture.Pump(o,waitMs) || !o.HasFrame)return default(GlassFrame);
                capture.failures=capture.tempMisses=0;capture.retryAt=0;
                GlassStats.Capture(begin);
                return RenderFrame(o,bounds,size);
            }
            GlassFrame RenderFrame(Output o,Rectangle bounds,Size size)
            {
                if(o.Shaders==null)o.Shaders=new Programs(o);
                if(o.Shaders.Source==IntPtr.Zero)
                    Check(Slot<ViewFn>(o.Device,7)(o.Device,o.Frame,IntPtr.Zero,out o.Shaders.Source));
                Allocate(o,size);
                bool geometry=last.Size!=size || last.Bounds!=bounds;
                bool sample=geometry || pending || (revision!=o.Revision && (revision+1!=o.Revision || bounds.IntersectsWith(o.Damage)));
                revision=o.Revision;
                var frame=last;
                frame.Changed=false;
                if(!sample && !pending && frame.Tone==(frame.Dark ? 1 : 0))return frame;
                var k=new Constants{X=bounds.X-o.Bounds.X,Y=bounds.Y-o.Bounds.Y,Width=bounds.Width,Height=bounds.Height,
                    W=size.Width,H=size.Height,Columns=(size.Width+5)/6,Rows=(size.Height+5)/6,
                    Radius=(float)LiquidLens.Radius(size.Width,size.Height),Rotation=o.Rotation,
                    DesktopWidth=o.Bounds.Width,DesktopHeight=o.Bounds.Height,Compare=geometry || pending?0u:1u};
                var ctx=o.Context;
                var programs=o.Shaders;
                programs.Input(ctx,0,1,ref programs.Source);
                programs.Uniform(ctx,0,1,ref programs.Parameters);
                programs.Views(ctx,0,6,views,IntPtr.Zero);
                try{
                    bool changed=sample && Sample(ref k,ref frame);
                    double target=frame.Dark?1:0;
                    if(!changed && !pending && frame.Tone==target)return frame;
                    double t=Math.Min(1,(Stopwatch.GetTimestamp()-toneStart)/(.24*Stopwatch.Frequency));
                    frame.Tone=animate && t<1 ? startTone+(target-startTone)*t*t*(3-2*t) : target;
                    k.Tone=(uint)Math.Round(frame.Tone*256);
                    programs.Update(ctx,programs.Parameters,0,IntPtr.Zero,ref k,0,0);
                    // Recycled flip buffers can contain a larger dictionary. Clear
                    // those pixels before a shrink, even if WPF's clip arrives late.
                    if(last.Size!=size || pending){
                        programs.ClearColor(ctx,views[5],transparent);
                        clearBuffers=2;
                    }
                    Run(3,(k.W+8)/8,(k.H+8)/8);
                }
                finally{
                    programs.Views(ctx,0,6,unbound,IntPtr.Zero);
                    IntPtr none=IntPtr.Zero;
                    programs.Input(ctx,0,1,ref none);
                }
                if(clearBuffers>0)programs.Copy(ctx,backBuffer,textures[5]);
                else{
                    // Stable geometry needs only the visible crop plus a one-texel
                    // filtering gutter. The rest of the allocation stays transparent.
                    var region=new Box{Right=(uint)k.W+1,Bottom=(uint)k.H+1,Back=1};
                    programs.CopyRegion(ctx,backBuffer,0,0,0,0,textures[5],0,ref region);
                }
                int result=present(chain,0,8); // DXGI_PRESENT_DO_NOT_WAIT
                if(result==StillDrawing && last.Chain!=IntPtr.Zero){
                    pending=true;
                    var held=last;held.Changed=false;return held;
                }
                Check(result);
                pending=false;
                if(clearBuffers>0)clearBuffers--;
                frame.Chain=chain;frame.Device=output.Device;
                frame.Bounds=bounds;frame.Size=size;frame.Changed=true;
                return last=frame;
            }
            public void Dispose()
            {
                for(int i=0;i<views.Length;i++){Release(ref views[i]);Release(ref textures[i]);}
                Release(ref statistics);Release(ref backBuffer);Release(ref chain);
                output=null;last=default(GlassFrame);revision=0;pending=false;
            }
        }
    }
}
