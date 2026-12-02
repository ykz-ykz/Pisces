using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal static class PronunciationPractice
    {
        static readonly SemaphoreSlim gate=new SemaphoreSlim(1,1);
        static readonly Timer idle=new Timer(delegate { ReleaseIdle(); },null,Timeout.Infinite,Timeout.Infinite);
        static Process worker;
        static Stream input;
        static long lastUse;

        internal static string EnglishText(Reading source)
        {
            if(source==null || source.Result==null)return null;
            var direction=(source.Result.direction??"").Split('-');
            if(direction.Length!=2)return null;
            string text=direction[1]=="en" ? source.Result.Plain : direction[0]=="en" ? source.Selection : null;
            return String.IsNullOrWhiteSpace(text) || !Regex.IsMatch(text,"[A-Za-z]") ? null : text.Trim();
        }

        internal static string ChosenIpa(Reading source,string text)
        {
            string ipa=source.SecondLanguage=="en" && source.StudyText!=null && source.StudyText.Trim()==text ? source.Result.ipa : null;
            return ipa!=null && Regex.IsMatch(ipa,@"^/[^/,\r\n]{1,180}/$") ? ipa : null;
        }

        internal static bool IsCompact(string text)
        {
            return LanguageRouting.DictionaryTerm(text,"en")!=null ||
                (LanguageRouting.ShortTerm(text,"en") && !Regex.IsMatch(text.TrimEnd(),@"[.!?]$"));
        }

        internal static ArraySegment<byte> SpeechSegment(byte[] pcm)
        {
            // Trim only the ends. Keep a margin for soft consonants and preserve pauses between words.
            const int frameBytes=320,marginBytes=frameBytes*18;
            int signalStart=0,signalEnd=pcm.Length&~1;
            if(signalEnd<3200)return default(ArraySegment<byte>);
            // Muted endpoints can yield digital zeros for seconds. Anchor analysis to the actual signal
            // so holding the mouse longer cannot shift the acoustic model's 10 ms frame grid.
            while(signalStart<signalEnd && (pcm[signalStart]|pcm[signalStart+1])==0)signalStart+=2;
            while(signalEnd>signalStart && (pcm[signalEnd-2]|pcm[signalEnd-1])==0)signalEnd-=2;
            int voiced=0,first=-1,end=0;
            for(int i=signalStart;i<signalEnd;i+=frameBytes)
            {
                int samples=Math.Min(frameBytes,signalEnd-i)/2;
                double sum=0,squares=0;
                for(int j=i;j<i+samples*2;j+=2)
                {
                    double sample=(short)(pcm[j]|pcm[j+1]<<8);
                    sum+=sample;squares+=sample*sample;
                }
                double variance=(squares-sum*sum/samples)/samples;
                if(variance>24*24)
                {
                    if(first<0)first=i;
                    end=i+samples*2;
                    if(variance>60*60)voiced+=samples;
                }
            }
            if(voiced<960)return default(ArraySegment<byte>);
            int start=Math.Max(signalStart,first-marginBytes);
            int limit=Math.Min(signalEnd,end+marginBytes);
            if(limit-start<3200)
            {
                int missingSamples=(3200-(limit-start))/2;
                start=Math.Max(0,start-(missingSamples/2)*2);
                limit=Math.Min(pcm.Length&~1,start+3200);
                start=limit-3200;
            }
            return new ArraySegment<byte>(pcm,start,limit-start);
        }

        internal static async Task<Feedback> Score(string text,string ipa,string readings,byte[] pcm,Action<string> status,CancellationToken token)
        {
            var speech=SpeechSegment(pcm);
            if(speech.Count==0)return new Feedback {error="short"};
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                idle.Change(Timeout.Infinite,Timeout.Infinite);
                string dir=await PracticeRuntime.Prepare(PracticeRuntime.Root,status,token).ConfigureAwait(false);
                status("正在本机评分…");
                return await Task.Run(()=>Exchange(dir,text,ipa,readings,speech,token),token).ConfigureAwait(false);
            }
            finally
            {
                lastUse=Stopwatch.GetTimestamp();
                idle.Change(45000,Timeout.Infinite);
                gate.Release();
            }
        }

        internal static Feedback Exchange(string dir,string text,string ipa,string readings,ArraySegment<byte> pcm,CancellationToken token)
        {
            if(worker==null || worker.HasExited)
            {
                CloseWorker();
                var start=new ProcessStartInfo(Path.Combine(dir,"python.exe"),"-B -X utf8 practice_worker.py") {
                    WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true };
                worker=Process.Start(start);
                worker.BeginErrorReadLine();
                input=worker.StandardInput.BaseStream;
            }
            var current=worker;
            using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(90));
                try
                {
                    using(deadline.Token.Register(delegate { KillWorker(current); }))
                    {
                        var json=new JavaScriptSerializer();
                        if(readings!=null && readings.Length>4096)readings=readings.Substring(0,4096);
                        var header=Encoding.UTF8.GetBytes(json.Serialize(new {text=text,ipa=ipa,readings=readings,
                            compact=IsCompact(text),pcm_bytes=pcm.Count})+"\n");
                        input.Write(header,0,header.Length);
                        input.Write(pcm.Array,pcm.Offset,pcm.Count);
                        input.Flush();
                        string line=current.StandardOutput.ReadLine();
                        if(line==null)throw new IOException("评测引擎已退出，请重试。");
                        var result=json.Deserialize<Feedback>(line);
                        if(result==null)throw new IOException("评测引擎返回了空结果，请重试。");
                        return result;
                    }
                }
                catch
                {
                    CloseWorker();
                    token.ThrowIfCancellationRequested();
                    if(deadline.IsCancellationRequested)throw new TimeoutException("评分超时，请重试。");
                    throw;
                }
            }
        }

        internal sealed class Feedback
        {
            public int score {get;set;}
            public string error {get;set;}
            public bool single {get;set;}
            public WordNote[] notes {get;set;}
            public string Label()
            {
                if(error=="reading")return "无法匹配这个词的指定读音。";
                if(error=="clipped")return "录音有些爆音，请离麦克风远一点再读。";
                if(error=="audio" || error=="short")return "没听清，请靠近麦克风再读一次。";
                if(error=="no_match")return "没辨认出目标词，请再读一次。";
                if(error!=null)return "本次评分未完成，请再试一次。";
                return score+"分";
            }
            public string ShortLabel()
            {
                switch(error)
                {
                    case null:return Label();
                    case "reading":return "未匹配";
                    case "clipped":return "有爆音";
                    case "audio":case "short":case "no_match":return "未听清";
                    default:return "请重试";
                }
            }
        }

        internal sealed class WordNote
        {
            public int start {get;set;}
            public string text {get;set;}
            public bool omitted {get;set;}
            public PhoneNote[] phones {get;set;}
        }

        internal sealed class PhoneNote
        {
            public string ipa {get;set;}
            public string stress {get;set;}
            public int level {get;set;}
        }

        static void ReleaseIdle()
        {
            if(!gate.Wait(0))return;
            try
            {
                double elapsed=(Stopwatch.GetTimestamp()-lastUse)/(double)Stopwatch.Frequency;
                if(elapsed>=44)CloseWorker();
                else idle.Change(TimeSpan.FromSeconds(45-elapsed),Timeout.InfiniteTimeSpan);
            }
            finally {gate.Release();}
        }
        static void KillWorker(Process process)
        {
            if(process==null)return;
            try {if(!process.HasExited)process.Kill();}
            catch(InvalidOperationException) {}
            catch(System.ComponentModel.Win32Exception) {}
        }
        static void CloseWorker()
        {
            if(worker==null)return;
            KillWorker(worker);
            try {if(input!=null)input.Dispose();} catch(IOException) {}
            worker.Dispose();worker=null;input=null;
        }
    }
}
