using System;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using Pisces;

static class UiAudioPlayerChecks
{
    const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    static readonly Type Player=typeof(UiAudioPlayer);
    static object State(string name)
    {
        lock(Player.GetField("Gate",Hidden).GetValue(null))
            return Player.GetField(name,Hidden).GetValue(null);
    }
    static object Create(string type,params object[] args)
    {
        return Activator.CreateInstance(Player.GetNestedType(type,Hidden),Hidden|BindingFlags.Public,null,args,null);
    }
    static object Invoke(object instance,string method,params object[] args)
    {
        return instance.GetType().GetMethod(method,Hidden).Invoke(instance,args);
    }
    static void Check(bool test,string reason)
    {
        if(!test)throw new Exception(reason);
    }
    static short[] Parse(string id)
    {
        return (short[])Player.GetMethod("Load",Hidden).Invoke(null,new object[]{id});
    }
    static void CheckMixer()
    {
        Check(Parse("silence").Length==96000 && Parse("wrong")==null && Parse("missing")==null,"PCM and RIFF padding");
        var mixer=Create("Mixer");
        var samples=new short[96000];
        for(int i=0;i<samples.Length;i+=2){samples[i]=20000;samples[i+1]=-20000;}
        Invoke(mixer,"Start",samples,.5f);
        Invoke(mixer,"Start",samples,.25f);
        var block=(short[])Invoke(mixer,"Render");
        Check(block[0]==15000 && block[1]==-15000,"per-voice gains and channel order");
        Invoke(mixer,"Release");
        block=(short[])Invoke(mixer,"Render");
        Check(block[0]>14000 && block[0]>block[80] && block[80]>block[160] &&
            block[160]>0 && block[300]==0 && !(bool)Invoke(mixer,"get_Active"),"release envelope");
        for(int i=0;i<15;i++)Invoke(mixer,"Start",samples,.125f);
        block=(short[])Invoke(mixer,"Render");
        Check(block[0]==10000 && block[1]==-10000,"polyphony bound");
        Invoke(mixer,"Clear");
        for(int i=0;i<4;i++)Invoke(mixer,"Start",samples,1f);
        block=(short[])Invoke(mixer,"Render");
        Check(block[0]==32767 && block[1]==-32768,"saturation");
        Invoke(mixer,"Clear");
        Invoke(mixer,"Start",new short[]{120,-120},1f);
        block=(short[])Invoke(mixer,"Render");
        Check(block[0]==120 && block[1]==-120 && block[2]==0 && block[block.Length-1]==0,"no stale samples");
        Console.WriteLine("PASS WAV validation, mix, gain, saturation, voice limit, release and short tail");
    }
    static void Failure()
    {
        UiAudioPlayer.Play("silence",1);
        Check(SpinWait.SpinUntil(()=>State("session")==null,1500) && (bool)State("offline"),"missing device");
        for(int i=0;i<2500;i++)UiAudioPlayer.Play("silence",1);
        Check(State("session")==null,"retry suppressed");
        int stamp=(int)State("failureTime");
        Thread.Sleep(2050);
        UiAudioPlayer.Prepare();
        Check(SpinWait.SpinUntil(()=>(int)State("failureTime")!=stamp,1500),"retry on next gesture");
        Console.WriteLine("PASS missing endpoint, failure backoff and retry");
    }
    static void SilentPlayback()
    {
        using(var events=new AutoResetEvent(false))
        using(var output=(IDisposable)Create("Output",events)){
            var watch=Stopwatch.StartNew();
            var blank=(short[])Invoke(Create("Mixer"),"Render");
            Check(blank.Length==960,"expected one 10 ms stereo period");
            for(int i=0;i<200;i++){
                while(!(bool)Invoke(output,"get_Ready"))Check(events.WaitOne(1000),"driver queue stalled");
                Invoke(output,"Write",blank);
            }
            while((bool)Invoke(output,"get_Busy"))Check(events.WaitOne(1000),"driver drain stalled");
            Check(watch.ElapsedMilliseconds>1880 && watch.ElapsedMilliseconds<2450,"driver lost or starved audio blocks");
            Console.WriteLine("PASS 2000 ms silent stereo stream, device drained in "+watch.ElapsedMilliseconds+" ms");
        }
        UiAudioPlayer.Play("silence",0);
        UiAudioPlayer.Play("silence",Double.NaN);
        Check(State("session")==null,"invalid gain opened a device");
        UiAudioPlayer.Prepare();
        var session=State("session");
        UiAudioPlayer.Play("missing",1);UiAudioPlayer.Play("wrong",1);
        UiAudioPlayer.Play("silence",1);
        Thread.Sleep(120);
        var timer=Stopwatch.StartNew();
        for(int i=0;i<10000;i++){
            UiAudioPlayer.Play("silence",.2);
            if(i%13==0)UiAudioPlayer.Stop();
        }
        long ms=timer.ElapsedMilliseconds;
        UiAudioPlayer.Play("silence",1);
        Thread.Sleep(130);
        Check(session!=null && session==State("session"),"session reuse");
        UiAudioPlayer.Stop();
        Check(SpinWait.SpinUntil(()=>State("session")==null,4650) && !(bool)State("offline"),"idle device release");
        Console.WriteLine("PASS 10000 posts in "+ms+" ms, stop and idle cleanup");
        UiAudioPlayer.Play("silence",1);
        Thread.Sleep(150);
        Check(State("session")!=null,"device did not reopen");
        UiAudioPlayer.Dispose();
        Check(SpinWait.SpinUntil(()=>State("session")==null,900),"shutdown");
        UiAudioPlayer.Play("silence",1);
        Check(State("session")==null,"post-shutdown cue");
        Console.WriteLine("PASS wake, dispose during playback and shutdown guard");
    }
    static int Main(string[] args)
    {
        try{
            if(args[0]=="offline")Failure();
            else if(args[0]=="hardware")SilentPlayback();
            else CheckMixer();
            return 0;
        }catch(Exception ex){
            Console.Error.WriteLine(ex);return 1;
        }finally{UiAudioPlayer.Dispose();}
    }
}
