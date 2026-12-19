using System;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.Reflection;

[assembly: AssemblyTitle("Pisces")]
[assembly: AssemblyProduct("Pisces")]
[assembly: AssemblyCopyright("Copyright (c) 2026 ykz-ykz")]
[assembly: AssemblyVersion("1.3.5.0")]
[assembly: AssemblyFileVersion("1.3.5.0")]
[assembly: AssemblyInformationalVersion("1.3.5")]

namespace Pisces
{
    static class Program
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string title);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string className,string title);
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int processId);

        static RegisteredWaitHandle Listen(EventWaitHandle signal, Dispatcher dispatcher,Resident resident,bool settings)
        {
            return ThreadPool.RegisterWaitForSingleObject(signal, delegate {
                if(!dispatcher.HasShutdownStarted)dispatcher.BeginInvoke(new Action(delegate { resident.Open(settings); }));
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
                    if(hwnd==IntPtr.Zero)hwnd=FindWindowEx(new IntPtr(-3),IntPtr.Zero,null,"Pisces tray");
                    int processId;
                    if (hwnd != IntPtr.Zero && Native.GetWindowThreadProcessId(hwnd, out processId) != 0)
                        AllowSetForegroundWindow(processId);
                    (settings ? configure : open).Set();
                    return;
                }
                var dispatcher=Dispatcher.CurrentDispatcher;
                using(var resident=new Resident(dispatcher,background))
                {
                    dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(delegate {
                        UpdateInstall.ConfirmStartup(args);
                        resident.CheckUpdates();
                    }));
                    var showListener=Listen(open,dispatcher,resident,false);
                    var settingsListener=Listen(configure,dispatcher,resident,true);
                    try
                    {
                        UiSound.Start(UiAudioPlayer.Play);
                        if(!background)resident.Open(settings);
                        resident.Run();
                    }
                    finally
                    {
                        UiSound.Shutdown();
                        showListener.Unregister(null);
                        settingsListener.Unregister(null);
                    }
                }
            }
        }
    }
}
