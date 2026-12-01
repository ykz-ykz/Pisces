using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

// Build-time only. The compiler embeds the used interfaces in Pisces.exe.
internal sealed class ImportAutomation : ITypeLibImporterNotifySink
{
    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void LoadTypeLibEx(string file, int registration, out ITypeLib library);

    public void ReportEvent(ImporterEventKind kind, int code, string message)
    {
        if (kind == ImporterEventKind.ERROR_REFTOINVALIDTYPELIB) Console.Error.WriteLine(message);
    }

    public Assembly ResolveRef(object library) { throw new NotSupportedException(); }

    static void Main(string[] args)
    {
        ITypeLib library;
        const int noRegistration = 2;
        LoadTypeLibEx(Path.Combine(Environment.SystemDirectory, "UIAutomationCore.dll"), noRegistration, out library);
        var assembly = new TypeLibConverter().ConvertTypeLibToAssembly(library, args[0],
            TypeLibImporterFlags.None, new ImportAutomation(), null, null, "UIA", null);
        assembly.Save(Path.GetFileName(args[0]));
    }
}
