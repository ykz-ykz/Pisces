using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Drawing=System.Drawing;

namespace Pisces
{
    // Running text stays on system faces. Only Latin display text needs the
    // two bundled weights, so a tray or translation session never extracts them.
    internal static class UiFonts
    {
        const string SystemText="Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI";
        internal static readonly FontFamily Text=new FontFamily(SystemText);
        internal static readonly FontFamily Bubble=new FontFamily("Segoe UI, Microsoft YaHei UI");
        internal static readonly FontFamily Phonetic=new FontFamily("Segoe UI, Lucida Sans Unicode");
        static readonly Lazy<FontFamily> display=new Lazy<FontFamily>(CreateFamily);

        static bool Latin(string value)
        {
            bool latin=false;
            if(!String.IsNullOrEmpty(value))foreach(char ch in value){
                if(!Char.IsLetter(ch))continue;
                if(ch>'\u024f')return false;
                latin=true;
            }
            return latin;
        }
        internal static FontFamily Heading(string value){return Latin(value)?display.Value:Text;}
        // WPF would otherwise synthesize an oblique face for Chinese labels.
        internal static FontStyle PartOfSpeech(string value){return Latin(value)?FontStyles.Italic:FontStyles.Normal;}

        internal static void Apply(Window window)
        {
            window.FontFamily=window is TranslationBubble?Bubble:Text;
            // Align control bounds, not individual glyph advances. Display can
            // quantize small strokes and changes line breaks at fractional DPI.
            // Auto keeps subpixel AA available on opaque surfaces and lets WPF
            // use grayscale on alpha layers without tinting the glass edges.
            TextOptions.SetTextFormattingMode(window,TextFormattingMode.Ideal);
            TextOptions.SetTextRenderingMode(window,TextRenderingMode.Auto);
            // WPF hosts automatic tooltips and editor menus in a separate visual tree.
            var app=Application.Current;
            if(app==null || !app.Dispatcher.CheckAccess())return;
            StylePopup(app.Resources,typeof(ToolTip));
            StylePopup(app.Resources,typeof(ContextMenu));
        }
        static void StylePopup(ResourceDictionary resources,Type type)
        {
            if(resources.Contains(type))return;
            var style=new Style(type);
            style.Setters.Add(new Setter(Control.FontFamilyProperty,Text));
            style.Setters.Add(new Setter(TextOptions.TextFormattingModeProperty,TextFormattingMode.Ideal));
            resources.Add(type,style);
        }
        static FontFamily CreateFamily()
        {
            string path=PrepareCache();
            if(path==null)return Text;
            return new FontFamily(new Uri(path+Path.DirectorySeparatorChar,UriKind.Absolute),
                "./#HarmonyOS Sans, "+SystemText);
        }

        static string PrepareCache(string local=null)
        {
            try{
                if(local==null)local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if(String.IsNullOrEmpty(local))return null;
                return Extract(Path.Combine(local,"Pisces","Fonts","HarmonyOS-Display-2.400"));
            }
            catch(IOException){}
            catch(UnauthorizedAccessException){}
            catch(System.Security.SecurityException){}
            catch(CryptographicException){}
            catch(InvalidDataException){}
            return null;
        }

        // Verify once per process, never in a render/measure loop. Publish each
        // original file atomically so a second reader cannot map half a typeface.
        static string Extract(string path)
        {
            Directory.CreateDirectory(path);
            using(var stream=typeof(UiFonts).Assembly.GetManifestResourceStream("Pisces.Fonts"))
            using(var zip=new ZipArchive(stream,ZipArchiveMode.Read))
            using(var index=new StreamReader(zip.GetEntry("SHA256SUMS").Open()))
            using(var hash=new SHA256Cng()){
                string line;
                while((line=index.ReadLine())!=null){
                    string name=line.Substring(66),digest=line.Substring(0,64);
                    if(name!=Path.GetFileName(name))throw new InvalidDataException();
                    var entry=zip.GetEntry(name);
                    string file=Path.Combine(path,name);
                    if(Valid(file,entry.Length,hash,digest))continue;
                    string temp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try{
                        using(var input=entry.Open())
                        using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            input.CopyTo(output);
                        if(!Valid(temp,entry.Length,hash,digest))throw new InvalidDataException();
                        try{
                            if(File.Exists(file)){
                                if(!Valid(file,entry.Length,hash,digest))File.Replace(temp,file,null);
                            }
                            else File.Move(temp,file);
                        }catch(IOException){if(!Valid(file,entry.Length,hash,digest))throw;}
                    }finally{File.Delete(temp);}
                }
            }
            return path;
        }

        static bool Valid(string path,long length,HashAlgorithm hash,string digest)
        {
            if(!File.Exists(path))return false;
            using(var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536))
                return file.Length==length && String.Equals(BitConverter.ToString(hash.ComputeHash(file)).Replace("-",""),
                    digest,StringComparison.OrdinalIgnoreCase);
        }

        internal static Drawing.Font Screen(float pixels,Drawing.FontStyle style=Drawing.FontStyle.Regular)
        {
            return new Drawing.Font("Microsoft YaHei UI",pixels,style,Drawing.GraphicsUnit.Pixel);
        }
    }
}
