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
        ApiProfile previousProfile,pendingProfile;
        bool choosingProvider;
        CancellationTokenSource catalogRequest;
        bool filling;
        List<string> models=new List<string>();
        readonly Dictionary<ApiProfile,List<string>> catalogs=new Dictionary<ApiProfile,List<string>>();
        readonly DispatcherTimer searchDelay=new DispatcherTimer(DispatcherPriority.Background) { Interval=TimeSpan.FromMilliseconds(120) };
        bool composing, searching,showAllMatches,catalogAttempted;
        bool updatingThinking;

        void WireApiSettings()
        {
            var choices=Part<StackPanel>("ProviderChoices");
            foreach(var group in ApiProfile.Presets.GroupBy(p=>p.Group))
            {
                if(group.Key!=null)choices.Children.Add(new TextBlock {Text=group.Key,Style=(Style)choices.FindResource("Hint"),
                    Margin=new Thickness(0,6,0,2)});
                var row=new UniformGrid {Columns=3,HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(0,3,0,6)};
                row.SizeChanged+=delegate {row.Columns=Math.Max(1,Math.Min(3,(int)(row.ActualWidth/126)));};
                foreach(var preset in group)
                {
                    var button=new Button {Content=preset.Name,MinHeight=34,Margin=new Thickness(0,0,6,5)};
                    button.Click+=delegate {AddApi(preset.Name);};
                    row.Children.Add(button);
                }
                choices.Children.Add(row);
            }
            Click("AddProfile",OpenProviderPicker);
            Click("RemoveProfile",delegate {
                if(edited==null) return;
                int index=draft.Profiles.IndexOf(edited);
                if(index<0) return;
                if(edited==previousProfile)previousProfile=null;
                if(edited==pendingProfile)pendingProfile=previousProfile=null;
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
        void OpenProviderPicker()
        {
            if(choosingProvider || pendingProfile!=null)return;
            StoreProfileFields();
            previousProfile=edited;
            choosingProvider=true;
            CloseModelSearch();
            UpdateServiceEditor();
            settingsScroll.ToTop();
            Part<StackPanel>("ProviderChoices").MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        bool CancelServiceAddition()
        {
            bool creating=pendingProfile!=null && edited==pendingProfile;
            if(settingsSection!="Models" || (!choosingProvider && !creating))return false;
            if(pendingProfile!=null){draft.Profiles.Remove(pendingProfile);catalogs.Remove(pendingProfile);}
            var previous=previousProfile!=null && draft.Profiles.Contains(previousProfile)
                ? previousProfile : draft.Profiles.FirstOrDefault();
            choosingProvider=false;pendingProfile=previousProfile=null;
            ShowProfile(previous);
            Part<TextBlock>("SettingsError").Text="";
            FocusSetting("Models","AddProfile");
            return true;
        }
        void UpdateServiceEditor()
        {
            bool creating=pendingProfile!=null && edited==pendingProfile;
            bool adding=choosingProvider || creating;
            Part<Border>("CurrentServiceCard").Visibility=adding?Visibility.Collapsed:Visibility.Visible;
            Part<Border>("AddProviderPanel").Visibility=adding?Visibility.Visible:Visibility.Collapsed;
            Part<TextBlock>("AddServiceTitle").Text=creating?"添加服务 · "+pendingProfile.Name:"添加服务";
            Part<StackPanel>("ProviderChoices").Visibility=choosingProvider?Visibility.Visible:Visibility.Collapsed;
            Part<Grid>("ProfileFields").Visibility=!choosingProvider && edited!=null?Visibility.Visible:Visibility.Collapsed;
            Grid.SetRow(Part<Border>("ConnectionCard"),creating?0:1);
            Grid.SetRow(Part<Border>("ModelCard"),creating?1:0);
            var save=Part<Button>("Save");
            save.Visibility=choosingProvider && settingsSection=="Models"?Visibility.Collapsed:Visibility.Visible;
            save.Content=creating && settingsSection=="Models"?"保存并使用":"保存设置";
            save.ToolTip=save.Content+" (Ctrl+S)";
            Part<Button>("Cancel").Content=adding && settingsSection=="Models"?"取消添加":"取消";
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
            if(!choosingProvider)return;
            var profile=ApiProfile.Create(template);
            profile.Name=ApiProfile.AvailableName(template,draft.Profiles);
            draft.Profiles.Add(profile);
            choosingProvider=false;pendingProfile=profile;
            ShowProfile(profile);
            Part<CheckBox>("ConnectionDetails").IsChecked=true;
            settingsScroll.ToTop();
            if(String.IsNullOrEmpty(profile.BaseUrl))Part<TextBox>("BaseUrl").Focus();
            else Part<PasswordBox>("Secret").Focus();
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
                Part<DockPanel>("CurrentProfileRow").Visibility=profile==null?Visibility.Collapsed:Visibility.Visible;
                UpdateServiceEditor();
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
                string guidance=protocol==ThinkingProtocol.Toggle ? "日常翻译建议关闭思考。遇到错译或格式问题时，可以开启。" :
                    protocol==ThinkingProtocol.Gemini ? "日常翻译建议选「低」。遇到错译或格式问题时，可以提高一档。" :
                    "日常翻译建议选「关闭」或「低」。遇到错译或格式问题时，可以提高一档。";
                Part<TextBlock>("ThinkingHint").Text=protocol==ThinkingProtocol.TranslationOnly
                    ? "此模型需要专用翻译接口。当前划词流程可选 qwen-flash。"
                    : guidance+"\n"+(protocol==ThinkingProtocol.Budget
                        ? "低、中、高分别最多使用 512、2048、8192 个思考 token，具体支持取决于模型。"
                        : "档位按模型分别保存。「跟随模型」使用服务商默认设置。");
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
        void EndApiSettings() { CloseModelSearch(); CancelCatalog(); catalogs.Clear(); edited=null; draft=null; choosingProvider=false;pendingProfile=previousProfile=null; }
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
