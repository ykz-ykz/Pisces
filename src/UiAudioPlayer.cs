using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace Pisces
{
    // Short UI cues have their own shared-mode device. Never change the system
    // volume or stop the independent pronunciation and recording channels.
    internal static class UiAudioPlayer
    {
        const int Rate=48000, Channels=2, Voices=4, IdleMs=4000;
        // Feed a full 10 ms shared-mode period. With 8 ms writes, process
        // loopback showed repeated 2 ms holes at the start of short cues.
        const int Samples=Rate*Channels/100;
        static readonly object Gate=new object();
        static Session session;
        static bool disposed,offline;
        static int failureTime;

        internal static void Prepare(){Post(null,0);}
        internal static void Play(string id,double gain)
        {
            if(!String.IsNullOrEmpty(id) && gain>0)Post(id,(float)Math.Min(1,gain));
        }
        internal static void Stop()
        {
            lock(Gate){
                if(session==null)return;
                session.requests.Clear();
                session.stop=true;
                session.signal.Set();
            }
        }
        internal static void Dispose()
        {
            lock(Gate){
                disposed=true;
                if(session!=null)session.signal.Set();
            }
        }
        struct Cue
        {
            internal string Id;
            internal float Gain;
        }
        static void Post(string id,float gain)
        {
            lock(Gate){
                if(disposed)return;
                if(session==null){
                    // Retry on a future gesture, never on a timer.
                    if(offline && unchecked((uint)(Environment.TickCount-failureTime))<2000)return;
                    offline=false;
                    session=new Session();
                    try{
                        new Thread(session.Run){IsBackground=true,Name="Pisces UI audio"}.Start();
                    }catch{
                        session.signal.Dispose();session=null;
                        return;
                    }
                }
                if(id!=null){
                    var requests=session.requests;
                    if(requests.Count==Voices)requests.Dequeue();
                    requests.Enqueue(new Cue{Id=id,Gain=gain});
                }
                session.signal.Set();
            }
        }

        // The signal is shared by user actions and waveOut completion events.
        // Only this worker touches the device, cache or active audio buffers.
        sealed class Session
        {
            internal readonly AutoResetEvent signal=new AutoResetEvent(false);
            internal readonly Queue<Cue> requests=new Queue<Cue>(Voices);
            internal bool stop;

            internal void Run()
            {
                bool failed=false;
                try{
                    using(var device=new Output(signal)){
                        var mixer=new Mixer();
                        var batch=new Cue[Voices];
                        var cache=new Dictionary<string,short[]>();
                        while(true){
                            int count;
                            bool release;
                            lock(Gate){
                                if(disposed)return;
                                release=stop;stop=false;
                                count=requests.Count;
                                for(int i=0;i<count;i++)batch[i]=requests.Dequeue();
                            }
                            if(release)mixer.Release();
                            for(int i=0;i<count;i++){
                                short[] sound;
                                string id=batch[i].Id;
                                if(!cache.TryGetValue(id,out sound)){
                                    sound=Load(id);
                                    if(sound==null)continue;
                                    cache.Add(id,sound);
                                }
                                mixer.Start(sound,batch[i].Gain);
                            }
                            if(mixer.Active && device.Ready){
                                // A stop arriving while a resource was loading
                                // must also cancel that just-decoded cue.
                                lock(Gate){if(disposed)return;if(stop){mixer.Clear();continue;}}
                                device.Write(mixer.Render());
                                continue;
                            }
                            bool pending=mixer.Active || device.Busy;
                            if(signal.WaitOne(pending?1500:IdleMs))continue;
                            if(pending){failed=true;return;} // disconnected or unresponsive device
                            lock(Gate){
                                if(requests.Count!=0)continue;
                                session=null;
                                return;
                            }
                        }
                    }
                }catch(Exception){
                    // Missing driver or loss of an endpoint must not affect the UI.
                    failed=true;
                }finally{
                    lock(Gate){
                        if(session==this){
                            session=null;offline=failed;
                            if(failed)failureTime=Environment.TickCount;
                        }
                    }
                    signal.Dispose();
                }
            }
        }

        static short[] Load(string id)
        {
            using(var source=typeof(UiAudioPlayer).Assembly.GetManifestResourceStream("Pisces.UIAudio."+id+".wav")){
                if(source==null || source.Length<44)return null;
                using(var read=new BinaryReader(source)){
                    if(read.ReadUInt32()!=0x46464952)return null; // RIFF
                    long end=8L+read.ReadUInt32();
                    if(end>source.Length || read.ReadUInt32()!=0x45564157)return null; // WAVE
                    bool pcm=false;
                    while(source.Position+8<=end){
                        uint tag=read.ReadUInt32(),size=read.ReadUInt32();
                        long next=source.Position+size+(size&1);
                        if(next>end)return null;
                        if(tag==0x20746D66){ // fmt
                            pcm=size>=16 && read.ReadUInt16()==1 && read.ReadUInt16()==Channels &&
                                read.ReadUInt32()==Rate && read.ReadUInt32()==Rate*4 &&
                                read.ReadUInt16()==4 && read.ReadUInt16()==16;
                        }else if(tag==0x61746164){ // data
                            if(!pcm || size==0 || size%4!=0 || size>Rate*4*10)return null;
                            var samples=new short[size/2];
                            Buffer.BlockCopy(read.ReadBytes((int)size),0,samples,0,(int)size);
                            return samples;
                        }
                        source.Position=next;
                    }
                    return null;
                }
            }
        }

        // Saturate only after mixing. Release stopped or stolen voices over
        // 3 ms, retaining the same gain envelope on left and right samples.
        sealed class Mixer
        {
            struct Voice
            {
                internal short[] Pcm;
                internal int Offset;
                internal float Gain;
            }
            readonly List<Voice> active=new List<Voice>(Voices);
            readonly float[] sum=new float[Samples];
            readonly short[] block=new short[Samples];
            bool tail;
            internal bool Active {get{return active.Count!=0 || tail;}}
            internal void Start(short[] sound,float gain)
            {
                if(active.Count==Voices)Retire();
                active.Add(new Voice{Pcm=sound,Gain=gain});
            }
            void Retire()
            {
                var v=active[0];active.RemoveAt(0);
                // A voice that has not reached the device needs no fade.
                if(v.Offset==0)return;
                int n=Math.Min(Rate*Channels*3/1000,v.Pcm.Length-v.Offset);
                for(int i=0;i<n;i+=2){
                    float gain=v.Gain*(n-2-i)/n;
                    sum[i]+=v.Pcm[v.Offset+i]*gain;
                    sum[i+1]+=v.Pcm[v.Offset+i+1]*gain;
                }
                tail=true;
            }
            internal void Release(){while(active.Count>0)Retire();}
            internal void Clear(){active.Clear();Array.Clear(sum,0,Samples);tail=false;}
            internal short[] Render()
            {
                for(int k=active.Count-1;k>=0;k--){
                    var v=active[k];
                    int n=Math.Min(Samples,v.Pcm.Length-v.Offset);
                    for(int i=0;i<n;i++)sum[i]+=v.Pcm[v.Offset+i]*v.Gain;
                    v.Offset+=n;
                    if(v.Offset==v.Pcm.Length)active.RemoveAt(k);
                    else active[k]=v;
                }
                for(int i=0;i<Samples;i++){
                    float value=sum[i];
                    block[i]=(short)(value>32767?32767:value< -32768?-32768:value);
                    sum[i]=0;
                }
                tail=false;
                return block;
            }
        }

        sealed class Output : IDisposable
        {
            [StructLayout(LayoutKind.Sequential,Pack=2)]
            struct Format
            {
                public ushort kind,channels;
                public uint rate,bytesPerSecond;
                public ushort align,bits,extra;
            }
            [StructLayout(LayoutKind.Sequential)]
            struct Header
            {
                public IntPtr data;
                public uint length,recorded;
                public UIntPtr user;
                public uint flags,loops;
                public IntPtr next,reserved;
            }
            [DllImport("winmm.dll")] static extern uint waveOutOpen(out IntPtr handle,uint device,ref Format format,IntPtr callback,IntPtr instance,uint flags);
            [DllImport("winmm.dll")] static extern uint waveOutPrepareHeader(IntPtr handle,IntPtr header,int size);
            [DllImport("winmm.dll")] static extern uint waveOutWrite(IntPtr handle,IntPtr header,int size);
            [DllImport("winmm.dll")] static extern uint waveOutUnprepareHeader(IntPtr handle,IntPtr header,int size);
            [DllImport("winmm.dll")] static extern uint waveOutReset(IntPtr handle);
            [DllImport("winmm.dll")] static extern uint waveOutClose(IntPtr handle);
            static readonly int Size=Marshal.SizeOf(typeof(Header));
            static readonly int Flags=Marshal.OffsetOf(typeof(Header),"flags").ToInt32();
            // Allow two 30 ms callback batches during a busy WPF transition.
            // Idle devices still queue nothing, so first contact isn't delayed.
            const int Buffers=6;
            readonly IntPtr[] headers=new IntPtr[Buffers];
            IntPtr handle;
            int next,prepared;

            internal Output(AutoResetEvent signal)
            {
                var format=new Format{kind=1,channels=Channels,rate=Rate,bytesPerSecond=Rate*4,align=4,bits=16};
                Check(waveOutOpen(out handle,UInt32.MaxValue,ref format,signal.SafeWaitHandle.DangerousGetHandle(),IntPtr.Zero,0x50000));
                try{
                    for(int i=0;i<Buffers;i++){
                        var header=headers[i]=Marshal.AllocHGlobal(Size+Samples*2);
                        Marshal.StructureToPtr(new Header{data=IntPtr.Add(header,Size),length=Samples*2},header,false);
                        Check(waveOutPrepareHeader(handle,header,Size));
                        prepared++;
                    }
                }catch{Dispose();throw;}
            }
            static void Check(uint result){if(result!=0)throw new InvalidOperationException("waveOut: "+result);}
            static bool InQueue(IntPtr header){return (Marshal.ReadInt32(header,Flags)&0x10)!=0;}
            internal bool Ready {get{return !InQueue(headers[next]);}}
            internal bool Busy {get{foreach(var h in headers)if(InQueue(h))return true;return false;}}
            internal void Write(short[] block)
            {
                var header=headers[next];
                Marshal.Copy(block,0,IntPtr.Add(header,Size),Samples);
                Check(waveOutWrite(handle,header,Size));
                next=(next+1)%Buffers;
            }
            public void Dispose()
            {
                if(handle==IntPtr.Zero)return;
                waveOutReset(handle);
                for(int i=0;i<Buffers;i++){
                    if(i<prepared && waveOutUnprepareHeader(handle,headers[i],Size)!=0)continue;
                    if(headers[i]!=IntPtr.Zero)Marshal.FreeHGlobal(headers[i]);
                }
                waveOutClose(handle);handle=IntPtr.Zero;
            }
        }
    }
}
