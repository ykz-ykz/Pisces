using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pisces
{
    // Single owner for the device and its buffers. Only completed headers are inspected;
    // the UI signals finish/cancel without touching memory still owned by the driver.
    internal sealed class PracticeRecorder : IDisposable
    {
        internal const int MaxSeconds=45;
        const int Rate=16000, Capacity=Rate*2*MaxSeconds, ChunkBytes=Rate*2/10, BufferCount=8;
        const uint CallbackEvent=0x50000,HeaderDone=1;
        [StructLayout(LayoutKind.Sequential,Pack=2)]
        struct Format { public ushort pcm,channels; public uint rate,bytesPerSecond; public ushort align,bits,extra; }
        [StructLayout(LayoutKind.Sequential)]
        struct Header
        {
            public IntPtr data; public uint length,recorded; public UIntPtr user;
            public uint flags,loops; public IntPtr next,reserved;
        }
        [DllImport("winmm.dll")] static extern uint waveInOpen(out IntPtr device,uint id,ref Format format,IntPtr cb,IntPtr user,uint flags);
        [DllImport("winmm.dll")] static extern uint waveInPrepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern uint waveInAddBuffer(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern uint waveInStart(IntPtr device);
        [DllImport("winmm.dll")] static extern uint waveInReset(IntPtr device);
        [DllImport("winmm.dll")] static extern uint waveInUnprepareHeader(IntPtr device,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern uint waveInClose(IntPtr device);
        static readonly int HeaderSize=Marshal.SizeOf(typeof(Header));
        readonly AutoResetEvent available=new AutoResetEvent(false);
        readonly IntPtr[] headers=new IntPtr[BufferCount],blocks=new IntPtr[BufferCount];
        readonly SpeechEndpoint endpoint=new SpeechEndpoint();
        readonly byte[] chunk=new byte[ChunkBytes];
        readonly MemoryStream samples=new MemoryStream();
        IntPtr device;
        int prepared,next,queued;
        bool reset;

        internal static byte[] Capture(CancellationToken finish,CancellationToken cancel,Action ready)
        {
            cancel.ThrowIfCancellationRequested();
            using(UiSound.Quiet())
            using(var recorder=new PracticeRecorder())
            {
                recorder.Open(cancel);
                cancel.ThrowIfCancellationRequested();
                ready();
                return recorder.Read(finish,cancel);
            }
        }
        void Open(CancellationToken cancel)
        {
            var format=new Format {pcm=1,channels=1,rate=Rate,bytesPerSecond=Rate*2,align=2,bits=16};
            Check(waveInOpen(out device,UInt32.MaxValue,ref format,available.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,CallbackEvent));
            cancel.ThrowIfCancellationRequested();
            for(int i=0;i<BufferCount;i++)
            {
                blocks[i]=Marshal.AllocHGlobal(ChunkBytes);headers[i]=Marshal.AllocHGlobal(HeaderSize);
                Marshal.StructureToPtr(new Header{data=blocks[i],length=ChunkBytes},headers[i],false);
                Check(waveInPrepareHeader(device,headers[i],HeaderSize));prepared++;
                Check(waveInAddBuffer(device,headers[i],HeaderSize));queued++;
            }
            cancel.ThrowIfCancellationRequested();
            Check(waveInStart(device));
        }
        static void Check(uint code)
        {
            if(code!=0)throw new InvalidOperationException("无法使用麦克风，请检查默认输入设备和 Windows 麦克风权限。");
        }
        byte[] Read(CancellationToken finish,CancellationToken cancel)
        {
            var clock=Stopwatch.StartNew();
            var signals=new[]{cancel.WaitHandle,finish.WaitHandle,available};
            while(!endpoint.Finished && samples.Length<Capacity)
            {
                cancel.ThrowIfCancellationRequested();
                if(finish.IsCancellationRequested)break;
                int limit=endpoint.HeardSpeech ? MaxSeconds*1000 : SpeechEndpoint.StartTimeoutMs;
                int left=limit-(int)clock.ElapsedMilliseconds;
                if(left<=0 || WaitHandle.WaitAny(signals,left)==WaitHandle.WaitTimeout)break;
                if(!cancel.IsCancellationRequested && !finish.IsCancellationRequested)Drain(true);
            }
            cancel.ThrowIfCancellationRequested();
            Check(waveInReset(device));reset=true;
            Drain(false); // Includes the partial final chunk when the user stops early.
            return endpoint.HeardSpeech ? samples.ToArray() : new byte[0];
        }
        void Drain(bool recycle)
        {
            while(queued>0 && samples.Length<Capacity && !endpoint.Finished)
            {
                var ptr=headers[next];
                var header=(Header)Marshal.PtrToStructure(ptr,typeof(Header));
                if((header.flags & HeaderDone)==0)break;
                int count=(int)Math.Min(Math.Min(header.recorded,ChunkBytes),Capacity-samples.Length)&~1;
                Marshal.Copy(header.data,chunk,0,count);
                samples.Write(chunk,0,count);
                endpoint.Observe(chunk,count);
                next=(next+1)%BufferCount;queued--;
                if(recycle && !endpoint.Finished && samples.Length<Capacity)
                {
                    Check(waveInAddBuffer(device,ptr,HeaderSize));queued++;
                }
            }
        }
        public void Dispose()
        {
            if(device!=IntPtr.Zero && !reset)waveInReset(device);
            for(int i=0;i<BufferCount;i++)
            {
                if(i<prepared && waveInUnprepareHeader(device,headers[i],HeaderSize)!=0)continue;
                if(headers[i]!=IntPtr.Zero)Marshal.FreeHGlobal(headers[i]);
                if(blocks[i]!=IntPtr.Zero)Marshal.FreeHGlobal(blocks[i]);
            }
            bool closed=device==IntPtr.Zero || waveInClose(device)==0;
            if(closed)available.Dispose();
            samples.Dispose();
        }
    }

    // 10 ms frames, AC energy, a tracked noise floor and separate speech/silence thresholds.
    internal sealed class SpeechEndpoint
    {
        internal const int StartTimeoutMs=6000,EndSilenceMs=1200;
        const int FrameSamples=160;
        int samplesInFrame,frames,onset,quiet;
        double sum,squares,noise=24;
        bool calibrated;
        internal bool HeardSpeech {get;private set;}
        internal bool Finished {get;private set;}

        internal void Observe(byte[] pcm,int count)
        {
            for(int i=0;i+1<count && !Finished;i+=2)
            {
                double sample=(short)(pcm[i]|pcm[i+1]<<8);
                sum+=sample;squares+=sample*sample;
                if(++samplesInFrame<FrameSamples)continue;
                double rms=Math.Sqrt(Math.Max(0,(squares-sum*sum/FrameSamples)/FrameSamples));
                sum=squares=0;samplesInFrame=0;
                frames++;
                // Some microphones deliver digital zeroes before their real noise floor.
                if(!calibrated && rms>12){noise=Math.Max(24,Math.Min(rms,320));calibrated=true;}
                double threshold=Math.Max(HeardSpeech ? 45 : 65,noise*(HeardSpeech ? 1.65 : 2.3));
                if(rms<=threshold)
                    noise=Math.Max(24,noise+(rms-noise)*(rms<noise ? .25 : .015));
                if(!HeardSpeech)
                {
                    onset=rms>threshold ? onset+1 : Math.Max(0,onset-2);
                    HeardSpeech=onset>=6;
                    Finished=!HeardSpeech && frames*10>=StartTimeoutMs;
                }
                else
                {
                    quiet=rms>threshold ? 0 : quiet+1;
                    Finished=quiet*10>=EndSilenceMs;
                }
            }
        }
    }
}
