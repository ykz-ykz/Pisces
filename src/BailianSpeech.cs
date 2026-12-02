using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal static class BailianSpeech
    {
        internal const string Beijing="dashscope.aliyuncs.com",Singapore="dashscope-intl.aliyuncs.com";
        internal const string Model="cosyvoice-v3-flash";
        internal const string Beth="sambert-beth-v1";
        static readonly HashSet<string> unconfirmed=new HashSet<string>(StringComparer.Ordinal);
        static readonly SpeechAudioCache Cache=new SpeechAudioCache(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","SpeechCache"));

        public static bool IsHost(string host)
        {
            return host==Beijing || host==Singapore || host!=null && Regex.IsMatch(host,
                @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.(?:cn-beijing|ap-southeast-1)\.maas\.aliyuncs\.com\z");
        }
        public static bool InSingapore(string host)
        {
            return host==Singapore || (host!=null && host.EndsWith(".ap-southeast-1.maas.aliyuncs.com",StringComparison.Ordinal));
        }
        internal static string Voice(string language,string host,string englishVoice=null)
        {
            switch(language)
            {
                case "en": return InSingapore(host) || englishVoice=="loongandy_v3" ? "loongandy_v3" : "loongabby_v3";
                case "zh": return "longanyang";
                case "id": return "loongindah_v3";
                case "ja": return InSingapore(host) ? null : "loongtomoka_v3";
                case "ko": return InSingapore(host) ? null : "loongjihun_v3";
                default: return null;
            }
        }
        public static async Task Play(List<KeyValuePair<string,string>> parts,string host,string key,CancellationToken cancel,string englishVoice=null)
        {
            if(!IsHost(host))throw new ArgumentException("请选择有效的百炼语音地域。");
            var url=new Uri("wss://"+host+"/api-ws/v1/inference");
            using(var player=new PcmPlayback(cancel))
            {
                foreach(var part in parts)
                {
                    cancel.ThrowIfCancellationRequested();
                    string voice=Voice(part.Key,host,englishVoice);
                    string path=Cache.ClipPath(host,voice,part.Value);
                    var cached=Cache.Read(path);
                    if(cached!=null){player.Write(cached,cached.Length);continue;}
                    using(var clip=new MemoryStream())
                    {
                        bool keep=true;
                        await Synthesize(url,key,voice,part.Value,delegate(byte[] bytes,int count) {
                            player.Write(bytes,count);
                            if(keep && clip.Length+count<=SpeechAudioCache.MaxClip)clip.Write(bytes,0,count);
                            else keep=false;
                        },cancel).ConfigureAwait(false);
                        if(keep)Cache.Store(path,clip);
                    }
                }
                player.Drain();
            }
        }

        // Buffer a single word until the server's phonemes have been checked. Ordinary speech streams as before.
        internal static async Task<byte[]> VerifiedClip(EnglishSpeechReading reading,string host,string key,CancellationToken cancel)
        {
            if(!IsHost(host) || InSingapore(host) || !reading.DistinctPhones)return null;
            string path=Cache.ClipPath(host,Beth,reading.Word.ToLowerInvariant(),Beth,reading.Ipa);
            var cached=Cache.Read(path);
            if(cached!=null)return cached;
            lock(unconfirmed)if(unconfirmed.Contains(path))return null;
            string word=reading.SynthesisWord();
            using(var clip=new MemoryStream())
            {
                var stamps=await Synthesize(new Uri("wss://"+host+"/api-ws/v1/inference"),key,Beth,word,(data,n)=>{
                    if(clip.Length+n>SpeechAudioCache.MaxClip)throw new InvalidOperationException("单词朗读超过长度限制。");
                    clip.Write(data,0,n);
                },cancel).ConfigureAwait(false);
                if(stamps==null || stamps.Length!=1 || stamps[0]==null || !String.Equals(stamps[0].text,word,StringComparison.OrdinalIgnoreCase) ||
                    stamps[0].phonemes==null || !reading.MatchesPhones(stamps[0].phonemes.Select(p=>p==null?null:p.text)))
                {
                    // Avoid billing another identical attempt during the same session.
                    lock(unconfirmed){if(unconfirmed.Count>=256)unconfirmed.Clear();unconfirmed.Add(path);}
                    return null;
                }
                cancel.ThrowIfCancellationRequested();
                Cache.Store(path,clip);
                return clip.ToArray();
            }
        }
        sealed class ServerEvent { public EventHeader header {get;set;} public EventPayload payload {get;set;} }
        sealed class EventPayload { public EventOutput output {get;set;} }
        sealed class EventOutput { public Sentence sentence {get;set;} }
        sealed class Sentence { public WordStamp[] words {get;set;} }
        internal sealed class WordStamp { public string text {get;set;} public PhoneStamp[] phonemes {get;set;} }
        internal sealed class PhoneStamp { public string text {get;set;} }
        sealed class EventHeader { public string task_id {get;set;} public string @event {get;set;} public string error_code {get;set;} }
        static Task Send(ClientWebSocket socket,JavaScriptSerializer json,string id,string action,object payload,CancellationToken cancel,string streaming="duplex")
        {
            var command=new {header=new {action=action,task_id=id,streaming=streaming},payload=payload};
            var bytes=Encoding.UTF8.GetBytes(json.Serialize(command));
            return socket.SendAsync(new ArraySegment<byte>(bytes),WebSocketMessageType.Text,true,cancel);
        }
        // The caller supplies only the text being read. Translation context, dialogue and other keys stay local.
        internal static async Task<WordStamp[]> Synthesize(Uri url,string key,string voice,string text,Action<byte[],int> audio,CancellationToken cancel)
        {
            using(var socket=new ClientWebSocket())
            using(var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel))
            using(var message=new MemoryStream())
            {
                var token=timeout.Token;
                socket.Options.SetRequestHeader("Authorization","Bearer "+key);
                var json=new JavaScriptSerializer();
                string id=Guid.NewGuid().ToString("N");
                bool started=false;
                bool verified=voice==Beth;
                WordStamp[] stamps=null;
                long received=0;
                var buffer=new byte[16384];
                try
                {
                    timeout.CancelAfter(20000);
                    await socket.ConnectAsync(url,token).ConfigureAwait(false);
                    object parameters=verified ? (object)new {text_type="PlainText",format="pcm",sample_rate=PcmPlayback.SampleRate,
                        word_timestamp_enabled=true,phoneme_timestamp_enabled=true} : new {text_type="PlainText",voice=voice,format="pcm",sample_rate=PcmPlayback.SampleRate};
                    await Send(socket,json,id,"run-task",new {task_group="audio",task="tts",function="SpeechSynthesizer",model=verified?Beth:Model,
                        parameters=parameters,input=verified?(object)new {text=text}:new {}},token,verified?"out":"duplex").ConfigureAwait(false);
                    while(true)
                    {
                        timeout.CancelAfter(30000);
                        var frame=await socket.ReceiveAsync(new ArraySegment<byte>(buffer),token).ConfigureAwait(false);
                        if(frame.MessageType==WebSocketMessageType.Close)throw new InvalidOperationException("百炼在完成朗读前断开了连接。");
                        if(frame.MessageType==WebSocketMessageType.Binary)
                        {
                            if(!started)throw new InvalidOperationException("百炼返回了意外的音频数据。");
                            // Device backpressure is normal playback time, separate from network idle time.
                            timeout.CancelAfter(Timeout.Infinite);
                            audio(buffer,frame.Count);
                            received+=frame.Count;
                            continue;
                        }
                        if(message.Length+frame.Count>65536)throw new InvalidOperationException("百炼返回的语音事件过大。");
                        message.Write(buffer,0,frame.Count);
                        if(!frame.EndOfMessage)continue;
                        var reply=json.Deserialize<ServerEvent>(Encoding.UTF8.GetString(message.GetBuffer(),0,(int)message.Length));
                        message.SetLength(0);
                        if(reply==null || reply.header==null)throw new InvalidOperationException("百炼返回的语音事件不完整。");
                        var header=reply.header;
                        if(header.@event=="task-failed")
                        {
                            string code=header.error_code ?? "";
                            if(!Regex.IsMatch(code,@"\A[A-Za-z0-9_.-]{1,64}\z"))code="TaskFailed";
                            throw new InvalidOperationException("百炼语音请求失败（"+code+"），请检查地域、Key 和模型权限。");
                        }
                        if(header.task_id!=id)throw new InvalidOperationException("百炼返回了不匹配的语音任务。");
                        if(verified && reply.payload!=null && reply.payload.output!=null && reply.payload.output.sentence!=null &&
                            reply.payload.output.sentence.words!=null && reply.payload.output.sentence.words.Length!=0)
                            stamps=reply.payload.output.sentence.words;
                        if(header.@event=="task-started" && !started)
                        {
                            started=true;
                            if(verified)continue;
                            // Keep each continue-task below the service character limit, including for long screenshots.
                            for(int offset=0;offset<text.Length;)
                            {
                                int length=Math.Min(8000,text.Length-offset);
                                if(Char.IsHighSurrogate(text[offset+length-1]) && offset+length<text.Length)length--;
                                await Send(socket,json,id,"continue-task",new {input=new {text=text.Substring(offset,length)}},token).ConfigureAwait(false);
                                offset+=length;
                            }
                            await Send(socket,json,id,"finish-task",new {input=new {}},token).ConfigureAwait(false);
                        }
                        if(header.@event=="task-finished")
                        {
                            if(!started || received==0 || (received&1)!=0)throw new InvalidOperationException("没有收到完整的百炼音频。");
                            timeout.CancelAfter(1500);
                            try { await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure,"",token).ConfigureAwait(false); }
                            catch(WebSocketException) { }
                            catch(OperationCanceledException) { cancel.ThrowIfCancellationRequested(); }
                            return stamps;
                        }
                    }
                }
                catch(OperationCanceledException)
                {
                    cancel.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("百炼语音连接超时。");
                }
                catch(WebSocketException error)
                {
                    cancel.ThrowIfCancellationRequested();
                    if(Regex.IsMatch(error.Message,@"\b(401|403)\b"))
                        throw new InvalidOperationException("百炼拒绝了鉴权，请检查语音 Key 是否属于所选地域并有模型权限。");
                    throw new InvalidOperationException(timeout.IsCancellationRequested ? "百炼语音连接超时。" : "无法连接百炼语音，请检查网络、地域和 API Key。");
                }
            }
        }
    }
}
