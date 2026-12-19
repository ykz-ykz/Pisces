using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

// Synthetic DXGI textures. No real windows, screen contents or user settings.
// Feed the exact same pixels to the product's CPU and D3D implementations.
class GlassOptics
{
    const BindingFlags Any=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static;
    static Type source,gpu,cpu,output;
    static IntPtr adapter;
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(ref Guid iid,out IntPtr factory);
    delegate int EnumFn(IntPtr self,uint index,out IntPtr item);
    delegate int DescFn(IntPtr self,IntPtr desc);
    static void SelectAdapter(int index,bool list){
        Guid id=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        IntPtr factory;
        OK(CreateDXGIFactory1(ref id,out factory));
        IntPtr desc=Marshal.AllocHGlobal(512);
        try{
            for(uint n=0;;n++){
                IntPtr item;
                if(Slot<EnumFn>(factory,12)(factory,n,out item)<0)break;
                try{
                    if(!list && n!=index)continue;
                    OK(Slot<DescFn>(item,10)(item,desc));
                    Console.WriteLine("Adapter {0} {1}",n,Marshal.PtrToStringUni(desc));
                    if(!list){adapter=item;return;}
                }finally{if(item!=adapter)Marshal.Release(item);}
            }
            if(!list)throw new Exception("No such DXGI adapter");
        }finally{Marshal.FreeHGlobal(desc);Marshal.Release(factory);}
    }
    static object Get(object o,string field){return o.GetType().GetField(field,Any).GetValue(o);}
    static void Set(object o,string field,object val){o.GetType().GetField(field,Any).SetValue(o,val);}
    static object Invoke(Type t,object o,string method,params object[] args){return t.GetMethod(method,Any).Invoke(o,args);}
    static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);}
    static void OK(int hr){if(hr<0)Marshal.ThrowExceptionForHR(hr);}
    static T Slot<T>(IntPtr com,int index) where T:class{
        var fn=Marshal.ReadIntPtr(Marshal.ReadIntPtr(com),index*IntPtr.Size);
        return (T)(object)Marshal.GetDelegateForFunctionPointer(fn,typeof(T));
    }
    [StructLayout(LayoutKind.Sequential)]
    struct TextureDesc {internal uint Width,Height,MipLevels,ArraySize,Format,SampleCount,SampleQuality,Usage,BindFlags,CpuAccess,Misc;}
    [StructLayout(LayoutKind.Sequential)]
    struct Mapped {internal IntPtr Pixels;internal uint RowPitch,Depth;}
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter,int driver,IntPtr software,uint flags,
        IntPtr levels,uint count,uint sdk,out IntPtr device,out int feature,out IntPtr context);
    delegate int TextureFn(IntPtr self,ref TextureDesc desc,IntPtr initial,out IntPtr result);
    delegate void UpdateFn(IntPtr self,IntPtr dest,uint sub,IntPtr box,int[] pixels,uint pitch,uint depth);
    delegate void CopyFn(IntPtr self,IntPtr dest,IntPtr src);
    delegate int MapFn(IntPtr self,IntPtr resource,uint sub,int type,uint flags,out Mapped data);
    delegate void UnmapFn(IntPtr self,IntPtr resource,uint sub);

    static int[] Readback(object o,object lens,Size size){
        int w=(int)Get(lens,"capacityW"),h=(int)Get(lens,"capacityH");
        var stage=(IntPtr)Invoke(source,null,"Texture",o,w,h,28u,true);
        try{
            var ctx=(IntPtr)Get(o,"Context");
            Slot<CopyFn>(ctx,47)(ctx,stage,((IntPtr[])Get(lens,"textures"))[5]);
            Mapped m;
            OK(Slot<MapFn>(ctx,14)(ctx,stage,0,1,0,out m));
            try{
                int[] rgb=new int[size.Width*size.Height];
                for(int y=0;y<size.Height;y++)Marshal.Copy(IntPtr.Add(m.Pixels,(int)m.RowPitch*y),rgb,y*size.Width,size.Width);
                return rgb;
            }finally{Slot<UnmapFn>(ctx,15)(ctx,stage,0);}
        }finally{Marshal.Release(stage);}
    }
    static long samples,sum;
    static int worst;
    static long[] bins=new long[256];
    static void Compare(int[] rgb,int[] bgr,Size size){
        int w=size.Width,h=size.Height;
        double radius=(double)Invoke(cpu,null,"Radius",(double)w,(double)h);
        for(int y=0,i=0;y<h;y++)
        for(int x=0;x<w;x++,i++){
            double dx=Math.Max(0,radius-Math.Min(x,w-1-x)-.5);
            double dy=Math.Max(0,radius-Math.Min(y,h-1-y)-.5);
            double alpha=Math.Max(0,Math.Min(1,radius+.5-Math.Sqrt(dx*dx+dy*dy)));
            // The UNORM store and float distance field can differ by one 8-bit step.
            if(Math.Abs(((uint)rgb[i]>>24)-255*alpha)>1.01)
                throw new Exception("Invalid corner coverage "+size+" "+x+","+y+" expected "+(255*alpha)+" got "+((uint)rgb[i]>>24));
            for(int shift=0;shift<=16;shift+=8){
                int expected=(int)Math.Round(((bgr[i]>>shift)&255)*alpha);
                int actual=(rgb[i]>>(16-shift))&255;
                int e=Math.Abs(expected-actual);
                if(e>worst){worst=e;if(e>12)Console.WriteLine("Largest difference {0} at {1},{2} size {3} expected {4} got {5}",e,x,y,size,expected,actual);}
                sum+=e;bins[e]++;samples++;
            }
        }
    }
    static int[] Pattern(Rectangle display,Rectangle face,uint rotation,bool dark,out int[] crop){
        int w=display.Width,h=display.Height;
        int[] frame=new int[w*h];
        crop=new int[face.Width*face.Height];
        for(int y=0;y<h;y++)
        for(int x=0;x<w;x++){
            int r=(x*17+y*31)%141,g=(x^y)%132,b=(x%45<4 || y%57<4)?143:(x*11+y*5)%128;
            int c=unchecked((int)0xff000000)|(r<<16)|(g<<8)|b;
            if(!dark)c^=0xffffff;
            int p=rotation==2 ? (w-x-1)*h+y : rotation==3 ? w*h-1-(y*w+x) : rotation==4 ? x*h+h-y-1 : y*w+x;
            frame[p]=c;
            int left=face.X-display.X,top=face.Y-display.Y;
            if(x>=left && y>=top && x<left+face.Width && y<top+face.Height)
                crop[(y-top)*face.Width+x-left]=c;
        }
        return frame;
    }
    static void Test(int driver,uint rotation,double dpi,Size size,bool dark,IDisposable previous=null){
        var instance=(IDisposable)Activator.CreateInstance(source,true);
        var lens=previous ?? (IDisposable)Activator.CreateInstance(gpu,Any,null,new object[]{false},null);
        var o=Activator.CreateInstance(output,true);
        ((System.Collections.IList)Get(instance,"outputs")).Add(o);
        try{
            IntPtr device,ctx,texture;int level;
            OK(D3D11CreateDevice(adapter,driver,IntPtr.Zero,32,IntPtr.Zero,0,7,out device,out level,out ctx));
            Set(o,"Device",device);Set(o,"Context",ctx);Set(o,"Level",level);
            int width=(int)Math.Round(size.Width*dpi),height=(int)Math.Round(size.Height*dpi);
            var screen=new Rectangle(-width-87,-height-511,width+87,height+73);
            if(previous!=null && rotation==2)screen.Location=new Point(3840,-225);
            var face=new Rectangle(screen.Left+21,screen.Top+16,width,height);
            Set(o,"Bounds",screen);Set(o,"Rotation",rotation);Set(o,"Revision",1L);Set(o,"Damage",screen);
            bool vertical=rotation==2 || rotation==4;
            var desc=new TextureDesc{Width=(uint)(vertical?screen.Height:screen.Width),Height=(uint)(vertical?screen.Width:screen.Height),
                MipLevels=1,ArraySize=1,Format=87,SampleCount=1,BindFlags=8};
            OK(Slot<TextureFn>(device,5)(device,ref desc,IntPtr.Zero,out texture));
            Set(o,"Frame",texture);
            int[] crop;
            int[] frame=Pattern(screen,face,rotation,dark,out crop);
            Slot<UpdateFn>(ctx,48)(ctx,texture,0,IntPtr.Zero,frame,desc.Width*4,0);
            int[] recovered=new int[width*height];
            Check((bool)Invoke(source,instance,"Copy",o,face,recovered),"Readback");
            for(int i=0;i<recovered.Length;i++)Check(recovered[i]==crop[i],"Rotation or negative origin mismatch");
            var cpuLens=Activator.CreateInstance(cpu,new object[]{size.Width,size.Height,false,null});
            var update=cpu.GetMethod("Update",new[]{typeof(int[]),typeof(int),typeof(int)});
            update.Invoke(cpuLens,new object[]{crop,width,height});
            var result=Invoke(gpu,lens,"RenderFrame",o,face,size);
            Check((IntPtr)Get(result,"Device")==device && (Rectangle)Get(result,"Bounds")==face,"Wrong output after rebind");
            Check((bool)Get(result,"Changed"),"First frame missing");
            Check((bool)Get(result,"Dark")==dark && (bool)cpu.GetProperty("Dark").GetValue(cpuLens)==dark,"Tone mismatch");
            int[] actual=Readback(o,lens,size);
            Compare(actual,(int[])cpu.GetProperty("Pixels").GetValue(cpuLens),size);
            Check(!(bool)Get(Invoke(gpu,lens,"RenderFrame",o,face,size),"Changed"),"Recomputed static frame");
            Set(o,"Revision",2L);Set(o,"Damage",new Rectangle(screen.Left,screen.Top,10,10));
            Check(!(bool)Get(Invoke(gpu,lens,"RenderFrame",o,face,size),"Changed"),"Recomputed outside damage");
            Set(o,"Revision",3L);Set(o,"Damage",screen);
            Check(!(bool)Get(Invoke(gpu,lens,"RenderFrame",o,face,size),"Changed"),"Identical pixels changed");
            for(int i=0;i<frame.Length;i++)frame[i]^=0xffffff;
            Slot<UpdateFn>(ctx,48)(ctx,texture,0,IntPtr.Zero,frame,desc.Width*4,0);
            Set(o,"Revision",4L);
            var changed=Invoke(gpu,lens,"RenderFrame",o,face,size);
            Check((bool)Get(changed,"Changed") && (bool)Get(changed,"Dark")!=dark,"Missed change");
        }finally{if(previous==null)lens.Dispose();instance.Dispose();}
    }
    static void Handoff(int from,int to){
        // Keep an actual lens and its old swap chain alive across adapters.
        // The DIP size stays the same, so rebinding cannot rely on resize.
        using(var lens=(IDisposable)Activator.CreateInstance(gpu,Any,null,new object[]{false},null)){
            var face=new Size(318,129);
            Test(0,1,1.5,face,false,lens);
            Marshal.Release(adapter);adapter=IntPtr.Zero;
            SelectAdapter(to,false);
            Test(0,2,2.5,face,true,lens);
            Marshal.Release(adapter);adapter=IntPtr.Zero;
            SelectAdapter(from,false);
            Test(0,1,1.5,face,false,lens);
        }
        Console.WriteLine("PASS single lens handoff {0} -> {1} -> {0}, landscape/portrait, 150/250% DPI",from,to);
    }
    static int Main(string[] args){
        try{
            var assembly=Assembly.LoadFrom(args[0]);
            source=assembly.GetType("Pisces.DesktopDuplication");gpu=source.GetNestedType("GpuLens",Any);
            output=source.GetNestedType("Output",Any);cpu=assembly.GetType("Pisces.LiquidLens");
            int index=int.Parse(args[2],CultureInfo.InvariantCulture);
            if(args[1]=="list"){SelectAdapter(-1,true);return 0;}
            if(index>=0)SelectAdapter(index,false);
            int driver=index>=0?0:args[1]=="warp"?5:1;
            Size[] sizes={new Size(156,63),new Size(219,105),new Size(418,147),new Size(441,402),
                new Size(440,569),new Size(421,78),new Size(303,242),new Size(196,87)};
            double[] scale={1,1.25,1.5,1.75,2,2.25,2.5,3};
            for(uint rot=1;rot<=4;rot++)
                for(int i=0;i<sizes.Length;i++)Test(driver,rot,scale[i],sizes[i],(rot+i)%2==0);
            int peer=int.Parse(args[3],CultureInfo.InvariantCulture);
            if(peer>=0)Handoff(index,peer);
            long counter=0;int p99=0;
            for(int i=0;i<bins.Length;i++){counter+=bins[i];if(counter>=samples*.99){p99=i;break;}}
            double mean=(double)sum/samples;
            Console.WriteLine("{0} {5} cases, channels={1}, MAE={2:0.0000}/255 p99={3} max={4}",args[1],samples,mean,p99,worst,scale.Length*4+(peer>=0?3:0));
            Check(mean<.05 && p99<=1 && worst<=3,"Optical deviation");
            Console.WriteLine("PASS GPU optics, alpha, damage skipping, negative coordinates, 4 orientations, {0} DPIs",scale.Length);
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{if(adapter!=IntPtr.Zero)Marshal.Release(adapter);}
    }
}
