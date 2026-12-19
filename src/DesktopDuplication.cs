using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;

namespace Pisces
{
    // Reads the composed desktop through DXGI Desktop Duplication. Pisces marks its own
    // windows as excluded from duplication only, so the glass never sees itself while
    // ordinary screenshots still show the bubbles. The GPU retains the latest
    // desktop. Only the compatibility renderer reads a crop back into CPU memory.
    internal sealed partial class DesktopDuplication : IDisposable
    {
        const int WaitTimeout=unchecked((int)0x887A0027),AccessLost=unchecked((int)0x887A0026);
        const uint Bgra=87,StagingUsage=3,CpuRead=0x20000;

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct OutputDesc
        {
            [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Name;
            public int Left,Top,Right,Bottom,Attached,Rotation;
            public IntPtr Monitor;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct DuplicationDesc { public uint Width,Height,RefreshNumerator,RefreshDenominator,Format,Scanline,Scaling,Rotation;public int InSystemMemory; }
        [StructLayout(LayoutKind.Sequential)]
        struct TextureDesc { public uint Width,Height,MipLevels,ArraySize,Format,SampleCount,SampleQuality,Usage,BindFlags,CpuAccess,Misc; }
        [StructLayout(LayoutKind.Sequential)]
        struct Box { public uint Left,Top,Front,Right,Bottom,Back; }
        [StructLayout(LayoutKind.Sequential)]
        struct Mapped { public IntPtr Data;public uint RowPitch,DepthPitch; }

        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int QueryInterfaceFn(IntPtr self,ref Guid iid,out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int EnumFn(IntPtr self,uint index,out IntPtr result);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int OutputDescFn(IntPtr self,out OutputDesc desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int DuplicateFn(IntPtr self,IntPtr device,out IntPtr duplication);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void DuplicationDescFn(IntPtr self,out DuplicationDesc desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int AcquireFn(IntPtr self,uint timeout,IntPtr info,out IntPtr resource);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReleaseFrameFn(IntPtr self);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int RectsFn(IntPtr self,uint capacity,IntPtr buffer,out uint bytes);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int CreateTextureFn(IntPtr self,ref TextureDesc desc,IntPtr initial,out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void TextureDescFn(IntPtr self,out TextureDesc desc);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyResourceFn(IntPtr self,IntPtr target,IntPtr source);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void CopyRegionFn(IntPtr self,IntPtr target,uint targetSub,uint x,uint y,uint z,IntPtr source,uint sourceSub,ref Box box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int MapFn(IntPtr self,IntPtr resource,uint sub,int type,uint flags,out Mapped mapped);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate void UnmapFn(IntPtr self,IntPtr resource,uint sub);

        [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid,out IntPtr factory);
        [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,int driverType,IntPtr software,uint flags,
            IntPtr levels,uint count,uint sdk,out IntPtr device,out int level,out IntPtr context);

        static Guid FactoryId=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        static Guid Output1Id=new Guid("00cddea8-939b-4b83-a340-a685226666cc");
        static Guid TextureId=new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        static T Slot<T>(IntPtr com,int index) where T:class
        {
            IntPtr table=Marshal.ReadIntPtr(com);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(table,index*IntPtr.Size),typeof(T));
        }
        static void Release(ref IntPtr com)
        {
            if(com!=IntPtr.Zero){Marshal.Release(com);com=IntPtr.Zero;}
        }

        sealed class Output
        {
            internal Rectangle Bounds;
            internal IntPtr Device,Context,NativeOutput,Duplication,Frame,Staging,Info;
            internal int StagingWidth,StagingHeight;
            internal bool HasFrame;
            internal uint Rotation;
            internal int Level;
            internal long Revision;
            internal Rectangle Damage;
            internal Programs Shaders;
        }
        readonly List<Output> outputs=new List<Output>();
        internal string DisplayName;
        internal long LastUse;
        int failures,tempMisses;
        long retryAt;
        // Failure and retry are scoped to this output.
        internal bool Broken {get{return failures>=4;}}
        internal string Problem {get;private set;}

        void Backoff(string problem)
        {
            Problem=problem;
            tempMisses=Math.Min(5,tempMisses+1);
            int seconds=Math.Min(15,1<<(tempMisses-1));
            retryAt=System.Diagnostics.Stopwatch.GetTimestamp()+System.Diagnostics.Stopwatch.Frequency*seconds;
        }
        bool CoolingDown {get{return Broken || (retryAt!=0 && System.Diagnostics.Stopwatch.GetTimestamp()<retryAt);}}
        internal void Prepare(Rectangle bounds)
        {
            if(CoolingDown)return;
            // Overlap driver initialization with WPF layout. No desktop capture
            // occurs until both HWNDs are registered and their geometry is known.
            var output=Find(bounds);
            if(output!=null && output.Level>=0xb000 && output.Shaders==null)
                output.Shaders=new Programs(output);
        }
        internal bool TryRead(Rectangle bounds,int[] target)
        {
            if(CoolingDown || bounds.Width<1 || bounds.Height<1)return false;
            try
            {
                var output=Find(bounds);
                if(output==null)return false;
                if(output.Duplication==IntPtr.Zero && !Duplicate(output))return false;
                if(!Pump(output))return false;
                if(!Copy(output,bounds,target))return false;
                failures=0;tempMisses=0;retryAt=0;
                return true;
            }
            catch(Exception ex)
            {
                if(ex is OutOfMemoryException)throw;
                Fail(ex.GetType().Name+": "+ex.Message);
                Dispose();
                return false;
            }
        }
        void Fail(string problem)
        {
            failures++;
            Problem=problem;
        }
        Output Find(Rectangle bounds)
        {
            foreach(var known in outputs)
                if(known.Bounds.Contains(bounds))return known;
            foreach(var known in outputs)
                if(known.Bounds.IntersectsWith(bounds))return null; // Spans displays: let the fallback read it.
            return Open(bounds);
        }
        // Creates a device on the adapter that drives the display under the glass.
        // Hybrid laptops would otherwise get the discrete adapter, which cannot duplicate.
        Output Open(Rectangle bounds)
        {
            IntPtr factory=IntPtr.Zero;
            int hr=CreateDXGIFactory1(ref FactoryId,out factory);
            if(hr<0){Fail("factory 0x"+hr.ToString("X8"));return null;}
            try
            {
                for(uint a=0;;a++)
                {
                    IntPtr adapter;
                    if(Slot<EnumFn>(factory,12)(factory,a,out adapter)<0)break; // EnumAdapters1
                    try
                    {
                        for(uint o=0;;o++)
                        {
                            IntPtr output;
                            if(Slot<EnumFn>(adapter,7)(adapter,o,out output)<0)break; // EnumOutputs
                            try
                            {
                                OutputDesc desc;
                                if(Slot<OutputDescFn>(output,7)(output,out desc)<0 || desc.Attached==0)continue;
                                var area=Rectangle.FromLTRB(desc.Left,desc.Top,desc.Right,desc.Bottom);
                                if(!area.Contains(bounds) || (DisplayName!=null &&
                                    !String.Equals(DisplayName,desc.Name,StringComparison.OrdinalIgnoreCase)))continue;
                                var created=new Output{Bounds=area};
                                // Retain this exact IDXGIOutput1 together with its adapter's
                                // device. Cloned displays can share identical desktop bounds.
                                hr=Slot<QueryInterfaceFn>(output,0)(output,ref Output1Id,out created.NativeOutput);
                                if(hr<0){Fail("output1 0x"+hr.ToString("X8"));continue;}
                                hr=D3D11CreateDevice(adapter,0,IntPtr.Zero,0x20,IntPtr.Zero,0,7,out created.Device,out created.Level,out created.Context);
                                if(hr<0){Release(ref created.NativeOutput);Fail("device 0x"+hr.ToString("X8"));continue;}
                                created.Info=Marshal.AllocHGlobal(64+DamageBytes);
                                outputs.Add(created);
                                return created;
                            }
                            finally{Release(ref output);}
                        }
                    }
                    finally{Release(ref adapter);}
                }
            }
            finally{Release(ref factory);}
            Problem="no display contains "+bounds; // Off-screen or spanning: not a device failure.
            return null;
        }
        bool Duplicate(Output output)
        {
            int hr=Slot<DuplicateFn>(output.NativeOutput,22)(output.NativeOutput,output.Device,out output.Duplication);
            if(hr<0)
            {
                output.Duplication=IntPtr.Zero;
                // Secure desktop, disconnected session or too many duplicating apps.
                bool temporary=hr==unchecked((int)0x80070005) || hr==unchecked((int)0x887A0022) || hr==unchecked((int)0x887A0028);
                if(temporary)Backoff("duplicate busy 0x"+hr.ToString("X8"));
                else Fail("duplicate 0x"+hr.ToString("X8"));
                return false;
            }
            DuplicationDesc dd;
            Slot<DuplicationDescFn>(output.Duplication,7)(output.Duplication,out dd);
            if(output.Rotation!=dd.Rotation){
                if(output.Shaders!=null)Release(ref output.Shaders.Source);
                Release(ref output.Frame);
            }
            output.Rotation=dd.Rotation;
            output.HasFrame=false;
            GlassQuality.Capture="duplication";
            return true;
        }
        // Takes the newest desktop frame, if any, into the retained GPU copy.
        bool Pump(Output output,uint waitMs=0)
        {
            IntPtr resource;
            int hr=Slot<AcquireFn>(output.Duplication,8)(output.Duplication,output.HasFrame ? waitMs : 120u,output.Info,out resource);
            if(hr==WaitTimeout){
                if(output.HasFrame)return true;
                Release(ref output.Duplication);Backoff("no initial frame");return false;
            }
            if(hr==AccessLost){Release(ref output.Duplication);return false;}
            if(hr<0){Fail("acquire 0x"+hr.ToString("X8"));Release(ref output.Duplication);return false;}
            IntPtr texture=IntPtr.Zero;
            try
            {
                // A pointer-only update carries no new desktop image.
                if(Marshal.ReadInt64(output.Info,0)==0 && output.HasFrame)return true;
                hr=Slot<QueryInterfaceFn>(resource,0)(resource,ref TextureId,out texture);
                if(hr<0){Fail("texture 0x"+hr.ToString("X8"));return false;}
                TextureDesc desc;
                Slot<TextureDescFn>(texture,10)(texture,out desc);
                if(desc.Format!=Bgra){Fail("format "+desc.Format);failures=99;return false;}
                bool vertical=output.Rotation==2 || output.Rotation==4;
                if(desc.Width!=(vertical ? output.Bounds.Height : output.Bounds.Width) ||
                    desc.Height!=(vertical ? output.Bounds.Width : output.Bounds.Height))
                {Fail("output resized");failures=99;return false;}
                if(output.Frame==IntPtr.Zero)
                {
                    var copy=desc;copy.MipLevels=copy.ArraySize=1;copy.SampleCount=1;copy.SampleQuality=0;
                    copy.Usage=0;copy.BindFlags=8;copy.CpuAccess=0;copy.Misc=0;
                    hr=Slot<CreateTextureFn>(output.Device,5)(output.Device,ref copy,IntPtr.Zero,out output.Frame);
                    if(hr<0){Fail("frame 0x"+hr.ToString("X8"));output.Frame=IntPtr.Zero;return false;}
                }
                Retain(output,texture);
                output.Revision++;
                output.HasFrame=true;
                return true;
            }
            finally
            {
                Release(ref texture);
                Release(ref resource);
                Slot<ReleaseFrameFn>(output.Duplication,14)(output.Duplication);
            }
        }
        // DXGI supplies the complete, current image. Copy both move destinations
        // and dirty rectangles FROM that image (no in-place moves or ordering
        // hazards). Only the first frame, rotations and large/unknown lists need
        // a complete desktop copy. All bubbles on this output share the result.
        const int DamageBytes=4096;
        static void Retain(Output output,IntPtr texture)
        {
            var metadata=Marshal.ReadInt32(output.Info,40);
            if(output.HasFrame && output.Rotation<=1 && metadata>0 && metadata<=DamageBytes)
            {
                IntPtr buffer=IntPtr.Add(output.Info,64);
                Rectangle damage=Rectangle.Empty;
                var copy=Slot<CopyRegionFn>(output.Context,46);
                for(int kind=10;kind>=9;kind--)
                {
                    uint bytes;
                    int stride=kind==10 ? 24 : 16;
                    if(Slot<RectsFn>(output.Duplication,kind)(output.Duplication,DamageBytes,buffer,out bytes)<0 ||
                        bytes>DamageBytes || bytes%stride!=0 || bytes/stride>64)goto Full;
                    for(int i=stride-16;i<bytes;i+=stride){
                        int x=Marshal.ReadInt32(buffer,i),y=Marshal.ReadInt32(buffer,i+4);
                        int right=Marshal.ReadInt32(buffer,i+8),bottom=Marshal.ReadInt32(buffer,i+12);
                        if(x<0 || y<0 || right<=x || bottom<=y || right>output.Bounds.Width || bottom>output.Bounds.Height)goto Full;
                        var box=new Box{Left=(uint)x,Top=(uint)y,Right=(uint)right,Bottom=(uint)bottom,Back=1};
                        copy(output.Context,output.Frame,0,box.Left,box.Top,0,texture,0,ref box);
                        var region=Rectangle.FromLTRB(x,y,right,bottom);
                        region.Offset(output.Bounds.Location);
                        damage=damage.IsEmpty ? region : Rectangle.Union(damage,region);
                    }
                }
                if(!damage.IsEmpty){output.Damage=damage;return;}
            }
        Full:
            Slot<CopyResourceFn>(output.Context,47)(output.Context,output.Frame,texture);
            output.Damage=output.Bounds;
        }
        static Rectangle TextureRect(Rectangle r,Size screen,uint rotation)
        {
            switch(rotation){
                case 2:return new Rectangle(r.Y,screen.Width-r.Right,r.Height,r.Width);
                case 3:return new Rectangle(screen.Width-r.Right,screen.Height-r.Bottom,r.Width,r.Height);
                case 4:return new Rectangle(screen.Height-r.Bottom,r.X,r.Height,r.Width);
                default:return r;
            }
        }
        int[] rotated;
        static void Unrotate(int[] src,int[] dst,int width,int height,uint rotation)
        {
            for(int y=0,i=0;y<height;y++)
                for(int x=0;x<width;x++,i++)
                    dst[i]=src[rotation==2 ? (width-1-x)*height+y :
                        rotation==4 ? x*height+height-1-y : width*height-1-i];
        }
        bool Copy(Output output,Rectangle bounds,int[] target)
        {
            var local=bounds;
            local.Offset(-output.Bounds.X,-output.Bounds.Y);
            var crop=TextureRect(local,output.Bounds.Size,output.Rotation);
            int w=crop.Width,h=crop.Height;
            if(target.Length<w*h)return false;
            if(output.Staging==IntPtr.Zero || output.StagingWidth<w || output.StagingHeight<h)
            {
                Release(ref output.Staging);
                var desc=new TextureDesc{Width=(uint)((w+63)&~63),Height=(uint)((h+63)&~63),MipLevels=1,ArraySize=1,Format=Bgra,
                    SampleCount=1,Usage=StagingUsage,CpuAccess=CpuRead};
                int hr=Slot<CreateTextureFn>(output.Device,5)(output.Device,ref desc,IntPtr.Zero,out output.Staging);
                if(hr<0){Fail("staging 0x"+hr.ToString("X8"));output.Staging=IntPtr.Zero;return false;}
                output.StagingWidth=(int)desc.Width;output.StagingHeight=(int)desc.Height;
            }
            var box=new Box{Left=(uint)crop.Left,Top=(uint)crop.Top,Right=(uint)crop.Right,Bottom=(uint)crop.Bottom,Back=1};
            if(output.Rotation>1 && (rotated==null || rotated.Length<w*h))rotated=new int[w*h];
            var read=output.Rotation>1 ? rotated : target;
            Slot<CopyRegionFn>(output.Context,46)(output.Context,output.Staging,0,0,0,0,output.Frame,0,ref box);
            Mapped mapped;
            int result=Slot<MapFn>(output.Context,14)(output.Context,output.Staging,0,1,0,out mapped); // D3D11_MAP_READ
            if(result<0){Fail("map 0x"+result.ToString("X8"));return false;}
            try
            {
                for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(mapped.Data,(int)(y*mapped.RowPitch)),read,y*w,w);
            }
            finally{Slot<UnmapFn>(output.Context,15)(output.Context,output.Staging,0);}
            if(output.Rotation>1)Unrotate(read,target,bounds.Width,bounds.Height,output.Rotation);
            return true;
        }
        // Stop duplication and release retained pixels on last close. Keep only
        // the device and programs briefly for successive lookups.
        internal void Park()
        {
            rotated=null;
            foreach(var output in outputs)
            {
                if(output.Shaders!=null)Release(ref output.Shaders.Source);
                Release(ref output.Staging);Release(ref output.Frame);Release(ref output.Duplication);
                output.HasFrame=false;
            }
        }
        public void Dispose()
        {
            Park();
            foreach(var output in outputs)
            {
                if(output.Shaders!=null)output.Shaders.Dispose();
                Release(ref output.Context);Release(ref output.Device);Release(ref output.NativeOutput);
                if(output.Info!=IntPtr.Zero){Marshal.FreeHGlobal(output.Info);output.Info=IntPtr.Zero;}
            }
            outputs.Clear();
        }

        // Window attribute 24 hides a window from Desktop Duplication only.
        [StructLayout(LayoutKind.Sequential)]
        struct CompositionData { public int Attribute;public IntPtr Data;public int Size; }
        [DllImport("user32.dll")] static extern bool SetWindowCompositionAttribute(IntPtr hwnd,ref CompositionData data);
        internal static bool Exclude(IntPtr hwnd,bool excluded)
        {
            if(hwnd==IntPtr.Zero)return false;
            IntPtr value=Marshal.AllocHGlobal(4);
            try
            {
                Marshal.WriteInt32(value,excluded ? 1 : 0);
                var data=new CompositionData{Attribute=24,Data=value,Size=4};
                return SetWindowCompositionAttribute(hwnd,ref data);
            }
            catch(EntryPointNotFoundException){return false;}
            finally{Marshal.FreeHGlobal(value);}
        }

        [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
        struct VersionInfo { public int Size,Major,Minor,Build,Platform;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)] public string Service; }
        [DllImport("ntdll.dll",CharSet=CharSet.Unicode)] static extern int RtlGetVersion(ref VersionInfo info);
        // Duplication exclusion exists from Windows 10 1709 (build 16299).
        internal static readonly bool Supported=SystemBuild()>=16299;
        static int SystemBuild()
        {
            try
            {
                var info=new VersionInfo{Size=Marshal.SizeOf(typeof(VersionInfo))};
                return RtlGetVersion(ref info)==0 && info.Major>=10 ? info.Build : 0;
            }
            catch(Exception){return 0;}
        }
    }
}
