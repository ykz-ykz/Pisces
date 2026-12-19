using System.Drawing;
using System.IO;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Pisces
{
    internal static class BrandIcons
    {
        // Only the transparent notification icon depends on the shell background.
        internal static bool DarkTaskbar
        {
            get {return Equals(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme",1),0);}
        }
        internal static Icon Tray(bool darkTaskbar)
        {
            string resource=darkTaskbar?"Pisces.S1.Light.ico":"Pisces.S1.Dark.ico";
            using(var stream=typeof(BrandIcons).Assembly.GetManifestResourceStream(resource))
                return new Icon(stream,System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        internal static BitmapFrame WindowImage()
        {
            using(var stream=typeof(BrandIcons).Assembly.GetManifestResourceStream("Pisces.S1.ico")){
                var frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
        }
    }
}
