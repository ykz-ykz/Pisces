using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Pisces
{
    // Keep all native magnifiers and their process-wide runtime on the same STA.
    internal sealed class GlassCaptureThread
    {
        static readonly object gate=new object();
        static GlassCaptureThread current;
        int users;
        internal readonly Dispatcher Worker;
        internal readonly WindowBackdrop Windows=new WindowBackdrop();
        internal readonly IdleBackdropBatch Idle;
        internal bool HasPeers { get { return Volatile.Read(ref users)>1; } }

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
            Idle=new IdleBackdropBatch(Dispatcher.CurrentDispatcher,Worker,Windows);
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
        internal void Release(Action cleanup)
        {
            Worker.BeginInvoke(new Action(delegate {
                try {cleanup();}
                finally
                {
                    lock(gate)
                    {
                        if(--users<=1)Idle.ReleaseBuffer();
                        if(users==0)
                        {
                            Windows.Reset();
                            current=null;
                            Worker.BeginInvokeShutdown(DispatcherPriority.Background);
                        }
                    }
                }
            }));
        }
    }
}
