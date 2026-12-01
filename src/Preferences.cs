using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace Pisces
{
    internal sealed class Preferences
    {
        const string Header = "Pisces/settings/2\n", OldHeader = "Pisces/settings/1\n";
        public const string DefaultModel = "gemini-4-hydrogen";
        public List<ApiProfile> Profiles { get; set; }
        public string ActiveId { get; set; }
        public string SelectKey { get; set; }
        public string SnipKey { get; set; }
        public bool ExpandWords { get; set; }
        public bool ShowTokenUsage { get; set; }
        public string FirstLanguage { get; set; }
        public string SecondLanguage { get; set; }
        public bool UseBailianSpeech { get; set; }
        public string SpeechKey { get; set; }
        public string SpeechHost { get; set; }
        [ScriptIgnore] public ApiProfile Active { get { return Profiles.FirstOrDefault(p=>p.Id==ActiveId); } }
        [ScriptIgnore] public string ActiveRoute { get { var p=Active; return p==null?null:p.Route; } }
        public Preferences()
        {
            var google=ApiProfile.Create("Google Gemini");
            Profiles=new List<ApiProfile>{google};
            ActiveId=google.Id;
            SelectKey="Ctrl+Alt+L"; SnipKey="Ctrl+Alt+S"; ExpandWords=true; ShowTokenUsage=true;
            FirstLanguage=TranslationLanguage.DefaultFirst;SecondLanguage=TranslationLanguage.DefaultSecond;
            SpeechHost=BailianSpeech.Beijing;
        }
        sealed class Legacy
        {
            public string StoredKey { get; set; }
            public string Model { get; set; }
            public string SelectKey { get; set; }
            public string SnipKey { get; set; }
            public bool ExpandWords { get; set; }
        }
        public static Preferences Decode(string content)
        {
            var json=new JavaScriptSerializer();
            var settings=new Preferences();
            if(content.StartsWith(Header,StringComparison.Ordinal))
                settings=json.Deserialize<Preferences>(content.Substring(Header.Length));
            else if(content.StartsWith(OldHeader,StringComparison.Ordinal))
            {
                var old=json.Deserialize<Legacy>(content.Substring(OldHeader.Length));
                settings.Active.StoredKey=old.StoredKey;
                settings.Active.Model=old.Model;
                settings.ExpandWords=old.ExpandWords;
                settings.SelectKey=old.SelectKey;
                settings.SnipKey=old.SnipKey;
            }
            else settings.Active.StoredKey=content;
            if(!TranslationLanguage.Supports(settings.FirstLanguage))
                settings.FirstLanguage=settings.SecondLanguage==TranslationLanguage.DefaultFirst ? TranslationLanguage.DefaultSecond : TranslationLanguage.DefaultFirst;
            if(!TranslationLanguage.Supports(settings.SecondLanguage) || settings.SecondLanguage==settings.FirstLanguage)
                settings.SecondLanguage=settings.FirstLanguage==TranslationLanguage.DefaultSecond ? TranslationLanguage.DefaultFirst : TranslationLanguage.DefaultSecond;
            settings.Validate();
            return settings;
        }
        public string Encode() { return Header + new JavaScriptSerializer().Serialize(this); }
        public void Validate()
        {
            if(!TranslationLanguage.Supports(FirstLanguage) || !TranslationLanguage.Supports(SecondLanguage))
                throw new ArgumentException("请选择第一语言和第二语言。");
            if(FirstLanguage==SecondLanguage)throw new ArgumentException("请选择两种不同的翻译语言。");
            SpeechKey=(SpeechKey ?? "").Trim();
            SpeechHost=String.IsNullOrEmpty(SpeechHost) ? BailianSpeech.Beijing : SpeechHost.ToLowerInvariant();
            if(!BailianSpeech.IsHost(SpeechHost))throw new ArgumentException("请选择有效的百炼语音地域。");
            if(UseBailianSpeech && (SpeechKey.Length==0 || SpeechKey.Any(Char.IsWhiteSpace) || SpeechKey.Any(Char.IsControl)))
                throw new ArgumentException("请填写百炼语音 API Key，或点击复用已有的百炼 Key。");
            if(Profiles==null || (Profiles.Count==0 ? ActiveId!=null : !Profiles.Any(p=>p.Id==ActiveId))
                || Profiles.Select(p=>p.Id).Distinct().Count()!=Profiles.Count)
                throw new ArgumentException("请选择一个 API 配置。");
            foreach(var profile in Profiles) profile.Validate(profile.Id==ActiveId);
            SelectKey = Shortcut.Parse(SelectKey).Name;
            SnipKey = Shortcut.Parse(SnipKey).Name;
            if (SelectKey == SnipKey) throw new ArgumentException("划词和截图需要使用不同的快捷键。");
        }
    }

    internal sealed class Shortcut
    {
        public string Name;
        public uint Modifiers;
        public Forms.Keys VirtualKey;
        public static Shortcut Parse(string text)
        {
            var parts = (text ?? "").Split('+');
            var labels = new List<string>();
            uint mask = 0;
            for (int i=0; i<parts.Length-1; i++)
            {
                uint bit;
                switch (parts[i].Trim().ToUpperInvariant())
                {
                    case "CTRL": case "CONTROL": bit=2; break;
                    case "ALT": bit=1; break;
                    case "SHIFT": bit=4; break;
                    case "WIN": case "WINDOWS": bit=8; break;
                    default: throw Invalid();
                }
                if ((mask & bit) != 0) throw Invalid();
                mask |= bit;
            }
            var converter = new KeyConverter();
            Key key;
            try { key = (Key)converter.ConvertFromInvariantString(parts[parts.Length-1].Trim().ToUpperInvariant()); }
            catch (Exception ex) { if (!(ex is NotSupportedException || ex is ArgumentException || ex is FormatException)) throw; throw Invalid(); }
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (!Enum.IsDefined(typeof(Key),key) || vk<=0 || vk>254 || IsModifier(key) ||
                (mask==0 && (key<Key.F1 || key>Key.F24))) throw Invalid();
            if ((mask & 2)!=0) labels.Add("Ctrl");
            if ((mask & 1)!=0) labels.Add("Alt");
            if ((mask & 4)!=0) labels.Add("Shift");
            if ((mask & 8)!=0) labels.Add("Win");
            labels.Add(converter.ConvertToInvariantString(key));
            return new Shortcut { Name=String.Join("+",labels), Modifiers=mask, VirtualKey=(Forms.Keys)vk };
        }
        public static bool IsModifier(Key key)
        {
            return key==Key.LeftCtrl || key==Key.RightCtrl || key==Key.LeftAlt || key==Key.RightAlt ||
                key==Key.LeftShift || key==Key.RightShift || key==Key.LWin || key==Key.RWin;
        }
        static ArgumentException Invalid() { return new ArgumentException("请输入组合键，例如 Ctrl+Shift+L，或单独使用功能键。"); }
    }
}
