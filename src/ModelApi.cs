using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal static class ModelApi
    {
        static readonly HttpClient Client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}) { Timeout=TimeSpan.FromSeconds(90) };
        static readonly ConcurrentDictionary<string,string> lightModes=new ConcurrentDictionary<string,string>();
        static JavaScriptSerializer Json() { return new JavaScriptSerializer{MaxJsonLength=32*1024*1024}; }

        static async Task<string> Send(ApiProfile profile,string path,object payload,CancellationToken token)
        {
            string url=profile.Endpoint(path), key=profile.ApiKey();
            using(var request=new HttpRequestMessage(payload==null?HttpMethod.Get:HttpMethod.Post,url))
            {
                try
                {
                    if(profile.IsGoogle)
                    {
                        request.Headers.Add("x-goog-api-key",key);
                        if(payload!=null) request.Headers.Add("Api-Revision","2026-05-20");
                    }
                    else if(key.Length>0) request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",key);
                }
                catch(FormatException) { throw new InvalidOperationException(profile.Name+" 的 API Key 格式无效，请检查后重新粘贴。"); }
                if(payload!=null) request.Content=new StringContent(Json().Serialize(payload),Encoding.UTF8,"application/json");
                using(var reply=await Client.SendAsync(request,token).ConfigureAwait(false))
                {
                    int code=(int)reply.StatusCode;
                    if(!reply.IsSuccessStatusCode)
                    {
                        string hint=code==429?"配额或请求频率受限。":code==401 || code==403?"请检查密钥、地域及访问权限。":
                            code==404?"请检查基础地址、模型或接入点 ID。":code==400?"请检查模型是否支持本次输入。":"请检查接口地址或稍后重试。";
                        if((code==400 || code==422) && payload!=null && profile.ModeFor(profile.Model)!="default")
                            hint+=" 若模型不支持所选思考档位，请切换为「跟随模型」。";
                        if(code==404 && !profile.IsGoogle)
                        {
                            string reason=ErrorCode(await reply.Content.ReadAsStringAsync().ConfigureAwait(false));
                            if(reason=="ModelNotOpen") hint="当前账号尚未开通模型「"+profile.Model+"」。请选择已开通的模型，或在服务商控制台开通。";
                            if(reason=="InvalidEndpointOrModel.ModelIDAccessDisabled") hint="此账号需要使用推理接入点。请在模型框填写有权限的接入点 ID。";
                        }
                        var error=new InvalidOperationException(profile.Name+" ("+code+") "+hint);
                        if(code==400 || code==422){
                            string body=await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if(RejectedThinkingControl(body))
                                error.Data["ThinkingRejected"]=true;
                        }
                        throw error;
                    }
                    return await reply.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
            }
        }
        static bool RejectedThinkingControl(string body)
        {
            if(String.IsNullOrEmpty(body) || body.Length>16384)return false;
            string message=body.ToLowerInvariant();
            return new[]{"thinking","reasoning","思考"}.Any(message.Contains) &&
                new[]{"support","invalid","unknown","must","allow","expected","permitted","unrecognized","not accept","不支持","无效","只支持","不允许"}.Any(message.Contains);
        }
        static string ErrorCode(string body)
        {
            if(String.IsNullOrWhiteSpace(body) || body.Length>16384) return null;
            try
            {
                var reply=Json().Deserialize<ErrorReply>(body);
                return reply==null || reply.error==null?null:reply.error.code;
            }
            catch(ArgumentException) {return null;}
            catch(InvalidOperationException) {return null;}
        }
        sealed class ErrorReply {public ErrorDetail error {get;set;}}
        sealed class ErrorDetail {public string code {get;set;}}

        internal static async Task<List<string>> Models(ApiProfile profile,CancellationToken token)
        {
            var names=new HashSet<string>(StringComparer.Ordinal);
            var cursors=new HashSet<string>();
            string cursor=null;
            do
            {
                string path=profile.IsGoogle?"models?pageSize=1000":"models";
                if(cursor!=null) path+=(profile.IsGoogle?"&pageToken=":"?after=")+Uri.EscapeDataString(cursor);
                var page=Json().Deserialize<Catalog>(await Send(profile,path,null,token).ConfigureAwait(false));
                var rows=page==null?null:profile.IsGoogle?page.models:page.data;
                if(rows==null) throw new InvalidOperationException("此接口未返回模型目录。");
                foreach(var row in rows)
                {
                    string id=row==null?null:profile.IsGoogle?row.name:row.id;
                    if(String.IsNullOrWhiteSpace(id)) continue;
                    names.Add(profile.IsGoogle && id.StartsWith("models/")?id.Substring(7):id);
                }
                cursor=profile.IsGoogle?page.nextPageToken:page.has_more?page.last_id:null;
                if(!String.IsNullOrEmpty(cursor) && !cursors.Add(cursor)) throw new InvalidOperationException("模型目录返回了重复的分页标记。");
            } while(!String.IsNullOrEmpty(cursor));
            return names.OrderBy(n=>n,StringComparer.OrdinalIgnoreCase).ToList();
        }
        sealed class Catalog { public Row[] models {get;set;} public Row[] data {get;set;} public string nextPageToken {get;set;} public bool has_more {get;set;} public string last_id {get;set;} }
        sealed class Row { public string name {get;set;} public string id {get;set;} }

        static string[] LightModes(ApiProfile profile)
        {
            var protocol=ThinkingMode.Protocol(profile.IsGoogle,profile.BaseUrl,profile.Model);
            if(protocol==ThinkingProtocol.TranslationOnly)return new[]{"default"};
            if(protocol==ThinkingProtocol.Gemini)return new[]{"minimal","low","default"};
            if(protocol==ThinkingProtocol.Toggle)return new[]{"none","default"};
            return new[]{"none","low","default"};
        }
        internal static async Task<Gemini.Answer> RequestLight(object input,string instruction,object schema,ApiProfile profile,CancellationToken token,string activity,bool conversation=false,string chatFormat=null)
        {
            var modes=LightModes(profile);
            string accepted;
            int start=lightModes.TryGetValue(profile.Route,out accepted)?Math.Max(0,Array.IndexOf(modes,accepted)):0;
            for(int i=start;;i++)
            {
                try{
                    var answer=await Request(input,instruction,schema,profile,token,activity,conversation,chatFormat,modes[i]).ConfigureAwait(false);
                    lightModes[profile.Route]=modes[i];
                    return answer;
                }
                catch(InvalidOperationException ex){
                    if(i+1>=modes.Length || !ex.Data.Contains("ThinkingRejected"))throw;
                }
            }
        }
        internal static string ExtractJson(string text)
        {
            if(text.StartsWith("```") && text.EndsWith("```") && text.IndexOf('\n')>=0)
                text=text.Substring(text.IndexOf('\n')+1,text.LastIndexOf("```",StringComparison.Ordinal)-text.IndexOf('\n')-1).Trim();
            if(text.StartsWith("{",StringComparison.Ordinal) && text.EndsWith("}",StringComparison.Ordinal))return text;
            int open=text.IndexOf('{'),close=text.LastIndexOf('}');
            return open>=0 && close>open ? text.Substring(open,close-open+1).Trim() : text;
        }
        internal static void SetOutputBudget(Dictionary<string,object> payload,bool google,int limit)
        {
            if(!google){payload["max_tokens"]=limit;return;}
            if(!payload.ContainsKey("generation_config"))payload["generation_config"]=new Dictionary<string,object>();
            ((Dictionary<string,object>)payload["generation_config"])["max_output_tokens"]=limit;
        }

        internal static async Task<Gemini.Answer> Request(object input,string instruction,object schema,ApiProfile profile,CancellationToken token,string activity,bool conversation=false,string chatFormat=null,string thinkingMode=null,int? maxOutputTokens=null)
        {
            var json=Json();
            Dictionary<string,object> payload;
            if(profile.IsGoogle)
            {
                payload=new Dictionary<string,object>{{"model",profile.Model},{"store",false},{"input",input},{"system_instruction",instruction}};
                if(schema!=null) payload["response_format"]=new { type="text", mime_type="application/json", schema=schema };
            }
            else
            {
                // A schema in the instruction also works on chat endpoints without response_format support.
                if(schema!=null)instruction+=chatFormat ?? " Return only JSON matching this schema: "+json.Serialize(schema);
                var messages=new List<object>{new {role="system",content=instruction}};
                if(conversation) messages.AddRange((IEnumerable<object>)input);
                else messages.Add(new {role="user",content=input});
                payload=new Dictionary<string,object>{{"model",profile.Model},{"messages",messages}};

            }
            ThinkingMode.Apply(profile,payload,thinkingMode);
            if(maxOutputTokens.HasValue)SetOutputBudget(payload,profile.IsGoogle,maxOutputTokens.Value);
            token.ThrowIfCancellationRequested();
            var usage=new Gemini.Usage {ModelId=profile.Model};
            string status=null;
            try
            {
                string body=await Send(profile,profile.IsGoogle?"interactions":"chat/completions",payload,token).ConfigureAwait(false);
                string text;
                if(profile.IsGoogle)
                {
                    var reply=json.Deserialize<Gemini.Reply>(body);
                    if(reply!=null && reply.usage!=null)usage=reply.usage.ToUsage(profile.Model);
                    text=Gemini.ParseReply(reply);
                }
                else
                {
                    var chat=json.Deserialize<ChatReply>(body);
                    if(chat!=null && chat.usage!=null)usage=chat.usage.ToUsage(profile.Model);
                    var choice=chat==null || chat.choices==null?null:chat.choices.FirstOrDefault();
                    text=choice==null || choice.message==null?null:choice.message.FinalText();
                    bool truncated=choice!=null && choice.finish_reason=="length";
                    if(String.IsNullOrWhiteSpace(text) || truncated)
                    {
                        var error=new InvalidOperationException("模型未返回完整文字，请检查模型或缩小选区。");
                        if(truncated)error.Data["OutputLimitReached"]=true;
                        throw error;
                    }
                    text=text.Trim();
                    if(schema!=null)text=ExtractJson(text);
                }
                return new Gemini.Answer{Text=text,Tokens=usage};
            }
            catch(Exception ex){
                ex.Data[typeof(Gemini.Usage)]=usage;
                status=ex is OperationCanceledException ? (token.IsCancellationRequested?"已取消":"超时") : "请求异常";
                throw;
            }
            finally{UsageHistory.Local.Record(activity,usage,status ?? (token.IsCancellationRequested?"已取消":null));}
        }
        sealed class ChatReply { public Choice[] choices {get;set;} public ChatUsage usage {get;set;} }
        sealed class Choice { public Message message {get;set;} public string finish_reason {get;set;} }
        sealed class Message
        {
            public object content {get;set;}
            public string FinalText()
            {
                if(content is string)return (string)content;
                var chunks=content as System.Collections.IEnumerable;
                if(chunks==null)return null;
                var result=new StringBuilder();
                foreach(var chunk in chunks.OfType<IDictionary<string,object>>())
                {
                    object type,text;
                    if(chunk.TryGetValue("type",out type) && Equals(type,"text") && chunk.TryGetValue("text",out text))
                        result.Append(text as string);
                }
                return result.ToString();
            }
        }
        sealed class ChatUsage
        {
            public int? prompt_tokens {get;set;}
            public int? completion_tokens {get;set;}
            public int? total_tokens {get;set;}
            public CompletionDetails completion_tokens_details {get;set;}
            public PromptDetails prompt_tokens_details {get;set;}
            public Gemini.Usage ToUsage(string modelId)
            {
                // Chat Completions includes reasoning in completion_tokens already.
                return new Gemini.Usage {ModelId=modelId, Input=prompt_tokens, Output=completion_tokens,ReportedTotal=total_tokens,
                    Thought=completion_tokens_details==null?null:completion_tokens_details.reasoning_tokens,
                    Cached=prompt_tokens_details==null?null:prompt_tokens_details.cached_tokens};
            }
        }
        sealed class PromptDetails { public int? cached_tokens {get;set;} }
        sealed class CompletionDetails { public int? reasoning_tokens {get;set;} }
    }
}
