using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        MorphSection morphPanel;
        Action focusedMorphLinkInk;
        CancellationTokenSource morphRequest;
        internal Func<string,CancellationToken,Task<MorphLesson>> GenerateMorph;
        internal AutoMorphMode AutoMorph;
        internal event Action<FamilyWord> FamilyRequested;
        internal event Action<string,string,MorphIndex,MorphLesson> AtlasRequested;
        long nextAtlasOpen;
        internal bool OpenDictionaryOnDisplay;
        static readonly ControlTemplate morphButton=MakeMorphTemplate();

        static ControlTemplate MakeMorphTemplate()
        {
            var edge=new FrameworkElementFactory(typeof(Border));
            edge.SetValue(Border.BackgroundProperty,Brushes.Transparent);
            edge.SetValue(Border.PaddingProperty,new TemplateBindingExtension(Control.PaddingProperty));
            edge.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            return new ControlTemplate(typeof(Button)){VisualTree=edge};
        }
        Button MorphLink(string text,string name,Action click,string hint=null)
        {
            var caption=Label(13);
            caption.Foreground=line.Foreground;
            caption.Inlines.Add(new Run(text){FontWeight=hint==null ? FontWeights.Normal : FontWeights.SemiBold});
            if(!String.IsNullOrEmpty(hint))caption.Inlines.Add(new Run("  "+hint){FontSize=13,Foreground=phonetic.Foreground});
            var link=new Button {Content=caption,Template=morphButton,ToolTip=name,Cursor=Cursors.Hand,
                Padding=new Thickness(1,3,7,3),HorizontalAlignment=HorizontalAlignment.Left};
            AutomationProperties.SetName(link,name);
            Action ink=()=>caption.TextDecorations=link.IsMouseOver || (keyboardNavigation && link.IsKeyboardFocused)
                ? TextDecorations.Underline : null;
            link.MouseEnter+=delegate{ink();};link.MouseLeave+=delegate{ink();};
            link.IsKeyboardFocusedChanged+=delegate{
                if(link.IsKeyboardFocused)focusedMorphLinkInk=ink;
                else if(focusedMorphLinkInk==ink)focusedMorphLinkInk=null;
                ink();
            };
            link.Click+=delegate{click();};
            return link;
        }
        Button GlowLink(string text,Action click,System.Windows.Shapes.Path icon=null)
        {
            var caption=Label(13);caption.Text=text;caption.Foreground=line.Foreground;
            var ink=new Grid();ink.Children.Add(caption);
            object content=ink;
            DropShadowEffect iconGlow=null;
            if(icon!=null)
            {
                iconGlow=new DropShadowEffect {ShadowDepth=0,BlurRadius=5,Opacity=0};
                BindingOperations.SetBinding(iconGlow,DropShadowEffect.ColorProperty,new Binding("Stroke.Color"){Source=icon});
                var row=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
                row.Children.Add(ink);row.Children.Add(icon);
                content=row;
            }
            var link=new Button{Content=content,Template=morphButton,Cursor=Cursors.Hand,Padding=new Thickness(2,3,2,3),
                VerticalAlignment=VerticalAlignment.Center};
            AutomationProperties.SetName(link,text);
            WordSurface.Highlight glow=null;
            Action update=delegate{
                bool active=link.IsMouseOver;
                if(active && glow==null){
                    glow=new WordSurface.Highlight(caption){Range=new TextRange(caption.ContentStart,caption.ContentEnd)};
                    ink.Children.Insert(0,glow);
                }
                if(glow!=null)glow.Fade(active,!motion,false);
                if(icon!=null)ButtonInk(icon,icon,iconGlow,active);
            };
            link.MouseEnter+=delegate{update();};link.MouseLeave+=delegate{update();};
            link.Click+=delegate{click();};return link;
        }
        sealed class MorphSection : StackPanel
        {
            internal MorphIndex Index;
            internal MorphLesson Local;
            internal string IndexError;
            internal bool LoadingIndex,ShowLocal,AutoPending;
            internal Button GenerateButton;
        }

        void OfferMorphology(Reading source,string word,bool manualOpen=false)
        {
            if(source.SecondLanguage!="en")return;
            var panel=new MorphSection {AutoPending=manualOpen && AutoMorph!=AutoMorphMode.Off,Margin=new Thickness(0,8,0,0)};
            morphPanel=panel;
            int row=definitions.RowDefinitions.Count;
            definitions.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Grid.SetRow(panel,row);Grid.SetColumnSpan(panel,2);definitions.Children.Add(panel);
            if(File.Exists(MorphIndex.Cache))LoadMorph(panel,source,word);
            else RenderMorph(panel,source,word);
            QueueAutoMorph(panel,source,word);
        }
        void QueueAutoMorph(MorphSection panel,Reading source,string word)
        {
            if(!panel.AutoPending || (panel.LoadingIndex && AutoMorph==AutoMorphMode.PreferLocal))return;
            panel.AutoPending=false;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(delegate {
                if(!CurrentMorph(panel,source) || GenerateMorph==null || AutoMorph==AutoMorphMode.Off)return;
                if(AutoMorph==AutoMorphMode.PreferLocal && panel.Local!=null)return;
                if(source.GeneratedMorph!=null && String.Equals(source.GeneratedMorph.Input,word,StringComparison.OrdinalIgnoreCase))return;
                RequestMorph(panel,source,word);
            }));
        }
        bool CurrentMorph(MorphSection panel,Reading source)
        {
            return !closing && expanded && morphPanel==panel && reading==source;
        }
        async void LoadMorph(MorphSection panel,Reading source,string word)
        {
            if(panel.LoadingIndex)return;
            panel.LoadingIndex=true;
            if(panel.Children.Count==0 && File.Exists(MorphIndex.Cache) && morphRequest==null)panel.Visibility=Visibility.Collapsed;
            else RenderMorph(panel,source,word);
            try
            {
                var index=await MorphIndex.Open();
                if(!CurrentMorph(panel,source))return;
                var local=await Task.Run(()=>Morphology.English.Analyze(index,word));
                if(!CurrentMorph(panel,source))return;
                panel.Index=index;panel.Local=local;panel.IndexError=null;
            }
            catch(Exception ex){panel.IndexError=ex.Message;}
            finally
            {
                panel.LoadingIndex=false;
                if(CurrentMorph(panel,source)){
                    if(panel.AutoPending && AutoMorph==AutoMorphMode.PreferLocal && panel.Local!=null)panel.ShowLocal=true;
                    bool alreadyAi=source.GeneratedMorph!=null && String.Equals(source.GeneratedMorph.Input,word,StringComparison.OrdinalIgnoreCase);
                    if(!alreadyAi || panel.Local!=null)RenderMorph(panel,source,word);
                    QueueAutoMorph(panel,source,word);
                }
            }
        }
        void RenderMorph(MorphSection panel,Reading source,string word)
        {
            panel.Children.Clear();panel.Visibility=Visibility.Visible;panel.GenerateButton=null;
            var local=panel.Local;
            var generated=source.GeneratedMorph;
            if(generated!=null && !String.Equals(generated.Input,word,StringComparison.OrdinalIgnoreCase))generated=null;
            var defaultView=new StackPanel();
            if(panel.Index==null)
            {
                string text=panel.LoadingIndex ? "正在准备英语构词库…" :
                    panel.IndexError==null ? "构词 · 下载英语词库" : "构词 · 重新准备词库";
                var download=MorphLink(text,panel.IndexError ?? "下载后可离线查派生词",()=>LoadMorph(panel,source,word));
                download.IsEnabled=!panel.LoadingIndex;
                defaultView.Children.Add(download);
            }
            if(generated==null && GenerateMorph!=null && (local==null || local.Parts.Length<2 || local.Roots.Length==0 ||
                AutoMorph==AutoMorphMode.Always || morphRequest!=null))
            {
                panel.GenerateButton=MorphLink("", "将这个词发给当前模型，生成词根、词缀和词基",()=>RequestMorph(panel,source,word));
                UpdateMorphRequestButton(panel);
            }
            if(local!=null)defaultView.Children.Add(new MorphExplorer(this,local,panel.Index,panel.GenerateButton));
            else if(panel.GenerateButton!=null)defaultView.Children.Add(panel.GenerateButton);
            source.MorphContext=local==null ? null : local.Context();
            if(local==null && generated==null){panel.Children.Add(defaultView);return;}
            var header=new MorphHeader();
            panel.Children.Add(header);
            var title=Label(13);title.Width=55;title.TextWrapping=TextWrapping.NoWrap;
            title.Foreground=line.Foreground;title.VerticalAlignment=VerticalAlignment.Center;
            title.Text=generated==null?"默认构词":"AI 构词";
            var titleInk=new Grid{VerticalAlignment=VerticalAlignment.Center};
            titleInk.Children.Add(title);
            var left=new StackPanel {Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            left.Children.Add(titleInk);
            bool canSwitch=local!=null && generated!=null;
            var switcher=new Button {Template=morphButton,Padding=new Thickness(1,4,3,4),
                HorizontalAlignment=HorizontalAlignment.Left,Cursor=Cursors.Hand};
            WordSurface.Highlight switchGlow=null;
            if(canSwitch)
            {
                var arrows=Glyph("M1,3.5 H10.5 M8,1 L10.5,3.5 8,6 M11,8.5 H1.5 M4,6 L1.5,8.5 4,11");
                arrows.Stroke=title.Foreground;arrows.Margin=new Thickness(3,0,0,0);left.Children.Add(arrows);
                switcher.Content=left;header.Children.Add(switcher);
                var arrowGlow=new DropShadowEffect {ShadowDepth=0,BlurRadius=5,Opacity=0};
                BindingOperations.SetBinding(arrowGlow,DropShadowEffect.ColorProperty,new Binding("Stroke.Color"){Source=arrows});
                Action highlight=delegate {
                    bool active=switcher.IsMouseOver;
                    if(active && switchGlow==null){
                        switchGlow=new WordSurface.Highlight(title){Range=new TextRange(title.ContentStart,title.ContentEnd)};
                        titleInk.Children.Insert(0,switchGlow);
                    }
                    if(switchGlow!=null)switchGlow.Fade(active,!motion,false);
                    ButtonInk(arrows,arrows,arrowGlow,active);
                };
                switcher.MouseEnter+=delegate {highlight();};switcher.MouseLeave+=delegate {highlight();};
            }
            else header.Children.Add(left);
            var constellation=Glyph("M1.5,8 L5,3 L10,6 M1,8 A.7,.7 0 1 0 2.4,8 A.7,.7 0 1 0 1,8 M4.3,3 A.7,.7 0 1 0 5.7,3 A.7,.7 0 1 0 4.3,3 M9.3,6 A.7,.7 0 1 0 10.7,6 A.7,.7 0 1 0 9.3,6");
            constellation.Stroke=title.Foreground;
            constellation.Margin=new Thickness(4,0,0,0);
            var atlas=GlowLink("星图",delegate{
                var open=AtlasRequested;long now=Stopwatch.GetTimestamp();
                if(open==null||now<nextAtlasOpen||!CurrentMorph(panel,source))return;
                nextAtlasOpen=now+Stopwatch.Frequency;
                var ai=panel.ShowLocal?null:generated;
                var gloss=source.FamilyGloss;
                if(String.IsNullOrWhiteSpace(gloss)&&source.Entry!=null&&source.Entry.senses!=null&&source.Entry.senses.Length!=0)gloss=source.Entry.senses[0].meaning;
                open(word,gloss,panel.Index,ai);
            },constellation);
            {
                var right=(StackPanel)atlas.Content;
                var ink=(Grid)right.Children[0];
                var caption=(TextBlock)ink.Children[0];
                caption.Width=title.Width;caption.TextAlignment=TextAlignment.Right;
                atlas.HorizontalAlignment=HorizontalAlignment.Right;
                atlas.ToolTip="打开构词星图";AutomationProperties.SetName(atlas,"打开构词星图");
                header.Caption=caption;Grid.SetColumn(atlas,1);header.Children.Add(atlas);
            }
            if(generated==null){panel.Children.Add(defaultView);return;}
            var aiView=new StackPanel();
            if(!String.Equals(generated.Word,word,StringComparison.OrdinalIgnoreCase))
                aiView.Children.Add(MorphNote("AI 建议拼写 · "+word+" → "+generated.Word));
            if(generated.Parts.Length+generated.Roots.Length>0)
                aiView.Children.Add(new MorphExplorer(this,generated));
            else aiView.Children.Add(MorphNote("未找到可靠的构词拆分"));
            panel.Children.Add(aiView);panel.Children.Add(defaultView);
            string aiContext="AI ("+word+"): "+generated.Context();
            source.MorphContext=aiContext;

            if(!canSwitch){defaultView.Visibility=Visibility.Collapsed;return;}
            Action select=delegate {
                bool useLocal=panel.ShowLocal;
                title.Text=useLocal ? "默认构词" : "AI 构词";
                if(switchGlow!=null)switchGlow.Range=new TextRange(title.ContentStart,title.ContentEnd);
                string label=useLocal ? "切换到 AI 构词" : "切换到默认构词";
                switcher.ToolTip=label;AutomationProperties.SetName(switcher,label);
                aiView.Visibility=useLocal ? Visibility.Collapsed : Visibility.Visible;
                defaultView.Visibility=useLocal ? Visibility.Visible : Visibility.Collapsed;
                source.MorphContext=useLocal ? (local==null?null:local.Context()) : aiContext;
            };
            switcher.Click+=delegate {
                panel.ShowLocal=!panel.ShowLocal;select();
                RevealContent(panel.ShowLocal ? defaultView : aiView);
            };
            select();
        }
        sealed class MorphHeader : Grid
        {
            internal TextBlock Caption;
            internal MorphHeader()
            {
                ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
                ColumnDefinitions.Add(new ColumnDefinition());
            }
            protected override Size MeasureOverride(Size available)
            {
                var desired=base.MeasureOverride(available);
                return new Size(Math.Min(108,desired.Width),desired.Height);
            }
            protected override Size ArrangeOverride(Size finalSize)
            {
                if(Caption!=null)Caption.Visibility=finalSize.Width<152?Visibility.Collapsed:Visibility.Visible;
                return base.ArrangeOverride(finalSize);
            }
        }
        TextBlock MorphNote(string text)
        {
            var note=Label(13);note.Text=text;note.Foreground=phonetic.Foreground;return note;
        }
        void UpdateMorphRequestButton(MorphSection panel)
        {
            var button=panel.GenerateButton;
            if(button==null)return;
            button.IsEnabled=morphRequest==null;
            ((TextBlock)button.Content).Text=morphRequest!=null ? "正在分析构词…" :
                panel.Local==null ? "AI 生成构词分析" : "AI 补充构词分析";
        }
        async void RequestMorph(MorphSection panel,Reading source,string word)
        {
            if(!CurrentMorph(panel,source) || morphRequest!=null)return;
            if(source.GeneratedMorph!=null && String.Equals(source.GeneratedMorph.Input,word,StringComparison.OrdinalIgnoreCase))
            {
                RenderMorph(panel,source,word);
                return;
            }
            using(var operation=new CancellationTokenSource())
            {
                morphRequest=operation;
                if(panel.Visibility!=Visibility.Visible || panel.GenerateButton==null)RenderMorph(panel,source,word);
                else UpdateMorphRequestButton(panel);
                try
                {
                    var lesson=await GenerateMorph(word,operation.Token);
                    if(operation.IsCancellationRequested || !CurrentMorph(panel,source))return;
                    source.GeneratedMorph=lesson;panel.ShowLocal=false;
                    RenderMorph(panel,source,word);
                    RevealContent(panel);
                    usageLabel=lesson.Tokens.Label(true);meterNotice=null;RefreshMeter();
                }
                catch(Exception ex)
                {
                    if(!CurrentMorph(panel,source) || operation.IsCancellationRequested)return;
                    meterNotice=(ex is OperationCanceledException ? "构词请求超时。" : ex.Message)+" 可点构词按钮重试。";
                    RefreshMeter();
                }
                finally
                {
                    if(morphRequest==operation){morphRequest=null;UpdateMorphRequestButton(panel);}
                }
            }
        }
        void CancelMorph()
        {
            var operation=morphRequest;morphRequest=null;
            if(operation!=null)operation.Cancel();
        }
        void OfferFullDefinition()
        {
            int row=definitions.RowDefinitions.Count;
            definitions.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            Button link=null;
            link=MorphLink("更多释义","用当前 API 查看完整词条",async ()=>{
                link.IsEnabled=false;
                try{await ToggleDictionary(true);}finally{link.IsEnabled=true;}
            });
            Grid.SetRow(link,row);Grid.SetColumnSpan(link,2);definitions.Children.Add(link);
        }
        void OpenFamilyEntryWhenReady()
        {
            if(!OpenDictionaryOnDisplay)return;
            OpenDictionaryOnDisplay=false;
            var source=reading;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(async delegate {
                if(!closing && IsVisible && !expanded && source==reading)await ToggleDictionary();
            }));
        }
    }
}
