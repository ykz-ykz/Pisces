using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class RecentTurn
    {
        public string Question {get;set;}
        public string Answer {get;set;}
    }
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
        public string Direction {get;set;}
        public string Ipa {get;set;}
        public string Expansion {get;set;}
        public string Before {get;set;}
        public string After {get;set;}
        public int[] CaptureArea {get;set;}
        public RecentBlock[] Blocks {get;set;}
        public RecentTurn[] Turns {get;set;}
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
        internal static RecentTurn[] TurnsFrom(Reading source)
        {
            if(source==null || source.History==null || source.History.Count<3)return null;
            var turns=new List<RecentTurn>();
            for(int i=1;i+1<source.History.Count;i+=2)
                turns.Add(new RecentTurn { Question=source.History[i].Value, Answer=source.History[i+1].Value });
            return turns.Count==0 ? null : turns.ToArray();
        }
        internal static RecentTranslation Text(string action,Reading source,Translation result,string existingId=null)
        {
            var position=source.SelectionBounds.HasValue?RecentBlock.Pixels(source.SelectionBounds.Value):
                source.Anchor.HasValue?new[]{source.Anchor.Value.X,source.Anchor.Value.Y}:null;
            var record=Create(action,source.FirstLanguage,source.SecondLanguage,new[]{
                new RecentBlock{Original=source.Selection,Translated=result.Plain,Bounds=position}});
            if(!String.IsNullOrEmpty(existingId))record.Id=existingId;
            record.Direction=result.direction;
            record.Ipa=result.ipa;
            record.Expansion=result.expansion;
            record.Before=source.Before;
            record.After=source.After;
            record.Turns=TurnsFrom(source);
            return record;
        }
    }
    internal sealed class RecentChoice
    {
        public string Target {get;internal set;}
        public string Id {get;private set;}
        public string Title {get;private set;}
        public string Preview {get;private set;}
        public string Meta {get;private set;}
        public sealed class Excerpt
        {
            public string Before {get;private set;}
            public string Match {get;private set;}
            public string After {get;private set;}
            internal Excerpt(string text,string query)
            {
                int at=String.IsNullOrEmpty(query)?-1:text.IndexOf(query,StringComparison.OrdinalIgnoreCase);
                Before=at<0?text:text.Substring(0,at);
                Match=at<0?"":text.Substring(at,query.Length);
                After=at<0?"":text.Substring(at+query.Length);
            }
        }
        public Excerpt SourceLine {get;private set;}
        public Excerpt DetailLine {get;private set;}
        internal RecentChoice(string id,string title,string preview,string meta,string query=null)
        {
            Id=id;Title=title;Preview=preview;Meta=meta;
            SourceLine=new Excerpt(preview??"",query);
            DetailLine=new Excerpt(meta??"",query);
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
        internal RecentStore(string directory)
        {
            this.directory=directory;
            foreach(var row in PendingHistory.Load<RecentTranslation>(directory))
                if(row!=null && row.Id!=null && IsValidId(row.Id) && Path.GetFileName(row.Id)==row.Id)
                    unsaved[row.Id]=row;
            RetryPending();
        }
        static JavaScriptSerializer Json(){return new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};}
        internal void Save(RecentTranslation record)
        {
            lock(gate){
                RetryPending();
                if(!Write(record))
                {
                    unsaved[record.Id]=record;
                    PendingHistory.Save(directory,unsaved.Values);
                }
                else if(unsaved.Remove(record.Id))PendingHistory.Save(directory,unsaved.Values);
            }
            var notify=Changed;if(notify!=null)notify(record.Id);
        }
        bool Write(RecentTranslation record)
        {
            string file=Path.Combine(directory,record.Id+".json");
            try{
                Directory.CreateDirectory(directory);
                File.WriteAllText(file+".tmp",Json().Serialize(record),new UTF8Encoding(false));
                if(File.Exists(file))File.Replace(file+".tmp",file,null);
                else File.Move(file+".tmp",file);
                return true;
            }
            catch(IOException){return false;}
            catch(UnauthorizedAccessException){return false;}
        }
        void RetryPending()
        {
            int count=unsaved.Count;
            if(count==0)return;
            foreach(var row in unsaved.Values.ToArray())if(Write(row))unsaved.Remove(row.Id);
            if(count!=unsaved.Count)PendingHistory.Save(directory,unsaved.Values);
        }

        internal string[] Ids()
        {
            lock(gate){
                RetryPending();
                var ids=new HashSet<string>(unsaved.Keys);
                if(Directory.Exists(directory))
                    foreach(string f in Directory.EnumerateFiles(directory,"*.json"))ids.Add(Path.GetFileNameWithoutExtension(f));
                return ids.Where(IsValidId).OrderByDescending(s=>s,StringComparer.Ordinal).ToArray();
            }
        }
        static bool IsValidId(string id)
        {
            var parts=id.Split(new[]{'-'},3);
            DateTime time;
            return parts.Length==3 && TryUtcTime(parts[0],out time);
        }
        internal RecentChoice[] LoadBatch(string[] ids,int offset,int count)
        {
            var list=new List<RecentChoice>();
            int end=Math.Min(ids.Length,offset+count);
            for(int i=offset;i<end;i++)
            {
                var item=LoadChoice(ids[i]);
                if(item!=null)list.Add(item);
            }
            return list.ToArray();
        }
        internal RecentChoice LoadChoice(string id)
        {
            var parts=id.Split(new[]{'-'},3);
            DateTime time;
            if(parts.Length!=3 || !TryUtcTime(parts[0],out time))return null;
            string title=time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")+"   "+parts[2];
            string preview="无正文";
            string meta="",target="";
            try{
                bool memoryOnly;
                var row=Load(id,out memoryOnly);
                if(row!=null){
                    if(row.Blocks!=null){
                        foreach(var block in row.Blocks){
                            if(block==null)continue;
                            string text=String.IsNullOrWhiteSpace(block.Original)?block.Translated:block.Original;
                            if(!String.IsNullOrWhiteSpace(text)){
                                preview=Compact(text,140);
                                if(!String.IsNullOrWhiteSpace(block.Original) && !String.IsNullOrWhiteSpace(block.Translated))
                                    target=Compact(block.Translated,60);
                                break;
                            }
                        }
                    }
                    var tags=new List<string>();
                    if(!String.IsNullOrWhiteSpace(row.Ipa))
                        tags.Add(row.SecondLanguage=="en" ? Pronunciation.EnglishDisplay(row.Ipa) : row.Ipa);
                    else if(row.Blocks!=null && row.Blocks.Length>0 && row.Blocks[0]!=null &&
                        !String.IsNullOrWhiteSpace(row.Blocks[0].Original) && !String.IsNullOrWhiteSpace(row.Blocks[0].Translated))
                        tags.Add(Compact(row.Blocks[0].Translated,60));
                    if(row.Turns!=null && row.Turns.Length>0)
                        tags.Add(row.Turns.Length+" 轮追问");
                    meta=String.Join("  ·  ",tags);
                }
            }catch(Exception ex){if(!ReadFailure(ex))throw;preview="无法读取正文";}
            return new RecentChoice(id,title,preview,meta){Target=target};
        }
        static string Compact(string text,int max)
        {
            string s=text.Substring(0,Math.Min(max,text.Length));
            return Regex.Replace(s,@"\s+"," ").Trim();
        }
        internal static bool TryUtcTime(string stamp,out DateTime time)
        {
            return DateTime.TryParseExact(stamp,"yyyyMMddHHmmssfffffff",CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out time);
        }
        internal int CountForDay(DateTime localDay)
        {
            DateTime from=localDay.Date.ToUniversalTime(),until=localDay.Date.AddDays(1).ToUniversalTime();
            lock(gate){
                RetryPending();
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
    }
}
