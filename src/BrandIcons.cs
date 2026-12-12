using System.Drawing;
using System.IO;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace Pisces
{
    internal static class BrandIcons
    {
        // The Windows shell and the client area can use opposite themes.
        static Stream Open()
        {
            bool dark=Equals(Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "SystemUsesLightTheme",1),0);
            return typeof(BrandIcons).Assembly.GetManifestResourceStream(dark?"Pisces.S1.Light.ico":"Pisces.S1.ico");
        }
        internal static Icon Tray()
        {
            using(var stream=Open())
                return new Icon(stream,System.Windows.Forms.SystemInformation.SmallIconSize);
        }
        internal static BitmapFrame WindowImage()
        {
            using(var stream=Open()){
                var frame=BitmapFrame.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                frame.Freeze();
                return frame;
            }
        }
    }
}
