using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

static class ClipboardChecks
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateWindowStation(string name,uint flags,uint access,IntPtr attributes);
    [DllImport("user32.dll")] static extern bool SetProcessWindowStation(IntPtr station);
    [DllImport("user32.dll")] static extern IntPtr GetProcessWindowStation();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr CreateDesktop(string name,IntPtr device,IntPtr mode,uint flags,uint access,IntPtr attributes);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr desktop);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool GetUserObjectInformation(IntPtr h,int i,StringBuilder s,uint c,out uint n);
    [DllImport("user32.dll",EntryPoint="GetUserObjectInformationW")] static extern bool Flags(IntPtr h,int i,[Out]int[] flags,uint c,out uint n);
    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern int CountClipboardFormats();
    [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool CloseClipboard();
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    static IntPtr desktop,station;
    static MethodInfo copy,message;
    static uint lastWrite;
    const BindingFlags Static=BindingFlags.Static|BindingFlags.NonPublic;
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    static string Name(IntPtr h)
    {
        uint n;
        var s=new StringBuilder(512);
        Check(GetUserObjectInformation(h,2,s,1024,out n),"Cannot verify window station");
        return s.ToString();
    }
    static void Isolate()
    {
        // Clipboards belong to window stations, not to individual desktops.
        // Never run the tests on the interactive clipboard, even in CI.
        var original=GetProcessWindowStation();
        station=CreateWindowStation(null,0,0x37f,IntPtr.Zero);
        var flags=new int[3];uint n;
        Check(station!=IntPtr.Zero && Flags(station,1,flags,12,out n) && (flags[2]&1)==0 &&
            !Name(original).Equals(Name(station),StringComparison.OrdinalIgnoreCase) &&
            !Name(station).Equals("WinSta0",StringComparison.OrdinalIgnoreCase),"No isolated clipboard");
        Check(SetProcessWindowStation(station),"Cannot use noninteractive station");
        desktop=CreateDesktop("Test"+Guid.NewGuid().ToString("N"),IntPtr.Zero,IntPtr.Zero,0,0x1ff,IntPtr.Zero);
        Check(desktop!=IntPtr.Zero && SetThreadDesktop(desktop),"Cannot isolate desktop");
    }
    static Task Start(string text){return (Task)copy.Invoke(null,new object[]{text});}
    static void Expect(Task task,string expected)
    {
        Check(task.Wait(2500),"Copy timed out");
        var result=task.GetType().GetProperty("Result").GetValue(task,null);
        Check(result.ToString()==expected,"Expected "+expected+", got "+result);
        var feedback=(string)message.Invoke(null,new object[]{result,"译文已复制"});
        if(expected=="Copied"){
            lastWrite=GetClipboardSequenceNumber();
            Check(feedback=="译文已复制","Incorrect success feedback");
        }else if(expected=="Superseded")Check(feedback==null,"Stale feedback");
        else Check(feedback.Contains("占用")==(expected=="Busy"),"Incorrect failure reason");
    }
    static void WithReader(bool afterPublication,Action body)
    {
        uint before=GetClipboardSequenceNumber();
        bool opened=false;
        using(var ready=new ManualResetEvent(false))
        using(var release=new ManualResetEvent(false))
        {
            var reader=new Thread(delegate(){
                if(!SetThreadDesktop(desktop))return;
                if(afterPublication)ready.Set();
                var clock=Stopwatch.StartNew();
                while(clock.ElapsedMilliseconds<2000){
                    if((!afterPublication || GetClipboardSequenceNumber()!=before) && OpenClipboard(IntPtr.Zero)){
                        opened=true;
                        ready.Set();
                        release.WaitOne(3000);
                        CloseClipboard();
                        return;
                    }
                    Thread.SpinWait(100);
                }
            });
            reader.Start();
            try{Check(ready.WaitOne(2200),"Reader failed to start");body();}
            finally{release.Set();reader.Join();}
            Check(opened,"Reader did not acquire clipboard");
        }
    }
    static void Run(Assembly product)
    {
        copy=product.GetType("Pisces.LensWindow").GetMethod("CopyText",Static);
        message=product.GetType("Pisces.CopySelection").GetMethod("Message",Static);
        const string text="译文 / déjà vu\r\n第二行 🐟";
        Expect(Start(text),"Copied");
        Check(Clipboard.GetText()==text,"Unicode round trip");
        string large=text+new string('英',30000);
        WithReader(true,delegate{Expect(Start(large),"Copied");});
        Check(Clipboard.GetText()==large,"Post-publication reader lost clipboard data");
        Console.WriteLine("PASS Unicode, long text, competing reader immediately after publication");

        Task pending=null;
        WithReader(false,delegate{
            pending=Start("short lock");
            Check(!pending.IsCompleted,"UI blocked during contention");
        });
        Expect(pending,"Copied");
        WithReader(false,delegate{Expect(Start("busy"),"Busy");});
        Expect(Start("embedded\0null"),"Failed");
        Check(Clipboard.GetText()=="short lock","Failed copy destroyed previous text");
        Console.WriteLine("PASS nonblocking retry, real contention, invalid input and preserved data");

        Task next=null;
        WithReader(false,delegate{pending=Start("obsolete");next=Start("latest");});
        Expect(pending,"Superseded");Expect(next,"Copied");
        Check(Clipboard.GetText()=="latest","Delayed copy won");
        Console.WriteLine("PASS newest request wins and stale feedback is suppressed");
        TestBubble(product);
    }

    static void Pump(int delay)
    {
        var frame=new System.Windows.Threading.DispatcherFrame();
        var timer=new System.Windows.Threading.DispatcherTimer{Interval=TimeSpan.FromMilliseconds(delay)};
        timer.Tick+=delegate{timer.Stop();frame.Continue=false;};timer.Start();
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }
    static void TestBubble(Assembly product)
    {
        var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(app.Dispatcher));
        const BindingFlags Any=BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static|BindingFlags.Instance;
        var type=product.GetType("Pisces.TranslationBubble");
        product.GetType("Pisces.GlassQuality").GetMethod("Configure",Any).Invoke(null,new[]{
            Enum.Parse(product.GetType("Pisces.GlassMode"),"Off"),
            Enum.Parse(product.GetType("Pisces.CaptureMode"),"Compatible")
        });
        var callback=Delegate.CreateDelegate(typeof(Func<,>).MakeGenericType(typeof(string),copy.ReturnType),copy);
        var pane=(Window)Activator.CreateInstance(type,new object[]{new System.Drawing.Point(25,45),(Action)delegate{},callback,null,null});
        Func<string,object> read=name=>type.GetField(name,Any).GetValue(pane);
        try{
            type.GetMethod("DisplayMessage",Any).Invoke(pane,new object[]{"Clipboard fixture"});
            type.GetField("translationToCopy",Any).SetValue(pane,"整段译文");
            pane.Show();Pump(450);
            type.GetMethod("ToggleActions",Any).Invoke(pane,new object[]{callback});Pump(320);
            var button=(System.Windows.Controls.Button)read("copyAction");
            var meter=(System.Windows.Controls.TextBlock)read("meter");
            Check(button.IsEnabled && button.IsVisible,"Menu copy unavailable");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Pump(240);
            Check(meter.Text=="译文已复制" && Clipboard.GetText()=="整段译文","Menu copy: "+meter.Text);
            lastWrite=GetClipboardSequenceNumber();
            var action=type.GetMethod("CopyBubbleText",Any);
            action.Invoke(pane,new object[]{callback,"部分文字"});Pump(160);
            Check(meter.Text=="已复制选中文字" && Clipboard.GetText()=="部分文字","Selection copy: "+meter.Text);
            lastWrite=GetClipboardSequenceNumber();
            WithReader(false,delegate{
                var work=(Task)action.Invoke(pane,new object[]{callback,"blocked"});Pump(550);
                Check(work.IsCompleted,"Busy timeout");work.GetAwaiter().GetResult();
                Check(meter.Text.Contains("占用"),"Busy feedback: "+meter.Text);
            });
            Check(Clipboard.GetText()=="部分文字","Busy changed text");
            Console.WriteLine("PASS floating menu click, selected text and real busy feedback");
            Task pending=null;
            WithReader(false,delegate{pending=Start("delayed");});
            Clipboard.SetText("other writer");
            lastWrite=GetClipboardSequenceNumber();
            Pump(380);
            Expect(pending,"Superseded");
            Check(Clipboard.GetText()=="other writer","Retry overwrote newer clipboard data");
            Console.WriteLine("PASS clipboard changes outside Pisces cancel pending retries");
        }finally{pane.Close();app.Shutdown();}
    }
    static int Main(string[] args)
    {
        try{
            Isolate();
            Exception error=null;
            var sta=new Thread(delegate(){
                try{
                    Check(GetProcessWindowStation()==station && OpenClipboard(IntPtr.Zero),"Wrong station or busy");
                    try{Check(CountClipboardFormats()==0 && GetClipboardOwner()==IntPtr.Zero,"Nonempty clipboard, aborting");}
                    finally{CloseClipboard();}
                    try{Run(Assembly.LoadFrom(args[0]));}
                    finally{
                        if(lastWrite!=0 && GetProcessWindowStation()==station && OpenClipboard(IntPtr.Zero)){
                            try{if(GetClipboardSequenceNumber()==lastWrite)EmptyClipboard();}
                            finally{CloseClipboard();}
                        }
                    }
                }catch(Exception ex){error=ex;}
            });
            sta.SetApartmentState(ApartmentState.STA);
            sta.Start();sta.Join();
            if(error!=null)throw error;
            return 0;
        }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
    }
}
