using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class RecentBlock
    {
        public string Original {get;set;}
        public string Translated {get;set;}
        public int[] Bounds {get;set;}
        public int[] Moved {get;set;}
        internal static int[] Pixels(Rectangle r){return new[]{r.X,r.Y,r.Width,r.Height};}
        internal static string Position(int[] r){
            if(r==null || r.Length<2)return "无屏幕位置";
            return (r.Length==2?"取词点 ":"")+"("+r[0]+", "+r[1]+")"+(r.Length==4?"  "+r[2]+" × "+r[3]+" px":"");
        }
        [ScriptIgnore] public string LocationLabel {get{return Position(Bounds)+(Moved==null || (Bounds!=null && Moved.SequenceEqual(Bounds))?"":"   移至 "+Position(Moved));}}
    }
    internal sealed class RecentTranslation
    {
        public string Id {get;set;}
        public string FirstLanguage {get;set;}
        public string SecondLanguage {get;set;}
        public int[] CaptureArea {get;set;}
        public RecentBlock[] Blocks {get;set;}
        internal static RecentTranslation Create(string action,string first,string second,RecentBlock[] blocks)
        {
            return new RecentTranslation {Id=DateTime.UtcNow.ToString("yyyyMMddHHmmssfffffff",CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")+"-"+action,
                FirstLanguage=first,SecondLanguage=second,Blocks=blocks};
        }
        internal static RecentTranslation Screen(string action,string first,string second,Rectangle monitor,Rectangle area,ImageBlock[] source,ImageBlock[] result)
        {
            var blocks=new RecentBlock[result.Length];
            for(int i=0;i<blocks.Length;i++){
                var bounds=source[i].ScreenBounds;bounds.Offset(monitor.Location);
                blocks[i]=new RecentBlock{Original=source[i].text,Translated=result[i].text,Bounds=RecentBlock.Pixels(bounds)};
            }
            var record=Create(action,first,second,blocks);
            area.Offset(monitor.Location);record.CaptureArea=RecentBlock.Pixels(area);
            return record;
        }
        internal static RecentTranslation Text(string action,Reading source,Translation result)
        {
            var position=source.SelectionBounds.HasValue?RecentBlock.Pixels(source.SelectionBounds.Value):
                source.Anchor.HasValue?new[]{source.Anchor.Value.X,source.Anchor.Value.Y}:null;
            return Create(action,source.FirstLanguage,source.SecondLanguage,new[]{
                new RecentBlock{Original=source.Selection,Translated=result.Plain,Bounds=position}});
        }
    }
    internal sealed class RecentChoice
    {
        readonly Lazy<string> preview;
        public string Id {get;private set;}
        public string Title {get;private set;}
        public string Preview {get{return preview.Value;}}
        internal RecentChoice(string id,string title,RecentStore store)
        {
            Id=id;Title=title;
            preview=new Lazy<string>(()=>store.Preview(id));
        }
        public override string ToString(){return Title;}
    }
    internal sealed class RecentStore
    {
        internal static readonly RecentStore Local=new RecentStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","RecentTranslations"));
        readonly string directory;
        readonly object gate=new object();
        readonly Dictionary<string,RecentTranslation> unsaved=new Dictionary<string,RecentTranslation>();
        internal event Action<string> Changed;
        internal RecentStore(string directory){this.directory=directory;}
        static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};}
        internal void Save(RecentTranslation record)
        {
            lock(gate){
                string file=Path.Combine(directory,record.Id+".json");
                try{
                    Directory.CreateDirectory(directory);
                    File.WriteAllText(file+".tmp",Json().Serialize(record),new UTF8Encoding(false));
                    if(File.Exists(file))File.Replace(file+".tmp",file,null);
                    else File.Move(file+".tmp",file);
                    unsaved.Remove(record.Id);
                }
                catch(IOException){unsaved[record.Id]=record;}
                catch(UnauthorizedAccessException){unsaved[record.Id]=record;}
            }
            var notify=Changed;if(notify!=null)notify(record.Id);
        }
        internal RecentChoice[] Choices()
        {
            lock(gate){
                var ids=new HashSet<string>(unsaved.Keys);
                if(Directory.Exists(directory))
                    foreach(string f in Directory.EnumerateFiles(directory,"*.json"))ids.Add(Path.GetFileNameWithoutExtension(f));
                var list=new List<RecentChoice>();
                foreach(string id in ids.OrderByDescending(s=>s,StringComparer.Ordinal)){
                    var parts=id.Split(new[]{'-'},3);
                    DateTime time;
                    if(parts.Length==3 && TryUtcTime(parts[0],out time))
                        list.Add(new RecentChoice(id,time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"   "+parts[2],this));
                }
                return list.ToArray();
            }
        }
        static bool TryUtcTime(string stamp,out DateTime time)
        {
            return DateTime.TryParseExact(stamp,"yyyyMMddHHmmssfffffff",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out time);
        }
        internal int CountForDay(DateTime localDay)
        {
            DateTime from=localDay.Date.ToUniversalTime(),until=localDay.Date.AddDays(1).ToUniversalTime();
            lock(gate){
                var ids=new HashSet<string>(unsaved.Keys);
                if(Directory.Exists(directory))
                    for(var date=from.Date;date<until;date=date.AddDays(1))
                        foreach(var file in Directory.EnumerateFiles(directory,date.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"*.json"))
                            ids.Add(Path.GetFileNameWithoutExtension(file));
                return ids.Count(id=>{
                    DateTime time;
                    return id.Length>21 && id[21]=='-' && TryUtcTime(id.Substring(0,21),out time) && time>=from && time<until;
                });
            }
        }
        internal RecentTranslation Load(string id,out bool memoryOnly)
        {
            lock(gate){
                RecentTranslation item;
                memoryOnly=unsaved.TryGetValue(id,out item);
                if(memoryOnly)return item;
                return Json().Deserialize<RecentTranslation>(File.ReadAllText(Path.Combine(directory,id+".json")));
            }
        }
        internal static bool ReadFailure(Exception ex)
        {
            return ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException ||
                ex is InvalidOperationException || ex is FormatException || ex is OverflowException;
        }
        internal string Preview(string id)
        {
            try{
                bool memoryOnly;
                var row=Load(id,out memoryOnly);
                if(row!=null && row.Blocks!=null){
                    foreach(var block in row.Blocks){
                        if(block==null)continue;
                        string text=String.IsNullOrWhiteSpace(block.Original)?block.Translated:block.Original;
                        if(!String.IsNullOrWhiteSpace(text))
                            return System.Text.RegularExpressions.Regex.Replace(text.Substring(0,Math.Min(160,text.Length)),@"\s+"," ").Trim();
                    }
                }
                return "无正文";
            }catch(Exception ex){if(!ReadFailure(ex))throw;return "无法读取正文";}
        }
    }
}
