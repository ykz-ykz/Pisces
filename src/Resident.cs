using System;
using System.Drawing;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms=System.Windows.Forms;

namespace Pisces
{
    // The tray can receive hotkeys and activation requests without a reader HWND or render target.
    internal sealed class Resident : Forms.NativeWindow, IDisposable
    {
        internal enum Command { Open,Recent,Usage,Snip,Clipboard,About,Exit }
        readonly Dispatcher dispatcher;
        readonly DispatcherFrame standby=new DispatcherFrame();
        Application app;
        Icon icon;
        bool darkTaskbar;
        readonly Forms.NotifyIcon tray;
        readonly CancellationTokenSource lifetime=new CancellationTokenSource();
        readonly LocalBridgeServer bridge;
        LensWindow window;

        internal Resident(Dispatcher dispatcher,bool background)
        {
            this.dispatcher=dispatcher;
            darkTaskbar=BrandIcons.DarkTaskbar;
            icon=BrandIcons.Tray(darkTaskbar);
            tray=new Forms.NotifyIcon {Icon=icon,Text=LensWindow.Caption,ContextMenu=new Forms.ContextMenu()};
            Add("打开 Pisces",Command.Open);Add("最近翻译",Command.Recent);Add("Token 用量记录",Command.Usage);
            Add("截图翻译",Command.Snip);Add("翻译已复制的文字",Command.Clipboard);Add("关于与致谢",Command.About);Add("退出",Command.Exit);
            tray.DoubleClick+=delegate{Open(false);};
            tray.BalloonTipClicked+=delegate{Open(true);};
            tray.Visible=true;
            SystemEvents.UserPreferenceChanged+=ShellPreferencesChanged;
            bridge=new LocalBridgeServer((text,context,contextOffset,anchor)=>{
                if(dispatcher.HasShutdownStarted)return;
                var foreground=Native.GetForegroundWindow();
                var cursor=Forms.Cursor.Position;
                dispatcher.BeginInvoke(new Action(()=>Wake().TranslateFromBridge(text,context,contextOffset,foreground,cursor,anchor)));
            });
            string bridgeError;
            if(!bridge.Start(out bridgeError) && !String.IsNullOrEmpty(bridgeError))
                tray.ShowBalloonTip(5000,"Pisces 本地接口",bridgeError,Forms.ToolTipIcon.Warning);
            if(!background)return;
            CreateHandle(new Forms.CreateParams {Caption="Pisces tray",Parent=new IntPtr(-3)});
            Preferences settings;
            try{settings=Preferences.Decode(Credentials.Load());}catch{settings=new Preferences();}
            bool select=Register(1,settings.SelectKey);
            bool snip=settings.MergeShortcuts || Register(2,settings.SnipKey);
            if(!select || !snip)dispatcher.BeginInvoke(new Action(()=>Wake()));
        }
        void ShellPreferencesChanged(object sender,UserPreferenceChangedEventArgs args)
        {
            if(dispatcher.HasShutdownStarted)return;
            dispatcher.BeginInvoke(new Action(delegate{
                if(!tray.Visible)return;
                bool dark=BrandIcons.DarkTaskbar;
                if(dark==darkTaskbar)return;
                var old=icon;
                tray.Icon=icon=BrandIcons.Tray(dark);
                darkTaskbar=dark;
                old.Dispose();
            }));
        }
        bool Register(int id,string name)
        {
            var key=Shortcut.Parse(name);
            return Native.RegisterHotKey(Handle,id,0x4000u|key.Modifiers,key.VirtualKey);
        }
        void Add(string label,Command command)
        {
            tray.ContextMenu.MenuItems.Add(label,delegate{
                if(command==Command.Exit && window==null){standby.Continue=false;return;}
                Wake().TrayCommand(command);
            });
        }
        LensWindow Wake()
        {
            if(window!=null)return window;
            app=new Application();
            app.DispatcherUnhandledException+=(sender,e)=>{
                if(!(e.Exception is StudyStorageException))return;
                e.Handled=true;
                tray.ShowBalloonTip(6000,"Pisces",e.Exception.Message,Forms.ToolTipIcon.Warning);
            };
            window=new LensWindow(icon);
            window.ShortcutUnavailable=message=>tray.ShowBalloonTip(6000,"Pisces 快捷键",message,Forms.ToolTipIcon.Warning);
            app.MainWindow=window;
            // Transfer the registrations on the UI thread before delivering the original gesture.
            ReleaseHotkeys();
            new WindowInteropHelper(window).EnsureHandle();
            standby.Continue=false;
            return window;
        }
        internal void Run()
        {
            if(app==null)Dispatcher.PushFrame(standby);
            if(app!=null)app.Run();
        }
        internal void Open(bool settings){Wake().RequestOpen(settings);}
        void ReleaseHotkeys()
        {
            if(Handle==IntPtr.Zero)return;
            Native.UnregisterHotKey(Handle,1);
            Native.UnregisterHotKey(Handle,2);
            DestroyHandle();
        }
        protected override void WndProc(ref Forms.Message m)
        {
            if(m.Msg==0x0312){
                var foreground=Native.GetForegroundWindow();var point=Forms.Cursor.Position;
                bool snip=m.WParam.ToInt32()==2;
                dispatcher.BeginInvoke(new Action(()=>Wake().CaptureFromTray(snip,foreground,point)));
                return;
            }
            base.WndProc(ref m);
        }
        internal async void CheckUpdates()
        {
            var lookup=GitHubUpdate.Latest(lifetime.Token);
            if(window!=null){window.CheckUpdates(false,lookup);return;}
            try{
                var release=await lookup;
                if(!lifetime.IsCancellationRequested && release!=null && release.Version>GitHubUpdate.Current &&
                    !GitHubUpdate.Ignored(release.Version))Wake().CheckUpdates(false,lookup);
            }catch(Exception){ /* Manual checking remains available in Settings. */ }
        }
        public void Dispose()
        {
            SystemEvents.UserPreferenceChanged-=ShellPreferencesChanged;
            bridge.Dispose();
            lifetime.Cancel();lifetime.Dispose();
            ReleaseHotkeys();
            tray.Visible=false;tray.ContextMenu.Dispose();tray.Dispose();icon.Dispose();
        }
    }
}
