using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class ApiProfile
    {
        internal const string GoogleUrl="https://generativelanguage.googleapis.com/v1beta";
        internal sealed class Preset
        {
            public readonly string Name, BaseUrl, Group;
            public Preset(string name,string url,string group)
            {
                Name=name; BaseUrl=url; Group=group;
            }
        }
        const string Domestic="国内服务", International="国际服务";
        internal static readonly Preset[] Presets={
            new Preset("火山方舟","https://ark.cn-beijing.volces.com/api/v3",Domestic),
            new Preset("阿里云百炼","https://dashscope.aliyuncs.com/compatible-mode/v1",Domestic),
            new Preset("DeepSeek","https://api.deepseek.com",Domestic),
            new Preset("月之暗面 Kimi","https://api.moonshot.cn/v1",Domestic),
            new Preset("智谱 GLM","https://open.bigmodel.cn/api/paas/v4",Domestic),
            new Preset("硅基流动","https://api.siliconflow.cn/v1",Domestic),
            new Preset("Google Gemini",GoogleUrl,International),
            new Preset("OpenAI","https://api.openai.com/v1",International),
            new Preset("Mistral AI","https://api.mistral.ai/v1",International),
            new Preset("Groq","https://api.groq.com/openai/v1",International),
            new Preset("OpenRouter","https://openrouter.ai/api/v1",International),
            new Preset("自定义","",null)
        };
        public string Id { get; set; }
        public string Name { get; set; }
        public string Protocol { get; set; }
        public string BaseUrl { get; set; }
        public string StoredKey { get; set; }
        public string Model { get; set; }
        public Dictionary<string,string> ThinkingByModel { get; set; }
        public string ModeFor(string model)
        {
            string mode;
            return ThinkingByModel!=null && model!=null && ThinkingByModel.TryGetValue(model,out mode) ? mode : "default";
        }
        public string ModelId(string value)
        {
            string id=(value??"").Trim();
            return IsGoogle && id.StartsWith("models/",StringComparison.Ordinal)?id.Substring(7):id;
        }
        public string VerificationKey(string model)
        {
            string mode=ModeFor(model);
            return mode=="default"?model:model+"\n"+mode;
        }
        public int Revision { get; set; }
        public List<string> Verified { get; set; }
        [ScriptIgnore] public bool IsGoogle { get { return Protocol=="gemini"; } }
        [ScriptIgnore] public string Route { get { return Id+"|"+Revision+"|"+ModeFor(Model)+"|"+Model; } }
        public static ApiProfile Create(string template)
        {
            var preset=Presets.FirstOrDefault(p=>p.Name==template);
            string url=preset==null?"":preset.BaseUrl;
            bool google=url==GoogleUrl;
            return new ApiProfile { Id=Guid.NewGuid().ToString("N"), Name=template, Protocol=google?"gemini":"chat",
                BaseUrl=url,
                Model=google?Preferences.DefaultModel:"", StoredKey="", Verified=new List<string>() };
        }
        internal static string AvailableName(string template,IEnumerable<ApiProfile> profiles)
        {
            string name=template;
            int suffix=2;
            while(profiles.Any(p=>p.Name==name))name=template+" "+suffix++;
            return name;
        }
        public string ApiKey()
        {
            if(!IsGoogle || !String.IsNullOrWhiteSpace(StoredKey)) return StoredKey ?? "";
            return Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? Environment.GetEnvironmentVariable("GOOGLE_API_KEY") ?? "";
        }
        public bool HasCredentials()
        {
            if(!String.IsNullOrWhiteSpace(ApiKey())) return true;
            Uri local;
            return !IsGoogle && Uri.TryCreate(BaseUrl,UriKind.Absolute,out local) && local.IsLoopback;
        }
        public string Endpoint(string resource)
        {
            string address=IsGoogle?GoogleUrl:(BaseUrl??"").Trim().TrimEnd('/');
            Uri uri;
            if(!Uri.TryCreate(address,UriKind.Absolute,out uri) || !(uri.Scheme=="https" || uri.Scheme=="http" && uri.IsLoopback)
                || uri.UserInfo.Length!=0 || uri.Query.Length!=0 || uri.Fragment.Length!=0)
                throw new ArgumentException("请输入有效的 HTTPS 基础地址。本机服务也支持 HTTP。");
            return address+"/"+resource;
        }
        public void Validate(bool active)
        {
            Name=(Name??"").Trim(); StoredKey=(StoredKey??"").Trim(); Model=(Model??"").Trim();
            BaseUrl=IsGoogle?GoogleUrl:(BaseUrl??"").Trim().TrimEnd('/');
            if(String.IsNullOrEmpty(Id) || Name.Length==0 || !(IsGoogle || Protocol=="chat")) throw new ArgumentException("请填写 API 配置名称并选择协议。");
            if(StoredKey.Any(c=>Char.IsWhiteSpace(c) || Char.IsControl(c) || c>127)) throw new ArgumentException("API Key 包含无效字符，请重新粘贴。");
            if(active || BaseUrl.Length>0) Endpoint("models");
            Model=ModelId(Model);
            if((active && Model.Length==0) || Model.Any(Char.IsControl)) throw new ArgumentException("请选择或填写当前 API 的模型 ID。");
            if(Verified==null) Verified=new List<string>();
        }
    }
}
