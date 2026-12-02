using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pisces
{
    // waveOut consumes signed 16-bit mono PCM directly, including the first network packet.
    internal sealed class PcmPlayback : IDisposable
    {
        internal const int SampleRate=22050;
        const int BufferBytes=8192;
        const int Done=1;
        [StructLayout(LayoutKind.Sequential,Pack=2)]
        struct WaveFormat
        {
            public ushort format,channels;
            public uint rate,bytesPerSecond;
            public ushort align,bits,extra;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct WaveHeader
        {
            public IntPtr data;
            public uint length,recorded;
            public UIntPtr user;
            public uint flags,loops;
            public IntPtr next,reserved;
        }
        [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr handle,uint device,ref WaveFormat format,IntPtr callback,IntPtr instance,uint flags);
        [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr handle,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr handle,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr handle,IntPtr header,int size);
        [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr handle);
        [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr handle);
        static readonly int HeaderSize=Marshal.SizeOf(typeof(WaveHeader));
        static readonly int FlagsOffset=Marshal.OffsetOf(typeof(WaveHeader),"flags").ToInt32();
        static readonly int LengthOffset=Marshal.OffsetOf(typeof(WaveHeader),"length").ToInt32();

        readonly AutoResetEvent changed=new AutoResetEvent(false);
        readonly IntPtr[] headers=new IntPtr[6], buffers=new IntPtr[6];
        readonly bool[] prepared=new bool[6],queued=new bool[6];
        readonly WaitHandle[] signals;
        readonly CancellationToken cancel;
        IntPtr device;
        bool disposed;
        int nextSlot,carry=-1;

        public PcmPlayback(CancellationToken cancel)
        {
            this.cancel=cancel;
            signals=new WaitHandle[]{changed,cancel.WaitHandle};
            var format=new WaveFormat {format=1,channels=1,rate=SampleRate,bytesPerSecond=SampleRate*2,align=2,bits=16};
            try
            {
                Check(waveOutOpen(out device,UInt32.MaxValue,ref format,changed.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,0x50000));
                for(int i=0;i<headers.Length;i++)
                {
                    buffers[i]=Marshal.AllocHGlobal(BufferBytes);
                    headers[i]=Marshal.AllocHGlobal(HeaderSize);
                    Marshal.StructureToPtr(new WaveHeader{data=buffers[i],length=BufferBytes},headers[i],false);
                    Check(waveOutPrepareHeader(device,headers[i],HeaderSize));
                    prepared[i]=true;
                }
            }
            catch {Dispose();throw;}
        }
        static void Check(uint result)
        {
            if(result!=0)throw new InvalidOperationException("无法使用 Windows 音频输出设备（"+result+"）。");
        }
        void WaitForSlot(int slot)
        {
            cancel.ThrowIfCancellationRequested();
            while(queued[slot] && (Marshal.ReadInt32(headers[slot],FlagsOffset)&Done)==0)
                if(WaitHandle.WaitAny(signals)==1)cancel.ThrowIfCancellationRequested();
            queued[slot]=false;
        }
        public void Write(byte[] data,int count)
        {
            int offset=0;
            while(offset<count)
            {
                int prefix=carry<0 ? 0 : 1;
                int length=Math.Min(BufferBytes,count-offset+prefix)&~1;
                if(length==0){carry=data[offset];return;}
                int slot=nextSlot;
                WaitForSlot(slot);
                if(prefix!=0){Marshal.WriteByte(buffers[slot],(byte)carry);carry=-1;}
                Marshal.Copy(data,offset,IntPtr.Add(buffers[slot],prefix),length-prefix);
                Marshal.WriteInt32(headers[slot],LengthOffset,length);
                Check(waveOutWrite(device,headers[slot],HeaderSize));
                queued[slot]=true;
                nextSlot=(slot+1)%headers.Length;
                offset+=length-prefix;
            }
        }
        public void Drain()
        {
            if(carry>=0)throw new InvalidOperationException("百炼返回的音频不完整。");
            for(int i=0;i<headers.Length;i++)WaitForSlot(i);
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            if(device!=IntPtr.Zero)waveOutReset(device);
            for(int i=0;i<headers.Length;i++)
            {
                if(prepared[i] && waveOutUnprepareHeader(device,headers[i],HeaderSize)!=0)continue;
                if(headers[i]!=IntPtr.Zero)Marshal.FreeHGlobal(headers[i]);
                if(buffers[i]!=IntPtr.Zero)Marshal.FreeHGlobal(buffers[i]);
            }
            bool closed=device==IntPtr.Zero || waveOutClose(device)==0;
            if(closed)changed.Dispose();
        }
    }
}
