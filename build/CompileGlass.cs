using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

// Compile once at build time with the Windows inbox compiler. No SDK, native
// helper DLL or runtime HLSL compiler is needed by the installed application.
static class CompileGlass
{
    [DllImport("d3dcompiler_47.dll",CharSet=CharSet.Ansi,ExactSpelling=true)]
    static extern int D3DCompile(byte[] source,UIntPtr size,string name,IntPtr macros,IntPtr include,
        string entry,string target,uint flags,uint flags2,out IntPtr code,out IntPtr errors);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Read(IntPtr self);
    static IntPtr Field(IntPtr blob,int slot)
    {
        var method=Marshal.ReadIntPtr(Marshal.ReadIntPtr(blob),slot*IntPtr.Size);
        return ((Read)Marshal.GetDelegateForFunctionPointer(method,typeof(Read)))(blob);
    }
    static int Main(string[] args)
    {
        byte[] source=File.ReadAllBytes(args[0]);
        using(var writer=new BinaryWriter(File.Create(args[1])))
        foreach(string entry in new[]{"SampleTile","SoftenX","SoftenY","Refract"})
        {
            IntPtr code,errors;
            int hr=D3DCompile(source,(UIntPtr)source.Length,"LiquidLens.hlsl",IntPtr.Zero,IntPtr.Zero,
                entry,"cs_5_0",0x800|0x8000|0x40000,0,out code,out errors); // strict, O3, warnings as errors
            try
            {
                if(errors!=IntPtr.Zero)Console.Error.WriteLine(Marshal.PtrToStringAnsi(Field(errors,3)));
                if(hr<0){Console.Error.WriteLine("HLSL {0}: 0x{1:X8}",entry,hr);return 1;}
                var bytes=new byte[Field(code,4).ToInt32()];
                Marshal.Copy(Field(code,3),bytes,0,bytes.Length);
                writer.Write(bytes.Length);writer.Write(bytes);
            }
            finally{
                if(errors!=IntPtr.Zero)Marshal.Release(errors);
                if(code!=IntPtr.Zero)Marshal.Release(code);
            }
        }
        return 0;
    }
}
