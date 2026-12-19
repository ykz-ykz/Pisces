using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using D=System.Drawing;
using Screen=System.Windows.Forms.Screen;

class GlassChecks
{
    const BindingFlags Any=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int w,int h,uint flags);
    static Type bubble,quality;
    static Window pane;
    static string images;
    static D.Rectangle area;
    static object Read(string key){return bubble.GetField(key,Any).GetValue(pane);}
    static void Set(string key,object value){bubble.GetField(key,Any).SetValue(pane,value);}
    static object Call(string key,params object[] values){return bubble.GetMethod(key,Any).Invoke(pane,values);}
    static void Check(bool ok,string text){if(!ok)throw new Exception(text);}
    static void Pump(int ms)
    {
        var frame=new DispatcherFrame();
        var timer=new DispatcherTimer(DispatcherPriority.Normal){Interval=TimeSpan.FromMilliseconds(ms)};
        timer.Tick+=delegate {timer.Stop();frame.Continue=false;};
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
    static double P95(List<double> times)
    {
        times.Sort();
        return times.Count==0 ? 0 : times[(int)Math.Ceiling(times.Count*.95)-1];
    }
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint period);
    delegate void Packet(ref MSG m,ref bool handled);
    // Drive real move-message handling without touching the physical pointer.
    // Only one packet may be pending, just like coalesced WM_MOUSEMOVE.
    static void Packets(int ms)
    {
        var anchor=new D.Point(area.X+64,area.Y+75);
        Set("pressPoint",anchor);Set("pressOrigin",anchor);Set("pressed",true);
        var route=(Packet)Delegate.CreateDelegate(typeof(Packet),pane,bubble.GetMethod("DragMouseMessage",Any));
        var hwnd=(IntPtr)Read("backdropHandle");
        var dispatcher=pane.Dispatcher;
        int posted=0,updates=0,moves=0;
        var process=Process.GetCurrentProcess();
        var cpu=process.TotalProcessorTime;
        bool running=true;
        var drawn=D.Rectangle.Empty;
        var last=anchor;
        double mark=0;
        var gaps=new List<double>();
        var distances=new List<double>();
        var following=new List<double>();
        var timer=Stopwatch.StartNew();
        Action send=delegate{
            Interlocked.Exchange(ref posted,0);
            if(!running)return;
            double now=timer.Elapsed.TotalMilliseconds;
            var b=(D.Rectangle)Read("drawnBounds");
            if(drawn!=b){
                drawn=b;updates++;
                if(mark>0)gaps.Add(now-mark);
                mark=now;
            }
            var req=(D.Rectangle)Call("SurfacePixels");
            if(!b.IsEmpty)distances.Add(Math.Sqrt(Math.Pow(req.X-b.X,2)+Math.Pow(req.Y-b.Y,2)));
            bool handled=false;
            var msg=new MSG{hwnd=hwnd,message=0x200,wParam=new IntPtr(1),
                pt_x=anchor.X+(int)(125+120*Math.Sin(now*.007)),pt_y=anchor.Y+(int)(60+54*Math.Cos(now*.011))};
            route(ref msg,ref handled);
            var origin=(D.Point?)Read("manualOrigin");
            if(origin.HasValue && origin.Value!=last){moves++;last=origin.Value;}
            if(origin.HasValue)following.Add(Math.Sqrt(Math.Pow(msg.pt_x-origin.Value.X,2)+Math.Pow(msg.pt_y-origin.Value.Y,2)));
        };
        using(var done=new ManualResetEvent(false)){
            var worker=new Thread(delegate(){
                while(!done.WaitOne(2))
                    if(Interlocked.Exchange(ref posted,1)==0)dispatcher.BeginInvoke(DispatcherPriority.Input,send);
            }){IsBackground=true};
            bool resolution=timeBeginPeriod(1)==0;
            worker.Start();
            try{Pump(ms);}finally{
                running=false;done.Set();worker.Join();if(resolution)timeEndPeriod(1);
                Call("EndPointer");
            }
        }
        Console.WriteLine("Packets {0:0.00}s moves={1:0.0}/s changedPositions={2:0.0}/s gapP95={3:0.00}ms lagP95={4:0.0}px",
            timer.Elapsed.TotalSeconds,moves/timer.Elapsed.TotalSeconds,updates/timer.Elapsed.TotalSeconds,P95(gaps),P95(distances));
        process.Refresh();
        Console.WriteLine("Input-to-window error P95={0:0.0}px, process CPU={1:0.0}ms/s",
            P95(following),(process.TotalProcessorTime-cpu).TotalMilliseconds/timer.Elapsed.TotalSeconds);
        Check(moves>2,"No moves");
        Pump(390);
    }
    static void Drag(int ms)
    {
        var anchor=new D.Point(area.X+64,area.Y+75);
        Set("pressPoint",anchor);Set("pressOrigin",anchor);Set("pressed",true);
        var move=(Action<D.Point>)Delegate.CreateDelegate(typeof(Action<D.Point>),pane,bubble.GetMethod("MoveWithCursor",Any));
        var timer=Stopwatch.StartNew();
        var gaps=new List<double>();var work=new List<double>();
        var drawn=D.Rectangle.Empty;
        double last=0;int updates=0;
        long stamp=-1;
        EventHandler tick=delegate(object sender,EventArgs evt) {
            long next=((RenderingEventArgs)evt).RenderingTime.Ticks;
            if(next==stamp)return;
            stamp=next;
            double now=timer.Elapsed.TotalMilliseconds;
            if(now<=last)return;
            if(last>0)gaps.Add(now-last);
            last=now;
            var b=(D.Rectangle)Read("drawnBounds");
            if(drawn!=b){drawn=b;updates++;}
            var point=new D.Point(anchor.X+(int)(125+120*Math.Sin(now*.007)),anchor.Y+(int)(60+54*Math.Cos(now*.011)));
            double start=timer.Elapsed.TotalMilliseconds;
            move(point);
            work.Add(timer.Elapsed.TotalMilliseconds-start);
        };
        CompositionTarget.Rendering+=tick;
        try{Pump(ms);}finally{CompositionTarget.Rendering-=tick;Call("EndPointer");}
        Console.WriteLine("Drag {0:0.00}s UI={1:0.0}/s changedPositions={2:0.0}/s UIgapP95={3:0.00}ms moveP95={4:0.00}ms",
            timer.Elapsed.TotalSeconds,gaps.Count/timer.Elapsed.TotalSeconds,updates/timer.Elapsed.TotalSeconds,P95(gaps),P95(work));
        Check(gaps.Count>2,"No rendering events");
        Pump(380);
    }
    // Observe completed material changes in both old and new products without
    // injecting a full-screen grab into each render or perturbing their input.
    // Render in a separate process so its animation and raster thread cannot
    // inflate the measured CPU consumption of the popup. Use a top-level
    // surface, as child HWND updates can be throttled independently of DWM.
    static int PatternHost(string[] args)
    {
        var options=new HwndSourceParameters("Pisces test pattern",int.Parse(args[2]),int.Parse(args[3])){
            WindowStyle=unchecked((int)0x80000000),ExtendedWindowStyle=0x08000088};
        using(var child=new HwndSource(options)){
            child.SizeToContent=SizeToContent.Manual;
            var pattern=(DrawingBrush)Pattern(true);
            child.RootVisual=new Border{Background=pattern};
            Check(SetWindowPos(child.Handle,new IntPtr(long.Parse(args[1])),int.Parse(args[4]),int.Parse(args[5]),
                int.Parse(args[2]),int.Parse(args[3]),0x50),"Failed to show test surface");
            var dispatcher=Dispatcher.CurrentDispatcher;
            // Keep the source on WPF's display clock rather than the default
            // 60 Hz animation timer, even on a 120/144/160 Hz panel.
            int frames=0;
            var timer=new Stopwatch();
            EventHandler tick=delegate{
                frames++;
                pattern.Viewport=new Rect(116*(timer.Elapsed.TotalSeconds%.55)/.55,0,116,116);
            };
            var pipe=new Thread(new ThreadStart(delegate{
                string command;
                while((command=Console.ReadLine())!=null){
                    bool play=command=="play";
                    dispatcher.BeginInvoke(new Action(delegate{
                        if(play){
                            frames=0;
                            CompositionTarget.Rendering+=tick;
                            timer.Restart();
                        }else{
                            CompositionTarget.Rendering-=tick;
                            Console.WriteLine("Source ticks={0:0.0}/s",frames/timer.Elapsed.TotalSeconds);
                        }
                    }));
                }
                dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
            })){IsBackground=true};
            pipe.Start();
            Dispatcher.Run();
        }
        return 0;
    }
    static void Motion(Window backdrop,int milliseconds,bool flow)
    {
        var host=new WindowInteropHelper(pane).Handle;
        backdrop.Topmost=false;
        var info=new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
            "--pattern "+host.ToInt64()+" "+area.Width+" "+area.Height+" "+area.X+" "+area.Y){
            UseShellExecute=false,RedirectStandardInput=true,RedirectStandardOutput=true,CreateNoWindow=true};
        using(var source=Process.Start(info))
        try{
            Pump(670);
            Check(!source.HasExited,"Test pattern process failed");
            var changes=new List<double>();
            var material=bubble.GetField("lastMaterialChange",Any);
            long stamp=(long)material.GetValue(pane);
            var timer=Stopwatch.StartNew();
            int updates=0,ticks=0;
            var reader=Read("glass");
            var gpuField=reader.GetType().GetField("gpu",Any);
            var gpu=gpuField==null ? null : gpuField.GetValue(reader);
            var revision=gpu==null ? null : gpu.GetType().GetField("revision",Any);
            long firstFrame=revision==null ? 0 : (long)revision.GetValue(gpu);
            var process=Process.GetCurrentProcess();
            TimeSpan cpu=process.TotalProcessorTime;
            double start=-1;
            // Observe the dispatcher completion that publishes each material.
            // Using CompositionTarget.Rendering here would cap the instrument
            // itself when the WPF host has no animation of its own.
            DispatcherHookEventHandler observe=delegate{
                ticks++;
                long next=(long)material.GetValue(pane);
                if(next==stamp)return;
                if(start<0)start=timer.Elapsed.TotalMilliseconds;
                else changes.Add((next-stamp)*1000.0/Stopwatch.Frequency);
                stamp=next;updates++;
            };
            pane.Dispatcher.Hooks.OperationCompleted+=observe;
            try{
                source.StandardInput.WriteLine("play");
                Pump(milliseconds);
            }finally{
                pane.Dispatcher.Hooks.OperationCompleted-=observe;
                source.StandardInput.WriteLine("stop");
            }
            process.Refresh();
            double seconds=timer.Elapsed.TotalSeconds;
            Console.WriteLine("Dispatcher operations={0:0.0}/s DXGI revisions={1:0.0}/s",
                ticks/seconds,revision==null ? -1 : ((long)revision.GetValue(gpu)-firstFrame)/seconds);
            Console.WriteLine("Dynamic {0:0.00}s material={1:0.0}/s first={2:0.0}ms gapP95={3:0.0}ms CPU={4:0.0}ms/s",
                seconds,updates/seconds,start,P95(changes),(process.TotalProcessorTime-cpu).TotalMilliseconds/seconds);
            Check(updates>2,"Static glass over moving backdrop");
            Pump(720);
            long resting=(long)material.GetValue(pane);
            cpu=process.TotalProcessorTime;
            timer.Restart();
            Pump(2300);
            process.Refresh();
            Console.WriteLine("Static CPU={0:0.0}ms/s",(process.TotalProcessorTime-cpu).TotalMilliseconds/timer.Elapsed.TotalSeconds);
            Check((long)material.GetValue(pane)==resting,"Static material kept changing");
            if(flow){
                source.StandardInput.WriteLine("play");
                Pump(550);
                Check((long)material.GetValue(pane)!=resting,"Animation failed to resume from idle");
                var anchor=new D.Point(area.X+64,area.Y+75);
                Set("pressPoint",anchor);Set("pressOrigin",anchor);Set("pressed",true);
                for(int i=0;i<9;i++){
                    Call("MoveWithCursor",new D.Point(anchor.X+30+i*12,anchor.Y+44));
                    Pump(21);
                }
                Pump(330);
                Check(!(bool)Read("dragFrames"),"Drag did not settle during hold");
                var held=(long)material.GetValue(pane);
                Pump(450);
                Check((long)material.GetValue(pane)!=held,"Frozen background during stationary hold");
                Call("EndPointer");
                Pump(480);
                Check((D.Rectangle)Read("drawnBounds")== (D.Rectangle)Call("SurfacePixels"),"Lost final crop over live source");
                source.StandardInput.WriteLine("stop");
                Pump(530);
                Console.WriteLine("PASS moving background, idle resume, drag and hold");
            }
        }finally{
            backdrop.Topmost=true;
            SetWindowPos(new WindowInteropHelper(backdrop).Handle,host,0,0,0,0,0x13);
            source.StandardInput.Close();
            var wait=Stopwatch.StartNew();
            while(!source.HasExited && wait.ElapsedMilliseconds<3000)Pump(15);
            if(!source.HasExited){source.Kill();source.WaitForExit();throw new Exception("Test pattern did not exit");}
            Check(source.ExitCode==0,"Test pattern failed");
            Console.Write(source.StandardOutput.ReadToEnd());
        }
    }
    static void Shot(string name)
    {
        if(images=="-")return;
        var r=(D.Rectangle)Call("SurfacePixels");
        r.Inflate(8,8);
        Check(area.Contains(r),"Outside test panel "+r);
        using(var bitmap=new D.Bitmap(r.Width,r.Height)){
            using(var g=D.Graphics.FromImage(bitmap))g.CopyFromScreen(r.Location,D.Point.Empty,r.Size);
            bitmap.Save(Path.Combine(images,name+".png"),D.Imaging.ImageFormat.Png);
        }
    }
    static Brush Pattern(bool dark)
    {
        var b=new LinearGradientBrush(dark?Color.FromRgb(22,28,48):Color.FromRgb(202,241,255),
            dark?Color.FromRgb(72,25,15):Color.FromRgb(254,224,202),35);
        var tile=new DrawingGroup();
        using(var dc=tile.Open()){
            dc.DrawRectangle(b,null,new Rect(0,0,116,116));
            dc.DrawLine(new Pen(dark?Brushes.OrangeRed:Brushes.CadetBlue,4),new Point(0,14),new Point(116,92));
            dc.DrawEllipse(dark?Brushes.SteelBlue:Brushes.White,null,new Point(36,71),10,10);
        }
        return new DrawingBrush(tile){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new Rect(0,0,116,116)};
    }
    static void Geometry()
    {
        int cases=0;
        var screens=new[]{new D.Rectangle(-2560,125,2560,1392),new D.Rectangle(0,0,3840,2112),
            new D.Rectangle(3840,-760,1080,1879),new D.Rectangle(-410,-1920,1200,1840),
            new D.Rectangle(-800,-175,800,1250)};
        foreach(var screen in screens)
        foreach(double scale in new[]{1d,1.25,1.5,1.75,2,2.25,2.5,3})
        foreach(var origin in new[]{screen.Location,new D.Point(screen.Right,screen.Bottom),
            new D.Point(screen.Left-90,screen.Bottom+45),new D.Point(screen.Right+50,screen.Top-91),
            new D.Point(screen.Left+screen.Width/2,screen.Top+screen.Height/2)}){
            double width=(double)Call("FitWidth",470.0,screen.Width,scale,26.0);
            Check(width<=444 && (screen.Width<=470*scale || width==444),"Unexpected width change");
            var size=new D.Size((int)Math.Ceiling((width+26)*scale),(int)Math.Ceiling(148*scale));
            var p=(D.Point)Call("ClampToArea",origin,screen,size.Width,size.Height);
            var face=new D.Rectangle(p,size);
            Check(screen.Contains(face),"Clamping escaped work area");
            var menu=new Size(Math.Ceiling(243*scale),Math.Ceiling(68*scale));
            var pos=(Point)Call("ActionMenuPosition",face,screen,new D.Rectangle[0],face.Right-30*scale,menu,6*scale);
            var rect=new D.Rectangle((int)pos.X,(int)pos.Y,(int)menu.Width,(int)menu.Height);
            Check(screen.Contains(rect) && !face.IntersectsWith(rect),"Menu misplaced at "+face+" / "+rect);
            cases++;
        }
        Console.WriteLine("PASS {0} simulated work-area, DPI, edge and menu placements",cases);
    }
    static void Flow(Assembly assembly,object mode,object capture,D.Point point)
    {
        Geometry();
        var type=assembly.GetType("Pisces.GlassCaptureThread");
        var current=type.GetField("current",Any);
        var renderer=Read("glass");
        var worker=renderer.GetType().GetField("captureThread",Any).GetValue(renderer);
        Check(worker==current.GetValue(null) && worker!=null,"Worker missing");
        bool accelerated=Read("direct")!=null;
        var other=(Window)Activator.CreateInstance(bubble,new object[]{point,(Action)delegate{},null,null,null});
        try{
            bubble.GetMethod("DisplayMessage",Any).Invoke(other,new object[]{"Secondary pane"});
            other.Show();Pump(550);
            var peer=bubble.GetField("glass",Any).GetValue(other);
            Check((bool)bubble.GetField("revealed",Any).GetValue(other) && peer!=null && peer!=renderer,"Peer popup");
            Check(worker==peer.GetType().GetField("captureThread",Any).GetValue(peer),"Samplers were not shared");
            Check((int)type.GetField("users",Any).GetValue(worker)==2,"Worker ownership");
            for(int i=0;i<6;i++){
                Call("DisplayMessage",i%2==0 ? "Fold" : "Expansion and interrupted resize.\nA longer explanation, under changing display metrics.\n多次反向切换大小");
                Pump(61);
                if(i==2){Set("outputsChanged",true);Call("QueueDisplayUpdate");}
            }
            Pump(680);
            Check((D.Rectangle)Read("drawnBounds")== (D.Rectangle)Call("SurfacePixels"),"Interrupted resize surface stale");
            if(accelerated){
                Check(Read("direct")!=null,"GPU lost on rebind");
                // Exercise a failed composition bind with a healthy DXGI sampler.
                // A CPU frame must take over before the next successful retry.
                Set("directFailed",true);Call("RefreshGlass");Pump(580);
                Check(Read("direct")==null && Read("glassImage")!=null,"Direct failure stranded the image");
                Pump(1280);
                Check(Read("direct")!=null,"GPU did not recover after cooldown");
            }
            var configure=quality.GetMethod("Configure",Any);
            var compatible=Enum.Parse(assembly.GetType("Pisces.CaptureMode"),"Compatible");
            configure.Invoke(null,new[]{mode,compatible});
            Pump(930);
            Check(Read("direct")==null && Read("glassImage")!=null,"CPU handoff failed");
            configure.Invoke(null,new[]{mode,capture});
            Pump(920);
            if(accelerated)Check(Read("direct")!=null,"Return to GPU failed");
            var hide=(System.Threading.Tasks.Task)Call("HideForCapture");
            Pump(470);
            Check(hide.IsCompleted && !pane.IsVisible && Read("direct")==null,"Capture hide did not release surface");
            Check((int)type.GetField("users",Any).GetValue(worker)==1,"Shared sampler stopped early");
            Check(other.IsVisible && (bool)bubble.GetField("revealed",Any).GetValue(other),"Sibling disappeared");
            pane.Show();Pump(520);
            Check((bool)Read("revealed"),"Re-show after capture hide");
            for(int i=0;i<5;i++){
                pane.Hide();Pump(18);pane.Show();Pump(40);
            }
            Pump(780);
            if(accelerated)Check(Read("direct")!=null,"No direct surface after re-show");
            Check(!(bool)Read("syncDirect"),"Dangling entrance animation");
            Check((D.Rectangle)Read("drawnBounds")== (D.Rectangle)Call("SurfacePixels"),"Stale frame after reopen");
        }finally{other.Close();Pump(370);}
        Console.WriteLine("PASS shared sampler, display reset, resize interruptions, policy switch, capture hide, rapid reshow");
    }
    static void VerifyRelease(Assembly assembly)
    {
        var t=assembly.GetType("Pisces.GlassCaptureThread");
        var current=t.GetField("current",Any);
        var instance=current.GetValue(null);
        if(instance!=null){
            Check((int)t.GetField("users",Any).GetValue(instance)==0,"Glass worker leaked");
            var dispatcher=(Dispatcher)t.GetField("Worker",Any).GetValue(instance);
            dispatcher.Invoke(new Action(delegate{
                var outputs=(System.Collections.IDictionary)t.GetField("duplications",Any).GetValue(instance);
                foreach(object sampler in outputs.Values){
                    var list=(System.Collections.IList)sampler.GetType().GetField("outputs",Any).GetValue(sampler);
                    foreach(object output in list)
                    foreach(string field in new[]{"Frame","Staging","Duplication"})
                        Check((IntPtr)output.GetType().GetField(field,Any).GetValue(output)==IntPtr.Zero,"Retained "+field);
                }
            }));
            Pump(3150);
            Check(current.GetValue(null)==null && dispatcher.HasShutdownFinished,"Worker did not expire");
        }
        Console.WriteLine("PASS capture released, worker retired");
    }
    [STAThread] static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        if(args[0]=="--pattern")return PatternHost(args);
        if(args[9]=="1")RenderOptions.ProcessRenderMode=RenderMode.SoftwareOnly;
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var assembly=Assembly.LoadFrom(args[0]);
        quality=assembly.GetType("Pisces.GlassQuality");
        bubble=assembly.GetType("Pisces.TranslationBubble");
        var mode=Enum.Parse(assembly.GetType("Pisces.GlassMode"),args[2]);
        var capture=Enum.Parse(assembly.GetType("Pisces.CaptureMode"),args[1]);
        quality.GetMethod("Configure",Any).Invoke(null,new[]{mode,capture});
        if(args[1]=="Auto")quality.GetMethod("RefreshViewers",Any).Invoke(null,null);
        int display=int.Parse(args[3]);
        images=args[5];
        var screen=display==0?Screen.PrimaryScreen:Screen.AllScreens[display-1];
        Console.WriteLine("Display {0} {1} {2} {3}",screen.DeviceName,screen.Bounds,args[1],args[2]);
        var background=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,
            ShowActivated=false,Topmost=true,Background=Pattern(false),Width=450,Height=300,WindowStartupLocation=WindowStartupLocation.Manual};
        try{
            var bounds=screen.WorkingArea;
            int w=Math.Min(1250,bounds.Width-32),h=Math.Min(885,bounds.Height-32);
            area=new D.Rectangle(bounds.Right-w-12,bounds.Bottom-h-12,w,h);
            var handle=new WindowInteropHelper(background).EnsureHandle();
            SetWindowPos(handle,new IntPtr(-1),area.Left,area.Top,w,h,0x10);
            background.Show();Pump(160);
            SetWindowPos(handle,new IntPtr(-1),area.Left,area.Top,w,h,0x10);
            Pump(170);
            var start=new D.Point(area.Left+64,area.Top+75);
            var total=Stopwatch.StartNew();
            pane=(Window)Activator.CreateInstance(bubble,new object[]{start,(Action)delegate{},null,null,null});
            Call("DisplayMessage","折射  Refraction");
            var watch=Stopwatch.StartNew();
            long visible=-1,rendered=-1,initialized=-1,loaded=-1;
            pane.IsVisibleChanged+=delegate {if(pane.IsVisible)visible=watch.ElapsedMilliseconds;};
            pane.SourceInitialized+=delegate {initialized=watch.ElapsedMilliseconds;};
            pane.ContentRendered+=delegate {rendered=watch.ElapsedMilliseconds;};
            pane.Loaded+=delegate {loaded=watch.ElapsedMilliseconds;};
            pane.Show();
            while(!(bool)Read("revealed") && watch.ElapsedMilliseconds<1800)Pump(8);
            Console.WriteLine("First reveal {0}ms total={1}ms init={2} visible={3} loaded={4} rendered={5}",
                watch.ElapsedMilliseconds,total.ElapsedMilliseconds,initialized,visible,loaded,rendered);
            Pump(490);
            Check((bool)Read("revealed"),"Did not reveal");
            Shot("small");
            Call("DisplayMessage","The light bends as it passes through the glass.\n光线穿过玻璃时会发生折射。\n\nA quiet surface, with fine detail along the rim.\n折射、色散和高光随背景变化。");
            Pump(640);
            Shot("light");
            bool glass=(bool)Read("transparency");
            Console.WriteLine("Capture={0} face={1} tone={2}",glass ? quality.GetField("Capture",Any).GetValue(null) : "off",Call("SurfacePixels"),Read("inkTone"));
            if(args[2]=="Off")Check(!glass && Read("glass")==null,"Off mode started a sampler");
            if(args[11]=="1")Check(Read("direct")!=null && Read("glassImage")==null,"Expected a GPU-only material");
            if((args[1]=="Compatible" || Environment.GetEnvironmentVariable("PISCES_GLASS_CPU")=="1") &&
                glass && bubble.GetField("direct",Any)!=null)
                Check(Read("direct")==null && Read("glassImage")!=null,"Expected the compatibility renderer");
            if(args[9]=="1" && bubble.GetField("direct",Any)!=null)Check(Read("direct")==null,"WPF software mode used GPU lens");
            if(glass)Check((double)Read("inkTone")<.1,"Light ink not settled");
            background.Background=Pattern(true);
            watch.Restart();
            while(glass && (double)Read("inkTone")<=0 && watch.ElapsedMilliseconds<1500)Pump(6);
            Console.WriteLine("Dark reaction {0}ms",watch.ElapsedMilliseconds);
            Pump(470);
            Shot("dark");
            if(glass)Check((double)Read("inkTone")>.9,"Dark ink not settled");
            if(glass && int.Parse(args[10])>0)Motion(background,int.Parse(args[10]),args[8]=="1");
            if(args[6]=="1"){
                Call("ToggleActions",(object)null);
                Pump(460);
                Check(((System.Windows.Controls.Primitives.Popup)Read("actionMenu")).IsOpen,"Toolbar did not open");
                var toolbar=(FrameworkElement)Read("actionBody");
                var menuArea=(D.Rectangle)Read("actionBounds");
                Check(toolbar.IsVisible && toolbar.Opacity>.95 && (bool)Read("actionRevealed"),"Invisible toolbar");
                Check(!menuArea.IsEmpty && screen.WorkingArea.Contains(menuArea),"Toolbar off screen");
                if(args[11]=="1")Check(Read("actionImage")!=null,"Missing toolbar material");
                Call("CloseActions");Pump(300);
                Check(Read("actionGlass")==null && Read("actionImage")==null,"Toolbar retained its renderer");
            }
            if(int.Parse(args[4])>0){
                if(args[7]=="1")Packets(int.Parse(args[4]));else Drag(int.Parse(args[4]));
            }
            if(glass)Check((D.Rectangle)Call("SurfacePixels")== (D.Rectangle)Read("drawnBounds"),"Stale position on drop");
            if(args[8]=="1" && glass)Flow(assembly,mode,capture,new D.Point(area.Left+area.Width/2,area.Top+area.Height/2));
            pane.Hide();Pump(150);pane.Show();Pump(690);
            Check((bool)Read("revealed"),"Did not reappear");
            Call("Dismiss");Pump(420);
            Check(!pane.IsVisible,"Exit did not settle");
            if(args[8]=="1")VerifyRelease(assembly);
            Console.WriteLine("PASS reveal, resize, theme, drag, hide and dispose");
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally{if(pane!=null && pane.IsVisible)pane.Close();background.Close();app.Shutdown();}
    }
}
