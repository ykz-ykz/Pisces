using System;
using System.Collections.Generic;

namespace Pisces
{
    internal enum ThinkingProtocol { Effort, Gemini, Budget, BailianEffort, Router, Toggle, ToggleEffort, TranslationOnly }

    internal static class ThinkingMode
    {
        internal static bool IsV41Flash(string model)
        {
            const string id="deepseek-v4.1-flash";
            if(String.Equals(model,id,StringComparison.OrdinalIgnoreCase))return true;
            if(model==null || model.Length!=id.Length+5 ||
               !model.StartsWith(id+"-",StringComparison.OrdinalIgnoreCase))return false;
            for(int i=id.Length+1;i<model.Length;i++)
                if(model[i]<'0' || model[i]>'9')return false;
            return true;
        }

        // Keep the user's per-model reasoning level for follow-ups and other tasks.
        internal static string TranslationOverride(ApiProfile profile)
        {
            return IsV41Flash(profile.Model) &&
                Protocol(profile.IsGoogle,profile.BaseUrl,profile.Model)==ThinkingProtocol.BailianEffort ? "none" : null;
        }

        internal static ThinkingProtocol Protocol(bool google,string address,string model)
        {
            if(google)return ThinkingProtocol.Gemini;
            Uri uri;
            string host=Uri.TryCreate(address,UriKind.Absolute,out uri)?uri.IdnHost.ToLowerInvariant():"";
            if(host.EndsWith(".aliyuncs.com",StringComparison.Ordinal) &&
                (host.StartsWith("dashscope.",StringComparison.Ordinal) || host.StartsWith("dashscope-",StringComparison.Ordinal) ||
                 host.EndsWith(".maas.aliyuncs.com",StringComparison.Ordinal)))
            {
                if(model.StartsWith("qwen-mt-",StringComparison.OrdinalIgnoreCase))return ThinkingProtocol.TranslationOnly;
                if(model.StartsWith("qwen3.8-",StringComparison.OrdinalIgnoreCase) ||
                    model.StartsWith("qwen4-",StringComparison.OrdinalIgnoreCase) ||
                    model.StartsWith("deepseek-v4",StringComparison.OrdinalIgnoreCase))return ThinkingProtocol.BailianEffort;
                return ThinkingProtocol.Budget;
            }
            switch(host)
            {
                case "api.siliconflow.cn": case "api.siliconflow.com": return ThinkingProtocol.Budget;
                case "openrouter.ai": return ThinkingProtocol.Router;
                case "api.moonshot.cn": case "api.moonshot.ai": case "open.bigmodel.cn": return ThinkingProtocol.Toggle;
                case "api.deepseek.com": return ThinkingProtocol.ToggleEffort;
            }
            if(host.StartsWith("ark.",StringComparison.Ordinal) && host.EndsWith(".volces.com",StringComparison.Ordinal))
                return ThinkingProtocol.ToggleEffort;
            return ThinkingProtocol.Effort;
        }

        internal static Dictionary<string,string> Choices(ThinkingProtocol protocol)
        {
            var options=new Dictionary<string,string>{{"default","跟随模型"}};
            if(protocol==ThinkingProtocol.TranslationOnly)return options;
            if(protocol!=ThinkingProtocol.Gemini)options.Add("none","关闭");
            if(protocol==ThinkingProtocol.Toggle)options.Add("on","开启");
            else
            {
                options.Add("low","低"); options.Add("medium","中"); options.Add("high","高");
            }
            return options;
        }

        internal static void Apply(ApiProfile profile,Dictionary<string,object> payload,string overrideMode=null)
        {
            string mode=overrideMode ?? profile.ModeFor(profile.Model);
            if(mode=="default")return;
            var protocol=Protocol(profile.IsGoogle,profile.BaseUrl,profile.Model);
            if(!Choices(protocol).ContainsKey(mode) && !(protocol==ThinkingProtocol.Gemini && overrideMode=="minimal"))
                throw new ArgumentException("当前接口不支持这个思考档位，请在设置中重新选择。");
            bool enabled=mode!="none";
            switch(protocol)
            {
                case ThinkingProtocol.Gemini:
                    payload["generation_config"]=new Dictionary<string,object>{{"thinking_level",mode}};
                    break;
                case ThinkingProtocol.Budget:
                    payload["enable_thinking"]=enabled;
                    if(enabled)payload["thinking_budget"]=mode=="low"?512:mode=="medium"?2048:8192;
                    break;
                case ThinkingProtocol.BailianEffort:
                    payload["enable_thinking"]=enabled;
                    if(enabled)payload["reasoning_effort"]=mode;
                    break;
                case ThinkingProtocol.Toggle:
                case ThinkingProtocol.ToggleEffort:
                    payload["thinking"]=new {type=enabled?"enabled":"disabled"};
                    if(enabled && protocol==ThinkingProtocol.ToggleEffort)payload["reasoning_effort"]=mode;
                    break;
                case ThinkingProtocol.Router:
                    payload["reasoning"]=new {effort=mode};
                    break;
                default:
                    payload["reasoning_effort"]=mode;
                    break;
            }
        }
    }
}
