using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows.Input;
using Forms = System.Windows.Forms;

namespace Pisces
{
    internal enum AutoMorphMode { Off, PreferLocal, Always }
    internal enum EmptySelectionAction { OpenMain, Notify, DoNothing }
    internal enum WordSpeechMode { FollowReading, OfflineReading, VoiceDefault }

    internal sealed class Preferences
    {
        const string Header = "Pisces/settings/2\n", OldHeader = "Pisces/settings/1\n";
        public const string DefaultModel = "gemini-4-hydrogen";
        public List<ApiProfile> Profiles { get; set; }
        public string ActiveId { get; set; }
        public string SelectKey { get; set; }
        public string SnipKey { get; set; }
        public bool MergeShortcuts { get; set; }
        public EmptySelectionAction EmptySelection { get; set; }
        [ScriptIgnore] public string[] ActiveShortcuts { get {return MergeShortcuts ? new[]{SelectKey} : new[]{SelectKey,SnipKey};} }
        public bool ExpandWords { get; set; }
        public AutoMorphMode AutoMorph {get;set;}
        public int ExampleCount { get; set; }
        public bool ShowTokenUsage { get; set; }
        public bool ReduceDesktopMotion { get; set; }
        public bool RhineTheme { get; set; }
        public bool UiSounds { get; set; }
        public int UiSoundVolume { get; set; }
        public int AppearanceVersion { get; set; }
        public bool SolidDesktopBackground { get; set; }
        public string FirstLanguage { get; set; }
        public string SecondLanguage { get; set; }
        public bool UseBailianSpeech { get; set; }
        public string SpeechKey { get; set; }
        public string SpeechHost { get; set; }
        public string EnglishSpeechVoice {get;set;}
        public WordSpeechMode WordSpeech {get;set;}
        public GlassMode Glass {get;set;}
        public bool CompatibleRecording {get;set;}
        public CaptureMode Capture {get;set;}
        [ScriptIgnore] public ApiProfile Active { get { return Profiles.FirstOrDefault(p=>p.Id==ActiveId); } }
        [ScriptIgnore] public string ActiveRoute { get { var p=Active; return p==null?null:p.Route; } }
        public Preferences()
        {
            RhineTheme=true;
            UiSounds=true;
            UiSoundVolume=40;
            Profiles=new List<ApiProfile>();
            SelectKey="Ctrl+Alt+L"; SnipKey="Ctrl+Alt+S"; ExpandWords=true; ExampleCount=1; ShowTokenUsage=false;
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
            if(content!=null && content.StartsWith(Header,StringComparison.Ordinal))
            {
                settings=json.Deserialize<Preferences>(content.Substring(Header.Length)) ?? new Preferences();
                // Unversioned preview builds saved the old off-by-default switch.
                // Once a user saves this appearance, an explicit opt-out survives upgrades.
                if(settings.AppearanceVersion < 1)settings.RhineTheme=true;
                if(settings.Profiles==null)settings.Profiles=new List<ApiProfile>();
                foreach(var profile in settings.Profiles)
                {
                    if(profile==null || profile.Protocol!="chat")continue;
                    var oldName=System.Text.RegularExpressions.Regex.Match(profile.Name??"",@"^自定义 · OpenAI 兼容( [1-9][0-9]*)?$");
                    if(!oldName.Success)continue;
                    string name="自定义"+oldName.Groups[1].Value;
                    profile.Name=settings.Profiles.Any(p=>p!=null && p.Name==name)?ApiProfile.AvailableName("自定义",settings.Profiles.Where(p=>p!=null)):name;
                }
            }
            else if(!String.IsNullOrWhiteSpace(content))
            {
                // Both legacy formats stored a single Google configuration.
                var google=ApiProfile.Create("Google Gemini");
                settings.Profiles.Add(google);
                settings.ActiveId=google.Id;
                if(content.StartsWith(OldHeader,StringComparison.Ordinal))
                {
                    var old=json.Deserialize<Legacy>(content.Substring(OldHeader.Length));
                    if(old==null)throw new ArgumentException("配置文件内容无效。");
                    google.StoredKey=old.StoredKey;
                    google.Model=old.Model;
                    settings.ExpandWords=old.ExpandWords;
                    settings.SelectKey=old.SelectKey;
                    settings.SnipKey=old.SnipKey;
                }
                else google.StoredKey=content;
            }
            if(!TranslationLanguage.Supports(settings.FirstLanguage))
                settings.FirstLanguage=settings.SecondLanguage==TranslationLanguage.DefaultFirst ? TranslationLanguage.DefaultSecond : TranslationLanguage.DefaultFirst;
            if(!TranslationLanguage.Supports(settings.SecondLanguage) || settings.SecondLanguage==settings.FirstLanguage)
                settings.SecondLanguage=settings.FirstLanguage==TranslationLanguage.DefaultSecond ? TranslationLanguage.DefaultFirst : TranslationLanguage.DefaultSecond;
            settings.Validate();
            return settings;
        }
        public string Encode()
        {
            AppearanceVersion=Math.Max(1,AppearanceVersion);
            return Header + new JavaScriptSerializer().Serialize(this);
        }
        public void Validate()
        {
            if(!TranslationLanguage.Supports(FirstLanguage) || !TranslationLanguage.Supports(SecondLanguage))
                throw new ArgumentException("请选择第一语言和第二语言。");
            if(FirstLanguage==SecondLanguage)throw new ArgumentException("请选择两种不同的翻译语言。");
            if(!Enum.IsDefined(typeof(EmptySelectionAction),EmptySelection))EmptySelection=EmptySelectionAction.OpenMain;
            if(!Enum.IsDefined(typeof(AutoMorphMode),AutoMorph))AutoMorph=AutoMorphMode.Off;
            if(!Enum.IsDefined(typeof(WordSpeechMode),WordSpeech))WordSpeech=WordSpeechMode.FollowReading;
            if(!Enum.IsDefined(typeof(GlassMode),Glass))Glass=GlassMode.Auto;
            if(!Enum.IsDefined(typeof(CaptureMode),Capture))Capture=CaptureMode.Auto;
            if(CompatibleRecording){Capture=CaptureMode.Compatible;CompatibleRecording=false;}
            if(EnglishSpeechVoice!="loongandy_v3")EnglishSpeechVoice=null;
            if(ExampleCount!=2)ExampleCount=1;
            UiSoundVolume=Math.Max(0,Math.Min(100,UiSoundVolume));
            SpeechKey=(SpeechKey ?? "").Trim();
            SpeechHost=String.IsNullOrEmpty(SpeechHost) ? BailianSpeech.Beijing : SpeechHost.ToLowerInvariant();
            if(!BailianSpeech.IsHost(SpeechHost))throw new ArgumentException("请选择有效的百炼语音地域。");
            if(UseBailianSpeech && (SpeechKey.Length==0 || SpeechKey.Any(Char.IsWhiteSpace) || SpeechKey.Any(Char.IsControl)))
                throw new ArgumentException("请填写百炼语音 API Key，或点击复用已有的百炼 Key。");
            if(Profiles==null || Profiles.Any(p=>p==null) || (Profiles.Count==0 ? ActiveId!=null : !Profiles.Any(p=>p.Id==ActiveId))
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
            return FromKey(key,mask);
        }
        public static Shortcut FromKey(Key key,uint mask)
        {
            int vk = KeyInterop.VirtualKeyFromKey(key);
            if (!Enum.IsDefined(typeof(Key),key) || vk<=0 || vk>254 || IsModifier(key) ||
                (mask==0 && (key<Key.F1 || key>Key.F24))) throw Invalid();
            string label=new KeyConverter().ConvertToInvariantString(key);
            string mods=ModifierNames(mask);
            return new Shortcut {Name=mods.Length==0?label:mods+"+"+label,Modifiers=mask,VirtualKey=(Forms.Keys)vk};
        }
        public static string ModifierNames(uint mask)
        {
            var labels=new List<string>();
            if ((mask & 2)!=0) labels.Add("Ctrl");
            if ((mask & 1)!=0) labels.Add("Alt");
            if ((mask & 4)!=0) labels.Add("Shift");
            if ((mask & 8)!=0) labels.Add("Win");
            return String.Join("+",labels);
        }
        public static bool IsModifier(Key key)
        {
            return key==Key.LeftCtrl || key==Key.RightCtrl || key==Key.LeftAlt || key==Key.RightAlt ||
                key==Key.LeftShift || key==Key.RightShift || key==Key.LWin || key==Key.RWin;
        }
        static ArgumentException Invalid() { return new ArgumentException("请同时按下修饰键和一个主键，或单独按 F1–F24。"); }
    }
}
