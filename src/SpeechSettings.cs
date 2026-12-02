using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        void WireSpeechSettings()
        {
            Part<ComboBox>("SpeechSource").SelectionChanged+=delegate {
                Part<StackPanel>("SpeechCloudFields").Visibility=Part<ComboBox>("SpeechSource").SelectedIndex==1
                    ? Visibility.Visible : Visibility.Collapsed;
                UpdateWordSpeechSettings();
            };
            Part<ComboBox>("SpeechRegion").SelectionChanged+=delegate {UpdateWordSpeechSettings();};
            Part<ComboBox>("WordSpeechPicker").SelectionChanged+=delegate {UpdateWordSpeechSettings();};
            Part<PasswordBox>("SpeechSecret").PasswordChanged+=delegate { Part<TextBlock>("SpeechKeyHint").Text=""; };
            Click("ReuseSpeechKey",ChooseSpeechKey);
            var sources=Part<ComboBox>("SpeechKeyProfiles");
            sources.SelectionChanged+=delegate {
                var profile=sources.SelectedItem as ApiProfile;
                if(profile!=null)UseSpeechKey(profile);
            };
            sources.DropDownClosed+=delegate {sources.Visibility=Visibility.Collapsed;};
        }

        void OpenSpeechSettings()
        {
            Part<ComboBox>("SpeechSource").SelectedIndex=preferences.UseBailianSpeech ? 1 : 0;
            Part<PasswordBox>("SpeechSecret").Password=preferences.SpeechKey ?? "";
            Part<TextBlock>("SpeechKeyHint").Text="";
            var region=Part<ComboBox>("SpeechRegion");
            region.Items.Clear();
            region.Items.Add(new ComboBoxItem {Content="北京",Tag=BailianSpeech.Beijing});
            region.Items.Add(new ComboBoxItem {Content="新加坡",Tag=BailianSpeech.Singapore});
            SelectSpeechHost(preferences.SpeechHost);
            Part<ComboBox>("EnglishSpeechVoice").SelectedIndex=preferences.EnglishSpeechVoice=="loongandy_v3" ? 1 : 0;
            Part<ComboBox>("WordSpeechPicker").SelectedIndex=(int)preferences.WordSpeech;
            UpdateWordSpeechSettings();
        }

        void UpdateWordSpeechSettings()
        {
            bool cloud=Part<ComboBox>("SpeechSource").SelectedIndex==1;
            bool singapore=BailianSpeech.InSingapore(Part<ComboBox>("SpeechRegion").SelectedValue as string);
            var voices=Part<ComboBox>("EnglishSpeechVoice");
            ((ComboBoxItem)voices.Items[0]).Content=singapore ? "地域默认 · Andy 美式男声" : "地域默认 · Abby 美式女声";
            voices.IsEnabled=!singapore;
            Part<TextBlock>("VoiceRateHint").Text="CosyVoice v3 Flash · 按输入字符计费";
            var picker=Part<ComboBox>("WordSpeechPicker");
            var local=(ComboBoxItem)picker.Items[(int)WordSpeechMode.OfflineReading];
            local.Visibility=cloud && !singapore || picker.SelectedItem==local ? Visibility.Visible : Visibility.Collapsed;
            string hint;
            if(picker.SelectedIndex==(int)WordSpeechMode.VoiceDefault)hint="朗读单词时，由当前音色根据拼写选择读音。";
            else if(cloud && !singapore && picker.SelectedIndex!=(int)WordSpeechMode.OfflineReading)
                hint="浮窗选定单词读音时，优先使用百炼 Beth（按字符计费）。服务不可用或音素不匹配时用 Windows 英语语音。";
            else hint="浮窗选定一个读音时，使用 Windows 英语语音按音标朗读，离线免费。";
            Part<TextBlock>("WordSpeechHint").Text=hint;
        }

        void SelectSpeechHost(string hostName)
        {
            var region=Part<ComboBox>("SpeechRegion");
            if(!region.Items.Cast<ComboBoxItem>().Any(item=>Equals(item.Tag,hostName)))
            {
                string label=BailianSpeech.InSingapore(hostName) ? "新加坡业务空间" : "北京业务空间";
                region.Items.Add(new ComboBoxItem {Content=label,Tag=hostName,ToolTip=hostName});
            }
            region.SelectedValue=hostName;
        }

        static string SpeechProfileHost(string baseUrl)
        {
            Uri url;
            return Uri.TryCreate(baseUrl,UriKind.Absolute,out url) && url.Scheme=="https" && url.IsDefaultPort &&
                url.UserInfo.Length==0 && BailianSpeech.IsHost(url.IdnHost) ? url.IdnHost : null;
        }

        void UpdateSpeechReuse()
        {
            if(draft==null)return;
            bool hasEditedKey;
            using(var current=Part<PasswordBox>("Secret").SecurePassword)hasEditedKey=current.Length>0;
            bool available=draft.Profiles.Any(p=>!p.IsGoogle && (p==edited
                ? hasEditedKey && SpeechProfileHost(Part<TextBox>("BaseUrl").Text)!=null
                : !String.IsNullOrWhiteSpace(p.StoredKey) && SpeechProfileHost(p.BaseUrl)!=null));
            var button=Part<Button>("ReuseSpeechKey");
            button.IsEnabled=available;
            button.ToolTip=available ? "将百炼翻译配置的密钥和地域填入此处" : "已有百炼翻译配置并填写密钥后可复用";
        }

        void ChooseSpeechKey()
        {
            StoreProfileFields();
            var choices=draft.Profiles.Where(p=>!p.IsGoogle && !String.IsNullOrWhiteSpace(p.StoredKey) && SpeechProfileHost(p.BaseUrl)!=null).ToList();
            if(choices.Count==1){UseSpeechKey(choices[0]);return;}
            if(choices.Count==0){UpdateSpeechReuse();return;}
            var sources=Part<ComboBox>("SpeechKeyProfiles");
            sources.ItemsSource=choices;sources.SelectedIndex=-1;
            sources.Visibility=Visibility.Visible;sources.Focus();sources.IsDropDownOpen=true;
        }

        void UseSpeechKey(ApiProfile profile)
        {
            Part<PasswordBox>("SpeechSecret").Password=profile.StoredKey;
            SelectSpeechHost(SpeechProfileHost(profile.BaseUrl));
            Part<TextBlock>("SpeechKeyHint").Text="已填入，保存后生效";
        }
    }
}
