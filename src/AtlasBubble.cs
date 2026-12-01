using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        FamilyAtlasScene atlasScene;
        internal bool IsAtlas {get{return atlasScene!=null;}}
        static async Task<FamilyAtlas> PrepareAtlas(string word,string gloss,MorphIndex index,MorphLesson generated)
        {
            // An AI-only window works immediately with the packaged rules. Never generate more AI data here.
            if(index==null && (generated==null || File.Exists(MorphIndex.Cache))){
                try{index=await MorphIndex.Open().ConfigureAwait(false);}
                catch(IOException){}catch(System.Net.Http.HttpRequestException){}catch(TimeoutException){}
                catch(OperationCanceledException){}catch(UnauthorizedAccessException){}
            }
            return await Task.Run(()=>new FamilyAtlas(word,gloss,index,generated)).ConfigureAwait(false);
        }
        internal void ConfigureAtlas(string word,string gloss,MorphIndex index,MorphLesson generated)
        {
            Title="词族星图";MaxWidth=454;body.MaxWidth=428;
            loadingDots.Visibility=Visibility.Collapsed;
            ((Panel)close.Parent).Children.Remove(close);
            layout.Children.Clear();layout.ColumnDefinitions.Clear();layout.RowDefinitions.Clear();layout.Margin=new Thickness(0);
            layout.SetBinding(WidthProperty,new Binding("MaxWidth"){Source=body});
            layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(48)});
            layout.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            layout.RowDefinitions.Add(new RowDefinition{Height=new GridLength(42)});
            var top=new DockPanel{Margin=new Thickness(19,6,12,0)};
            close.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(close,Dock.Right);top.Children.Add(close);
            var source=PrepareAtlas(word,gloss,index,generated);
            var scene=atlasScene=new FamilyAtlasScene(source,line.Foreground,phonetic.Foreground,morphButton,motion&&!SystemParameters.HighContrast);
            scene.WordRequested+=text=>{
                var open=WordRequested;
                if(!closing&&IsVisible&&open!=null)open(new Reading{Selection=text,Anchor=System.Windows.Forms.Cursor.Position});
            };
            scene.Height=365;scene.Margin=new Thickness(7,0,7,0);
            var zoomGlyph=Glyph("M1.5,6 H10.5");
            var minus=zoomGlyph.Data;var plus=Geometry.Parse("M1.5,6 H10.5 M6,1.5 V10.5");
            // Fix the view box so a one-stroke minus has the same optical centre as the plus.
            zoomGlyph.Stretch=Stretch.None;zoomGlyph.Stroke=cross.Stroke;
            var zoom=IconButton(zoomGlyph,"缩小");
            zoom.IsEnabled=false;zoom.VerticalAlignment=VerticalAlignment.Center;
            zoom.Click+=delegate{scene.ToggleZoom();};
            DockPanel.SetDock(zoom,Dock.Right);top.Children.Add(zoom);
            var title=Label(15);title.Text=Title;title.VerticalAlignment=VerticalAlignment.Center;
            title.FontWeight=FontWeights.SemiBold;title.Foreground=line.Foreground;top.Children.Add(title);layout.Children.Add(top);
            Grid.SetRow(scene,1);layout.Children.Add(scene);
            var status=Label(14);status.Text="正在读取词库…";status.Foreground=phonetic.Foreground;status.IsHitTestVisible=false;
            status.TextAlignment=TextAlignment.Center;status.VerticalAlignment=VerticalAlignment.Center;Grid.SetRow(status,1);layout.Children.Add(status);
            var bottom=new DockPanel{Margin=new Thickness(17,0,17,4)};Grid.SetRow(bottom,2);layout.Children.Add(bottom);
            var next=GlowLink("换一组",scene.NextPage);next.HorizontalAlignment=HorizontalAlignment.Right;next.Visibility=Visibility.Collapsed;
            bottom.Children.Add(next);
            scene.Changed+=delegate{
                var view=scene.View;
                if(scene.Error!=null){status.Text=scene.Error;status.Visibility=Visibility.Visible;return;}
                status.Visibility=Visibility.Collapsed;
                if(view==null)return;
                zoom.IsEnabled=view.Items.Count>1;
                zoomGlyph.Data=view.Wide?plus:minus;
                string name=view.Wide?"放大":"缩小";
                zoom.ToolTip=name;AutomationProperties.SetName(zoom,name);
                next.Visibility=view.Pages>1?Visibility.Visible:Visibility.Collapsed;
                SetAtlasCaption(next,"换一组 "+(view.Page+1)+" / "+view.Pages);
                if(view.Items.Count==1){status.Text="当前词库暂无相关词";status.VerticalAlignment=VerticalAlignment.Bottom;status.Visibility=Visibility.Visible;}
            };
            Closed+=delegate{scene.Dispose();};
        }
        static void SetAtlasCaption(Button button,string caption)
        {
            var text=((Grid)button.Content).Children.OfType<TextBlock>().First();
            if(text.Text!=caption){text.Text=caption;AutomationProperties.SetName(button,caption);}
        }
    }
}
