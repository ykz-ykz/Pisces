using System;
using System.Collections.Generic;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        internal bool RhineActive { get; private set; }
    }

    // Only the reader loads these embedded images. No asset paths or web content at runtime.
    internal static class RhineArt
    {
        static readonly Dictionary<string,WeakReference> images=new Dictionary<string,WeakReference>();
        internal static ImageSource Picture(string name)
        {
            WeakReference reference;
            var source=images.TryGetValue(name,out reference)?reference.Target as BitmapSource:null;
            if(source!=null)return source;
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Pisces.Rhine"+name+".png")){
                if(stream==null)throw new InvalidOperationException("Missing Rhine art: "+name);
                source=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                source.Freeze();
                images[name]=new WeakReference(source);
                return source;
            }
        }
        // Palette entries are fixed and immutable. Reuse them across charts, controls and theme switches.
        static readonly Dictionary<string,SolidColorBrush> palette=new Dictionary<string,SolidColorBrush>();
        internal static SolidColorBrush Ink(string hex)
        {
            lock(palette){
                SolidColorBrush brush;
                if(!palette.TryGetValue(hex,out brush)){
                    brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                    brush.Freeze();
                    palette.Add(hex,brush);
                }
                return brush;
            }
        }
        internal static LinearGradientBrush Wash(string a,string b,double angle)
        {
            var brush=new LinearGradientBrush(Ink(a).Color,Ink(b).Color,angle);brush.Freeze();return brush;
        }
        internal static ImageBrush Texture()
        {
            var brush=new ImageBrush(Picture("Paper")){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,
                Viewport=new Rect(0,0,120,120),Opacity=.52};
            brush.Freeze();return brush;
        }
        internal static Grid Panel()
        {
            var p=new Grid{IsHitTestVisible=false,Background=Wash("#FFFDFCFA","#FFE6E3DC",45),CacheMode=new BitmapCache()};
            // Edge highlights and a cast shadow on a blank layer leave text on the device pixel grid.
            p.Children.Add(new Border{BorderThickness=new Thickness(1),BorderBrush=Ink("#E8FFFFFF"),Background=Wash("#8CFFFFFF","#20E3DFD8",63),
                Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=Color.FromRgb(87,70,43),Opacity=.21,ShadowDepth=6,BlurRadius=15,Direction=278}});
            p.Children.Add(new Border{Margin=new Thickness(3),BorderBrush=Ink("#40AFA89B"),BorderThickness=new Thickness(1)});
            p.Children.Add(new Border{Margin=new Thickness(11),Background=Wash("#BFFFFFFF","#19FFFDF5",15)});
            p.Children.Add(new Border{Background=Texture()});
            for(int i=0;i<4;i++) {
                var hole=new Grid {Width=8,Height=8,Margin=new Thickness(7),
                    VerticalAlignment=i<2?VerticalAlignment.Top:VerticalAlignment.Bottom,
                    HorizontalAlignment=i%2==0?HorizontalAlignment.Left:HorizontalAlignment.Right};
                hole.Children.Add(new Ellipse{StrokeThickness=.8,Stroke=Brushes.White,Fill=Wash("#A5A29A","#FFFDF8",45)});
                hole.Children.Add(new Ellipse{Width=2.5,Height=2.5,Fill=Ink("#8C8880")});
                p.Children.Add(hole);
            }
            return p;
        }
    }
}
