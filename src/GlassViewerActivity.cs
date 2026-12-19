using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Pisces
{
    // Resident servers are often started at login. Their names alone are not
    // evidence of a stream. Sample only aggregate output counters, never window
    // titles, command lines or network addresses. Always Compatible bypasses this.
    internal static class GlassViewerActivity
    {
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhOpenQuery(string source,IntPtr data,out IntPtr query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhAddEnglishCounter(IntPtr query,string path,IntPtr data,out IntPtr counter);
        [DllImport("pdh.dll")] static extern uint PdhCollectQueryData(IntPtr query);
        [DllImport("pdh.dll",CharSet=CharSet.Unicode)] static extern uint PdhGetRawCounterArray(IntPtr counter,ref uint bytes,out uint count,IntPtr buffer);
        [DllImport("pdh.dll")] static extern uint PdhCloseQuery(IntPtr query);
        [StructLayout(LayoutKind.Sequential)]
        struct Sample
        {
            public IntPtr Name;
            public uint Status,TimeLow,TimeHigh;
            public long Value,Second;
            public uint Multiple;
        }
        static long lastBytes=-1,lastTime,holdUntil;
        internal static long Measure(bool rustdesk,bool sunshine)
        {
            IntPtr query;
            if(PdhOpenQuery(null,IntPtr.Zero,out query)!=0)return -1;
            try{
                IntPtr a=IntPtr.Zero,b=IntPtr.Zero;
                if(rustdesk && PdhAddEnglishCounter(query,@"\Process(rustdesk*)\IO Write Bytes/sec",IntPtr.Zero,out a)!=0)return -1;
                if(sunshine && PdhAddEnglishCounter(query,@"\Process(sunshine*)\IO Write Bytes/sec",IntPtr.Zero,out b)!=0)return -1;
                if(PdhCollectQueryData(query)!=0)return -1;
                long first=Read(a),second=Read(b);
                return first<0 || second<0 ? -1 : first+second;
            }finally{PdhCloseQuery(query);}
        }
        static long Read(IntPtr counter)
        {
            if(counter==IntPtr.Zero)return 0;
            uint bytes=0,count;
            PdhGetRawCounterArray(counter,ref bytes,out count,IntPtr.Zero);
            if(bytes==0 || bytes>1024*1024)return -1;
            var buffer=Marshal.AllocHGlobal((int)bytes);
            try{
                if(PdhGetRawCounterArray(counter,ref bytes,out count,buffer)!=0)return -1;
                int size=Marshal.SizeOf(typeof(Sample));
                if(count==0 || count>bytes/size)return -1;
                long total=0;
                for(int i=0;i<count;i++){
                    var sample=(Sample)Marshal.PtrToStructure(IntPtr.Add(buffer,i*size),typeof(Sample));
                    if(sample.Status>1)return -1;
                    total+=sample.Value;
                }
                return total;
            }finally{Marshal.FreeHGlobal(buffer);}
        }
        internal static bool Active(bool rustdesk,bool sunshine)
        {
            if(!rustdesk && !sunshine){lastBytes=-1;holdUntil=0;return false;}
            try{
                long bytes=Measure(rustdesk,sunshine);
                long now=Stopwatch.GetTimestamp();
                if(bytes<0){lastBytes=-1;return true;} // unknown: protect remote visibility
                if(lastBytes<0 || now-lastTime>=Stopwatch.Frequency*10 || bytes<lastBytes){
                    // The watcher only runs with a popup open. On a cold start,
                    // take the second sample here instead of waiting a full poll.
                    lastTime=now;lastBytes=bytes;
                    bytes=Measure(rustdesk,sunshine);
                    now=Stopwatch.GetTimestamp();
                    if(bytes<0){lastBytes=-1;return true;}
                }
                if(lastBytes>=0 && now>lastTime && now-lastTime<Stopwatch.Frequency*10 &&
                    (bytes-lastBytes)*1.0*Stopwatch.Frequency/(now-lastTime)>16384)
                    holdUntil=now+Stopwatch.Frequency*15;
                lastTime=now;lastBytes=bytes;
                return now<holdUntil;
            }catch(DllNotFoundException){return true;}
            catch(EntryPointNotFoundException){return true;}
        }
    }
}
