using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Pisces
{
    internal static class ScreenOcr
    {
        static bool Latin(string code){return new[]{"en","fr","de","es","it","pt","id","ms","vi","tr","nl","pl","sv","da","no","fi"}.Contains(code);}
        static List<OcrEngine> Engines(string first,string second)
        {
            var installed=OcrEngine.AvailableRecognizerLanguages;
            var engines=new List<OcrEngine>();
            foreach(var code in new[]{first,second}.Distinct().OrderBy(Latin))
            {
                var lang=installed.FirstOrDefault(l=>l.LanguageTag.Split('-')[0].Equals(code,StringComparison.OrdinalIgnoreCase));
                if(lang==null)continue;
                if(engines.Count>0 && (!Latin(code) || Latin(engines[0].RecognizerLanguage.LanguageTag.Split('-')[0])))continue;
                var engine=OcrEngine.TryCreateFromLanguage(lang);
                if(engine!=null)engines.Add(engine);
            }
            if(engines.Count==0){
                var fallback=OcrEngine.TryCreateFromUserProfileLanguages() ?? (installed.Count==0?null:OcrEngine.TryCreateFromLanguage(installed[0]));
                if(fallback!=null)engines.Add(fallback);
            }
            return engines;
        }

        static SoftwareBitmap Pixels(Bitmap image,Size size,CancellationToken token)
        {
            using(var rgb=new Bitmap(size.Width,size.Height,PixelFormat.Format32bppArgb))
            {
                using(var g=Graphics.FromImage(rgb)){
                    if(size==image.Size)g.DrawImageUnscaled(image,0,0);
                    else{g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.DrawImage(image,new Rectangle(Point.Empty,size),0,0,image.Width,image.Height,GraphicsUnit.Pixel);}
                }
                token.ThrowIfCancellationRequested();
                var data=rgb.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.ReadOnly,rgb.PixelFormat);
                try{
                    var bytes=new byte[checked(size.Width*size.Height*4)];
                    Marshal.Copy(data.Scan0,bytes,0,bytes.Length);
                    using(var writer=new DataWriter()){
                        writer.WriteBytes(bytes);
                        return SoftwareBitmap.CreateCopyFromBuffer(writer.DetachBuffer(),BitmapPixelFormat.Bgra8,size.Width,size.Height,BitmapAlphaMode.Ignore);
                    }
                }
                finally{rgb.UnlockBits(data);}
            }
        }
        static Rectangle Bounds(OcrWord word)
        {
            var r=word.BoundingRect;
            return Rectangle.FromLTRB((int)Math.Floor(r.X),(int)Math.Floor(r.Y),(int)Math.Ceiling(r.Right),(int)Math.Ceiling(r.Bottom));
        }
        static readonly Regex CjkSpaces=new Regex(@"(?<=[\u2e80-\u9fff\uf900-\ufaff]) +(?=[\u2e80-\u9fff\uf900-\ufaff])");
        static void AddLine(List<ImageBlock> lines,List<string> words,Rectangle bounds)
        {
            if(words.Count==0)return;
            string text=CjkSpaces.Replace(String.Join(" ",words),"").Trim();
            if(text.Any(Char.IsLetter))lines.Add(new ImageBlock{text=text,ScreenBounds=bounds});
        }
        static List<ImageBlock> Lines(OcrResult result,CancellationToken token)
        {
            var lines=new List<ImageBlock>();
            foreach(var line in result.Lines)
            {
                token.ThrowIfCancellationRequested();
                var words=new List<string>();
                var bounds=Rectangle.Empty;
                foreach(var word in line.Words)
                {
                    var r=Bounds(word);
                    if(r.Width<=0 || r.Height<=0)continue;
                    int gap=Math.Max(r.Left-bounds.Right,bounds.Left-r.Right);
                    if(words.Count>0 && gap>Math.Max(12,Math.Max(bounds.Height,r.Height)*1.55)){
                        AddLine(lines,words,bounds);words.Clear();bounds=Rectangle.Empty;
                    }
                    bounds=words.Count==0?r:Rectangle.Union(bounds,r);
                    words.Add(word.Text);
                }
                AddLine(lines,words,bounds);
            }
            return lines;
        }
        static List<ImageBlock> Paragraphs(List<ImageBlock> lines)
        {
            // Only merge probable wrapped prose. Short neighbouring buttons and table cells stay separate.
            var blocks=new List<ImageBlock>();
            ImageBlock previous=null;
            foreach(var line in lines){
                var r=line.ScreenBounds;
                var p=previous==null?Rectangle.Empty:previous.ScreenBounds;
                if(previous!=null && blocks[blocks.Count-1].text.Length+line.text.Length<2000 && previous.text.Length>=24 && p.Width>p.Height*11 &&
                    Math.Abs(p.Left-r.Left)<=p.Height*.6 && r.Top>=p.Bottom-1 && r.Top-p.Bottom<=p.Height*.7 &&
                    Math.Abs(p.Height-r.Height)<=p.Height*.28 && r.Width<=p.Width*1.25)
                {
                    var paragraph=blocks[blocks.Count-1];
                    paragraph.text=CjkSpaces.Replace(paragraph.text+" "+line.text,"");
                    paragraph.ScreenBounds=Rectangle.Union(paragraph.ScreenBounds,r);
                }
                else blocks.Add(new ImageBlock{text=line.text,ScreenBounds=r});
                previous=line;
            }
            return blocks;
        }
        static async Task<List<ImageBlock>> Scan(OcrEngine engine,SoftwareBitmap pixels,Size original,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var size=new Size(pixels.PixelWidth,pixels.PixelHeight);
            OcrResult result;
            var operation=engine.RecognizeAsync(pixels);
            var done=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try{
                operation.Completed=(op,status)=>done.TrySetResult(true);
                using(token.Register(()=>operation.Cancel()))await done.Task.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                result=operation.GetResults();
            }
            finally{operation.Close();}
            var blocks=Lines(result,token);
            using(var transform=new Matrix()){
                transform.RotateAt((float)(result.TextAngle??0),new PointF(size.Width/2f,size.Height/2f));
                transform.Scale((float)original.Width/size.Width,(float)original.Height/size.Height,MatrixOrder.Append);
                foreach(var block in blocks){
                    var r=block.ScreenBounds;
                    var corners=new[]{new PointF(r.Left,r.Top),new PointF(r.Right,r.Top),new PointF(r.Left,r.Bottom),new PointF(r.Right,r.Bottom)};
                    transform.TransformPoints(corners);
                    var area=Rectangle.FromLTRB((int)Math.Floor(corners.Min(p=>p.X))-1,(int)Math.Floor(corners.Min(p=>p.Y))-1,
                        (int)Math.Ceiling(corners.Max(p=>p.X))+1,(int)Math.Ceiling(corners.Max(p=>p.Y))+1);
                    block.ScreenBounds=Rectangle.Intersect(new Rectangle(Point.Empty,original),area);
                }
            }
            return blocks.Where(b=>b.ScreenBounds.Width>0 && b.ScreenBounds.Height>0).ToList();
        }
        static bool LatinText(string text){return text.Where(Char.IsLetter).All(c=>c<0x0250 || c>=0x1e00 && c<=0x1eff);}
        static ImageBlock[] ReadingOrder(List<ImageBlock> blocks)
        {
            var ordered=blocks.OrderBy(b=>b.ScreenBounds.Top).ToArray();
            var output=new List<ImageBlock>(ordered.Length);
            for(int i=0;i<ordered.Length;){
                int start=i++;
                var first=ordered[start].ScreenBounds;
                while(i<ordered.Length && ordered[i].ScreenBounds.Top-first.Top<=Math.Min(first.Height,ordered[i].ScreenBounds.Height)*.45)i++;
                var row=ordered.Skip(start).Take(i-start);
                bool rtl=row.Any(b=>Regex.IsMatch(b.text,@"^[^\p{L}]*[\u0590-\u08ff]"));
                output.AddRange(rtl?row.OrderByDescending(b=>b.ScreenBounds.Right):row.OrderBy(b=>b.ScreenBounds.Left));
            }
            return output.ToArray();
        }
        static void MergeLatin(List<ImageBlock> lines,List<ImageBlock> alternate)
        {
            foreach(var candidate in alternate){
                if(!LatinText(candidate.text))continue;
                var r=candidate.ScreenBounds;
                var matches=lines.Where(b=>{
                    var p=b.ScreenBounds;var overlap=Rectangle.Intersect(p,r);
                    return overlap.Width>.52*Math.Min(p.Width,r.Width) && overlap.Height>.6*Math.Min(p.Height,r.Height);
                }).ToList();
                if(matches.Any(b=>!LatinText(b.text) || b.ScreenBounds.Width>r.Width*1.3 && b.text.Length>candidate.text.Length))continue;
                int pos=matches.Count>0?lines.IndexOf(matches[0]):lines.FindIndex(b=>b.ScreenBounds.Top>r.Top+r.Height/2 ||
                    Math.Abs(b.ScreenBounds.Top-r.Top)<r.Height/2 && b.ScreenBounds.Left>r.Left);
                foreach(var match in matches)lines.Remove(match);
                lines.Insert(pos<0?lines.Count:pos,candidate);
            }
        }
        internal static async Task<ImageBlock[]> Read(Bitmap frame,string first,string second,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var engines=Engines(first,second);
            if(engines.Count==0)throw new InvalidOperationException("Windows 未安装 OCR 语言包");
            double ratio=Math.Min(1,(double)OcrEngine.MaxImageDimension/Math.Max(frame.Width,frame.Height));
            var size=new Size(Math.Max(1,(int)(frame.Width*ratio)),Math.Max(1,(int)(frame.Height*ratio)));
            using(var pixels=Pixels(frame,size,token)){
                var lines=await Scan(engines[0],pixels,frame.Size,token).ConfigureAwait(false);
                if(engines.Count>1)MergeLatin(lines,await Scan(engines[1],pixels,frame.Size,token).ConfigureAwait(false));
                if(lines.Count==0)throw new InvalidOperationException("本地 OCR 未识别到可翻译的文字");
                return ReadingOrder(Paragraphs(lines));
            }
        }
    }
}
