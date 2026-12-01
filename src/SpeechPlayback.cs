using System;
using System.Collections.Generic;
using System.Linq;
using System.Speech.Synthesis;
using System.Threading;
using System.Threading.Tasks;

namespace Pisces
{
    internal sealed class SpeechPlayback
    {
        readonly SemaphoreSlim output=new SemaphoreSlim(1,1);
        bool cloud;
        string speechHost=BailianSpeech.Beijing,speechKey="";
        CancellationTokenSource active;
        public Reading Current { get; private set; }
        object owner;
        public event Action Changed;

        public void Configure(Preferences settings)
        {
            string key=settings.SpeechKey ?? "";
            if(cloud!=settings.UseBailianSpeech || cloud && (speechHost!=settings.SpeechHost || speechKey!=key))Stop();
            cloud=settings.UseBailianSpeech;speechHost=settings.SpeechHost;speechKey=key;
        }

        public static string TextFor(Reading reading)
        {
            if(reading==null || reading.Result==null)return null;
            return reading.Image!=null ? reading.Result.Plain : reading.StudyText ?? reading.Result.Plain;
        }
        public void Stop()
        {
            if(active==null)return;
            active.Cancel();active=null;Current=null;owner=null;
            if(Changed!=null)Changed();
        }
        public void StopFor(object source)
        {
            if(owner==source)Stop();
        }
        public async Task<string> Toggle(Reading reading,object source=null)
        {
            bool stop=Current!=null && Current==reading;
            Stop();
            string text=TextFor(reading);
            if(stop || String.IsNullOrWhiteSpace(text))return null;
            bool useCloud=cloud;
            string host=speechHost,key=speechKey;
            using(var operation=new CancellationTokenSource())
            {
                active=operation;Current=reading;owner=source;
                if(Changed!=null)Changed();
                try
                {
                    await output.WaitAsync(operation.Token);
                    try
                    {
                        await Task.Run(async delegate {
                            if(useCloud)
                            {
                                var parts=Parts(reading,text);
                                if(parts.All(p=>BailianSpeech.Voice(p.Key,host)!=null))
                                {
                                    await BailianSpeech.Play(parts,host,key,operation.Token).ConfigureAwait(false);
                                    return;
                                }
                            }
                            Speak(reading,text,operation.Token);
                        },operation.Token);
                    }
                    finally {output.Release();}
                }
                catch(OperationCanceledException){}
                catch(Exception ex){if(active==operation)return "朗读失败："+ex.Message;}
                finally {if(active==operation){active=null;Current=null;owner=null;if(Changed!=null)Changed();}}
            }
            return null;
        }
        static List<KeyValuePair<string,string>> Parts(Reading reading,string text)
        {
            // A text selection normally supplies the learning-language side. Screenshots
            // only retain translated blocks, so use the actual output language there.
            string direction=reading.Result.direction ?? "";
            bool readingTranslation=reading.Image!=null || reading.StudyText==null;
            string language=readingTranslation && direction!=reading.FirstLanguage+"-"+reading.SecondLanguage
                ? reading.FirstLanguage : reading.SecondLanguage;
            if(direction=="unknown")
            {
                language=LanguageRouting.Recognize(text,reading.FirstLanguage,reading.SecondLanguage);
                if(language==null)throw new InvalidOperationException("未能识别这段译文的朗读语言。");
            }
            var parts=new List<KeyValuePair<string,string>>();
            bool mixed=direction=="mixed";
            var lines=mixed ? text.Split(new[]{'\r','\n','\u2028','\u2029'},StringSplitOptions.RemoveEmptyEntries) : new[]{text};
            foreach(var line in lines)
            {
                if(String.IsNullOrWhiteSpace(line))continue;
                string code=mixed ? LanguageRouting.Recognize(line,reading.FirstLanguage,reading.SecondLanguage) : language;
                if(code==null && line.Any(Char.IsLetter))throw new InvalidOperationException("这段译文包含多种语言，请选中单句后朗读。");
                parts.Add(new KeyValuePair<string,string>(code ?? language,line));
            }
            return parts;
        }
        static PromptBuilder MakePrompt(SpeechSynthesizer synth,Reading reading,string text)
        {
            var voices=synth.GetInstalledVoices().Where(v=>v.Enabled).Select(v=>v.VoiceInfo)
                .OrderByDescending(v=>v.Name==synth.Voice.Name).ToList();
            var prompt=new PromptBuilder();
            bool hasSpokenLine=false;
            foreach(var part in Parts(reading,text))
            {
                var voice=voices.FirstOrDefault(v=>v.Culture.TwoLetterISOLanguageName==part.Key);
                if(voice==null)throw new InvalidOperationException("请先在 Windows 语音设置中安装"+TranslationLanguage.Label(part.Key)+"语音。");
                if(hasSpokenLine)prompt.AppendBreak(TimeSpan.FromMilliseconds(180));
                prompt.StartVoice(voice.Name);
                prompt.AppendText(part.Value);
                prompt.EndVoice();
                hasSpokenLine=true;
            }
            return prompt;
        }
        static void Speak(Reading reading,string text,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            using(var synth=new SpeechSynthesizer())
            using(var finished=new ManualResetEvent(false))
            {
                var prompt=MakePrompt(synth,reading,text);
                synth.SetOutputToDefaultAudioDevice();
                Exception error=null;
                synth.SpeakCompleted+=delegate(object sender,SpeakCompletedEventArgs e){error=e.Error;finished.Set();};
                cancel.ThrowIfCancellationRequested();
                synth.SpeakAsync(prompt);
                if(WaitHandle.WaitAny(new[]{finished,cancel.WaitHandle})==1)
                {
                    synth.SpeakAsyncCancelAll();
                    finished.WaitOne();
                    cancel.ThrowIfCancellationRequested();
                }
                if(error!=null)throw error;
            }
        }
    }
}
