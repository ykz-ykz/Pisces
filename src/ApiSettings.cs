using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        Preferences draft;
        ApiProfile edited;
        CancellationTokenSource catalogRequest;
        bool filling;
        List<string> models=new List<string>();
        readonly Dictionary<ApiProfile,List<string>> catalogs=new Dictionary<ApiProfile,List<string>>();
        readonly DispatcherTimer searchDelay=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(120) };
        bool composing, searching,showAllMatches,catalogAttempted;
        bool updatingThinking;

        void WireApiSettings()
        {
            var presets=Part<ComboBox>("ProviderPreset");
            presets.ItemsSource=ApiProfile.Presets.Select(p=>p.Name).ToArray();
            Click("AddProfile",delegate {
                Part<StackPanel>("AddProviderPanel").Visibility=Visibility.Visible;
                if(presets.SelectedIndex<0)presets.SelectedIndex=0;
                presets.Focus();presets.IsDropDownOpen=true;
            });
            Click("CancelProvider",delegate {HideProviderPicker();Part<Button>("AddProfile").Focus();});
            Click("ConfirmProvider",delegate {
                var name=presets.SelectedItem as string;
                if(name==null)return;
                HideProviderPicker();AddApi(name);
                Part<PasswordBox>("Secret").Focus();
            });
            Click("RemoveProfile",delegate {
                if(edited==null) return;
                int index=draft.Profiles.IndexOf(edited);
                draft.Profiles.RemoveAt(index);
                ShowProfile(draft.Profiles.ElementAtOrDefault(Math.Min(index,draft.Profiles.Count-1)));
            });
            Part<ComboBox>("ProfilePicker").SelectionChanged+=delegate {
                var selected=Part<ComboBox>("ProfilePicker").SelectedItem as ApiProfile;
                if(filling || selected==null || selected==edited) return;
                bool renamed=edited!=null && edited.Name!=Part<TextBox>("ProfileName").Text.Trim();
                StoreProfileFields();
                ShowProfile(selected,renamed);
            };
            Click("RefreshModels",async delegate {await RefreshModels();});
            Part<TextBox>("BaseUrl").TextChanged+=delegate { ConnectionEdited(); };
            Part<PasswordBox>("Secret").PasswordChanged+=delegate { ConnectionEdited(); };
            Part<ComboBox>("ThinkingPicker").SelectionChanged+=delegate(object sender,SelectionChangedEventArgs e) {
                if(filling || updatingThinking || edited==null || e.AddedItems.Count!=1)return;
                StoreThinking(((KeyValuePair<string,string>)e.AddedItems[0]).Key);
                SetVerifiedHint(Part<TextBox>("ModelId").Text);
            };
            WireModelSearch();
        }
        void HideProviderPicker()
        {
            Part<ComboBox>("ProviderPreset").IsDropDownOpen=false;
            Part<StackPanel>("AddProviderPanel").Visibility=Visibility.Collapsed;
        }
        void WireModelSearch()
        {
            var input=Part<TextBox>("ModelId");
            var list=Part<ListBox>("ModelChoices");
            var popup=Part<Popup>("ModelPopup");
            searchDelay.Tick+=delegate {
                searchDelay.Stop();
                if(searching && !composing && input.IsKeyboardFocused) ShowMatches(false);
            };
            input.TextChanged+=delegate {
                if(filling || edited==null) return;
                ShowThinking();
                SetVerifiedHint(input.Text);
                if(!input.IsKeyboardFocused) return;
                searching=true;
                searchDelay.Stop();
                if(!composing) searchDelay.Start();
            };
            TextCompositionManager.AddPreviewTextInputStartHandler(input,delegate {
                composing=true; searchDelay.Stop(); popup.IsOpen=false;
            });
            TextCompositionManager.AddPreviewTextInputHandler(input,delegate {
                composing=false;
                if(searching) {searchDelay.Stop(); searchDelay.Start();}
            });
            KeyboardFocusChangedEventHandler focusLeft=delegate {
                Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate {
                    if(!input.IsKeyboardFocusWithin && !list.IsKeyboardFocusWithin)CloseModelSearch();
                }));
            };
            input.LostKeyboardFocus+=focusLeft;
            list.LostKeyboardFocus+=focusLeft;
            Click("ModelMenu",delegate {
                input.Focus();
                if(popup.IsOpen) CloseModelSearch(); else ShowMatches(true);
            });
            input.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(composing || e.Key==Key.ImeProcessed) return;
                if(e.Key==Key.Down || e.Key==Key.Up)
                {
                    if(!popup.IsOpen) ShowMatches(false);
                    if(!popup.IsOpen) return;
                    list.SelectedIndex=Math.Max(0,Math.Min(list.Items.Count-1,list.SelectedIndex+(e.Key==Key.Down?1:-1)));
                    list.ScrollIntoView(list.SelectedItem);
                }
                else if(popup.IsOpen && e.Key==Key.Enter) ChooseModel(list.SelectedItem as string);
                else if(popup.IsOpen && e.Key==Key.Escape) CloseModelSearch();
                else return;
                e.Handled=true;
            };
            list.PreviewMouseLeftButtonDown+=delegate(object sender,MouseButtonEventArgs e) {
                var item=ItemsControl.ContainerFromElement(list,e.OriginalSource as DependencyObject) as ListBoxItem;
                if(item==null) return;
                ChooseModel(item.Content as string);
                e.Handled=true;
            };
            list.PreviewKeyDown+=delegate(object sender,KeyEventArgs e) {
                if(e.Key==Key.Escape)CloseModelSearch();
                else if(e.Key==Key.Enter)ChooseModel(list.SelectedItem as string);
                else return;
                input.Focus();e.Handled=true;
            };
        }
        void ChooseModel(string model)
        {
            var input=Part<TextBox>("ModelId");
            if(model!=null) {input.Text=model; input.CaretIndex=model.Length;}
            CloseModelSearch();
        }
        void CloseModelSearch()
        {
            searching=composing=false;
            searchDelay.Stop();
            Part<Popup>("ModelPopup").IsOpen=false;
        }
        void ShowMatches(bool all)
        {
            searchDelay.Stop();
            if(!editing || edited==null)return;
            searching=true;showAllMatches=all;
            if(!catalogAttempted && !catalogs.ContainsKey(edited))
            {
                AutoLoadModels();return;
            }
            var list=Part<ListBox>("ModelChoices");
            string query=Part<TextBox>("ModelId").Text.Trim();
            list.ItemsSource=all || query.Length==0?models:models.Where(id=>id.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0).ToList();
            list.SelectedIndex=-1;
            Part<Popup>("ModelPopup").IsOpen=list.Items.Count>0;
        }
        void OpenApiSettings()
        {
            draft=Preferences.Decode(preferences.Encode());
            ShowProfile(draft.Active);
        }
        void AddApi(string template)
        {
            StoreProfileFields();
            var profile=ApiProfile.Create(template);
            int suffix=2;
            while(draft.Profiles.Any(p=>p.Name==profile.Name)) profile.Name=template+" "+suffix++;
            draft.Profiles.Add(profile);
            ShowProfile(profile);
            Part<CheckBox>("ConnectionDetails").IsChecked=true;
        }
        void ShowProfile(ApiProfile profile,bool rebuildPicker=true)
        {
            CancelCatalog();
            CloseModelSearch();
            filling=true;
            try
            {
                edited=profile;
                catalogAttempted=false;
                var picker=Part<ComboBox>("ProfilePicker");
                if(rebuildPicker) {picker.ItemsSource=draft.Profiles.ToArray(); picker.SelectedItem=profile;}
                Part<Button>("RemoveProfile").IsEnabled=profile!=null;
                Part<StackPanel>("ProfileFields").Visibility=profile==null?Visibility.Collapsed:Visibility.Visible;
                Part<TextBlock>("NoProfiles").Visibility=profile==null?Visibility.Visible:Visibility.Collapsed;
                if(profile==null)
                {
                    Part<PasswordBox>("Secret").Clear();
                    Part<TextBox>("ModelId").Clear();
                    models=new List<string>();
                    return;
                }
                Part<TextBox>("ProfileName").Text=profile.Name;
                Part<TextBox>("BaseUrl").Text=profile.BaseUrl;
                Part<TextBox>("BaseUrl").IsReadOnly=profile.IsGoogle;
                Part<PasswordBox>("Secret").Password=profile.StoredKey??"";
                Part<TextBlock>("KeyHint").Text=profile.IsGoogle && profile.ApiKey().Length>0 && String.IsNullOrEmpty(profile.StoredKey)
                    ?"使用 Google 环境变量密钥。":"密钥仅在此 Windows 账户加密保存。";
                Part<CheckBox>("ConnectionDetails").IsChecked=!profile.HasCredentials();
                models=new List<string>();
                Part<TextBox>("ModelId").Text=profile.Model;
                ShowThinking();
                SetVerifiedHint(profile.Model);
            }
            finally { filling=false; UpdateSpeechReuse(); }
            List<string> cached;
            if(catalogs.TryGetValue(profile,out cached)) ApplyCatalog(cached);
            else Part<TextBlock>("CatalogHint").Text=profile.HasCredentials()?"输入关键词或展开目录，也可直接填写模型 ID。":"填写密钥后可加载目录，也可直接填写模型 ID。";
        }
        async void AutoLoadModels() { await RefreshModels(); }
        void ShowThinking()
        {
            string model=edited.ModelId(Part<TextBox>("ModelId").Text);
            var protocol=ThinkingMode.Protocol(edited.IsGoogle,Part<TextBox>("BaseUrl").Text,model);
            var options=ThinkingMode.Choices(protocol);
            var picker=Part<ComboBox>("ThinkingPicker");
            updatingThinking=true;
            try
            {
                picker.ItemsSource=options;
                string mode=edited.ModeFor(model);
                picker.SelectedValue=options.ContainsKey(mode)?mode:"default";
                picker.IsEnabled=model.Length>0 && options.Count>1;
                Part<TextBlock>("ThinkingHint").Text=protocol==ThinkingProtocol.TranslationOnly
                    ?"此模型需要专用翻译接口。当前划词流程可选 qwen-flash。"
                    : protocol==ThinkingProtocol.Budget ? "低、中、高分别最多使用 512、2048、8192 个思考 token，具体支持取决于模型。"
                    : "档位按模型分别保存。选「跟随模型」使用服务商默认设置。";
            }
            finally {updatingThinking=false;}
        }
        void StoreThinking(string mode)
        {
            string model=edited.ModelId(Part<TextBox>("ModelId").Text);
            if(model.Length==0 || mode==null)return;
            if(mode=="default")
            {
                if(edited.ThinkingByModel!=null)edited.ThinkingByModel.Remove(model);
                return;
            }
            if(edited.ThinkingByModel==null)edited.ThinkingByModel=new Dictionary<string,string>();
            edited.ThinkingByModel[model]=mode;
        }
        void SetVerifiedHint(string model)
        {
            bool verified=edited!=null && edited.Verified.Contains(edited.VerificationKey(edited.ModelId(model))) &&
                edited.BaseUrl==Part<TextBox>("BaseUrl").Text.Trim().TrimEnd('/') &&
                edited.StoredKey==Part<PasswordBox>("Secret").Password.Trim();
            Part<TextBlock>("VerifiedHint").Visibility=verified?Visibility.Visible:Visibility.Collapsed;
        }
        void StoreProfileFields()
        {
            if(edited==null) return;
            string url=Part<TextBox>("BaseUrl").Text.Trim().TrimEnd('/');
            string key=Part<PasswordBox>("Secret").Password.Trim();
            if(url!=edited.BaseUrl || key!=edited.StoredKey) { edited.Revision++; edited.Verified.Clear(); }
            edited.BaseUrl=url; edited.StoredKey=key;
            edited.Name=Part<TextBox>("ProfileName").Text.Trim();
            edited.Model=edited.ModelId(Part<TextBox>("ModelId").Text);
            StoreThinking(Part<ComboBox>("ThinkingPicker").SelectedValue as string);
        }
        void ConnectionEdited()
        {
            if(filling || !editing || edited==null) return;
            ShowThinking();
            UpdateSpeechReuse();
            CancelCatalog();
            catalogs.Remove(edited);
            catalogAttempted=false;
            CloseModelSearch();
            models=new List<string>();
            SetVerifiedHint(Part<TextBox>("ModelId").Text);
            Part<TextBlock>("CatalogHint").Text="连接已更改，可刷新目录或填写模型 ID。";
        }
        void ApplyCatalog(List<string> list)
        {
            models=list;
            Part<TextBlock>("CatalogHint").Text=list.Count==0?"目录为空，可直接填写模型或接入点 ID。":list.Count+" 个候选模型 · 可搜索或手填 ID";
            if(searching && !composing && Part<TextBox>("ModelId").IsKeyboardFocused) ShowMatches(showAllMatches);
        }
        async Task RefreshModels()
        {
            if(edited==null) return;
            CancelCatalog();
            catalogAttempted=true;
            StoreProfileFields();
            var hint=Part<TextBlock>("CatalogHint");
            if(!edited.HasCredentials()) { hint.Text="填写密钥后点刷新，或直接输入模型 ID。"; return; }
            using(var operation=new CancellationTokenSource())
            {
                catalogRequest=operation;
                hint.Text="正在获取模型…";
                try
                {
                    var profile=edited;
                    // Read one consistent endpoint/key pair while the editor is still on the UI thread.
                    var connection=new ApiProfile { Name=profile.Name, Protocol=profile.Protocol, BaseUrl=profile.BaseUrl,
                        StoredKey=profile.ApiKey(), Model=profile.Model };
                    var list=await Task.Run(()=>ModelApi.Models(connection,operation.Token));
                    if(catalogRequest!=operation) return;
                    catalogs[profile]=list;
                    ApplyCatalog(list);
                }
                catch(Exception ex)
                {
                    if(catalogRequest!=operation) return;
                    hint.Text=(ex is ArgumentException || ex is InvalidOperationException?ex.Message:"获取目录失败。")+" 可手填模型 ID。";
                }
                finally { if(catalogRequest==operation) catalogRequest=null; }
            }
        }
        void CancelCatalog()
        {
            if(catalogRequest!=null) {catalogRequest.Cancel(); catalogRequest=null;}
        }
        void EndApiSettings() { CloseModelSearch(); CancelCatalog(); catalogs.Clear(); edited=null; draft=null; }
        void MarkVerified(ApiProfile used)
        {
            var profile=preferences.Profiles.FirstOrDefault(p=>p.Route==used.Route);
            string key=used.VerificationKey(used.Model);
            if(profile==null || profile.Verified.Contains(key)) return;
            profile.Verified.Add(key);
            if(draft!=null)
            {
                var copy=draft.Profiles.FirstOrDefault(p=>p.Route==used.Route);
                if(copy!=null && !copy.Verified.Contains(key)) copy.Verified.Add(key);
                if(edited==copy && copy!=null) SetVerifiedHint(Part<TextBox>("ModelId").Text);
            }
            try { Credentials.Save(preferences.Encode()); }
            catch(System.IO.IOException) { }
            catch(UnauthorizedAccessException) { }
            catch(System.Security.Cryptography.CryptographicException) { }
        }
    }
}
