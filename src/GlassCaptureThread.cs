using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Pisces
{
    // Visible bubbles share one worker and one cache of the windows beneath them.
    internal sealed class GlassCaptureThread
    {
        static readonly object gate=new object();
        static GlassCaptureThread current;
        int users;
        internal readonly Dispatcher Worker;
        internal readonly WindowBackdrop Windows=new WindowBackdrop();

        GlassCaptureThread()
        {
            var started=new TaskCompletionSource<Dispatcher>();
            var thread=new Thread(delegate() {
                started.SetResult(Dispatcher.CurrentDispatcher);
                Dispatcher.Run();
            }) { IsBackground=true,Name="Pisces glass" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Worker=started.Task.GetAwaiter().GetResult();
        }
        internal static GlassCaptureThread Acquire()
        {
            lock(gate)
            {
                if(current==null)current=new GlassCaptureThread();
                current.users++;
                return current;
            }
        }
        internal void Release()
        {
            Worker.BeginInvoke(new Action(delegate {
                lock(gate)
                {
                    if(--users==0)
                    {
                        Windows.Reset();
                        current=null;
                        Worker.BeginInvokeShutdown(DispatcherPriority.Background);
                    }
                }
            }));
        }
    }
}
