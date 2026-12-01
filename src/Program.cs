using System;
using System.Threading;
using System.Windows;
using System.Runtime.InteropServices;
using System.Reflection;

[assembly: AssemblyTitle("Pisces")]
[assembly: AssemblyProduct("Pisces")]
[assembly: AssemblyCopyright("Copyright (c) 2026 ykz-ykz")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]

namespace Pisces
{
    static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int processId);

        static RegisteredWaitHandle Listen(EventWaitHandle signal, LensWindow window, bool settings)
        {
            return ThreadPool.RegisterWaitForSingleObject(signal, delegate {
                window.Dispatcher.BeginInvoke(new Action(delegate { window.RequestOpen(settings); }));
            }, null, Timeout.Infinite, false);
        }
        [STAThread]
        static void Main(string[] args)
        {
            if(args.Length>0 && args[0]=="--apply-update"){UpdateInstall.Apply(args);return;}
            AppContext.SetSwitch("Switch.System.Windows.DoNotScaleForDpiChanges",false);
            try { Native.SetProcessDpiAwarenessContext(new IntPtr(-4)); }
            catch (EntryPointNotFoundException) { Native.SetProcessDPIAware(); }
            System.Net.ServicePointManager.SecurityProtocol |= System.Net.SecurityProtocolType.Tls12;
            bool settings = Array.IndexOf(args, "--settings") >= 0;
            bool background = Array.IndexOf(args, "--background") >= 0 && !settings;
            bool first;
            // Create the signals before electing the owner so an early second launch can queue its request.
            using (var open = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Pisces.ShowReader"))
            using (var configure = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Pisces.ShowSettings"))
            using (var singleton = new Mutex(true, @"Local\Pisces.Desktop", out first))
            {
                if (!first)
                {
                    if(background)return;
                    var hwnd = FindWindow(null, LensWindow.Caption);
                    int processId;
                    if (hwnd != IntPtr.Zero && Native.GetWindowThreadProcessId(hwnd, out processId) != 0)
                        AllowSetForegroundWindow(processId);
                    (settings ? configure : open).Set();
                    return;
                }
                var app = new Application();
                var window = new LensWindow();
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle,new Action(delegate {
                    UpdateInstall.ConfirmStartup(args);
                    window.CheckUpdates(false);
                }));
                var showListener = Listen(open, window, false);
                var settingsListener = Listen(configure, window, true);
                if (settings) configure.Set();
                try
                {
                    if(background)
                    {
                        app.MainWindow=window;
                        new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                        app.Run();
                    }
                    else app.Run(window);
                }
                finally
                {
                    showListener.Unregister(null);
                    settingsListener.Unregister(null);
                }
            }
        }
    }
}
