using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

// A real Windows text provider that exposes its selection after a cold lookup.
// The text is already selected when the first request reaches the provider.
public static class SelectionChecks
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();
    sealed class Field : TextBox
    {
        internal Action OnProbe;
        internal bool Ready;
        internal int Probes;
        protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        sealed class Peer : TextBoxAutomationPeer
        {
            readonly Field field;
            internal Peer(Field field) : base(field) { this.field=field; }
            public override object GetPattern(PatternInterface pattern)
            {
                if(pattern==PatternInterface.Text)
                {
                    field.Probes++;
                    var first=field.OnProbe;
                    field.OnProbe=null;
                    if(first!=null)first();
                    if(!field.Ready)return null;
                }
                return base.GetPattern(pattern);
            }
        }
    }
    static void Require(bool condition,string message)
    {
        if(!condition)throw new InvalidOperationException(message);
    }
    static async Task Check(Window window,Field field,PasswordBox password,MethodInfo method)
    {
        var handle=new WindowInteropHelper(window).Handle;
        field.Focus();
        field.Select(3,9);
        await Task.Delay(100);
        Require(window.IsActive && field.IsKeyboardFocused && GetForegroundWindow()==handle,
            "Selection fixture needs the foreground");
        var point=field.PointToScreen(new Point(15,10));
        var cursor=new System.Drawing.Point((int)point.X,(int)point.Y);
        Func<CancellationToken,Task<object>> read=token=>Task.Run(()=>method.Invoke(null,
            new object[]{handle,cursor,false,token,true,true}));
        var none=CancellationToken.None;
        field.Probes=0;
        field.OnProbe=async delegate {await Task.Delay(130);field.Ready=true;};
        var result=await read(none);
        Require(result!=null && field.Probes>1,"First gesture lost the delayed selection after "+field.Probes+" probes");
        Func<string,string> value=name=>(string)result.GetType().GetField(name).GetValue(result);
        Require(value("Selection")=="incentive" && value("Before").Contains("An") &&
            value("After").Contains("helps"),"Selection or context was lost");
        Require(await read(none)!=null,"Warm selection");
        field.Select(0,0);
        Require(await read(none)==null,"Empty caret became a selection");
        field.Select(3,9);
        field.Ready=false;
        using(var stop=new CancellationTokenSource())
        {
            field.OnProbe=delegate {stop.Cancel();};
            Require(await read(stop.Token)==null && stop.IsCancellationRequested,"Cancellation during lookup");
        }
        field.Ready=true;
        password.Focus();
        Require(password.IsKeyboardFocused && await read(none)==null,"Password focus must block the cursor fallback");
        field.Focus();
        field.Select(3,9);
        field.Ready=false;
        field.OnProbe=delegate {window.Dispatcher.BeginInvoke(new Action(()=>window.Hide()));};
        Require(await read(none)==null && !window.IsVisible,"Switched window returned stale text");
    }
    public static void Run(string path)
    {
        var method=Assembly.LoadFrom(path).GetType("Pisces.SelectionCapture",true)
            .GetMethod("ReadForHotkey",BindingFlags.Static|BindingFlags.NonPublic);
        var field=new Field {Text="An incentive helps.",Height=32};
        var password=new PasswordBox {Height=30};
        var panel=new StackPanel();
        panel.Children.Add(field);
        panel.Children.Add(password);
        var window=new Window {Title="Pisces selection test",Width=340,Height=120,Content=panel};
        var frame=new DispatcherFrame();
        try
        {
            window.Show();
            window.Activate();
            Task task=null;
            window.Dispatcher.BeginInvoke(new Action(delegate {
                task=Check(window,field,password,method);
                task.GetAwaiter().OnCompleted(()=>frame.Continue=false);
            }));
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
            Console.WriteLine("PASS delayed selection, context, warm read, empty caret, cancellation, password and focus loss");
        }
        finally {window.Close();}
    }
}
