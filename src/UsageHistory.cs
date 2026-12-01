using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace Pisces
{
    internal sealed class UsageRecord
    {
        public string Time {get;set;}
        public string Activity {get;set;}
        public string Model {get;set;}
        public string Status {get;set;}
        public int? Input {get;set;}
        public int? Output {get;set;}
        public int? Thought {get;set;}
        public int? Cached {get;set;}
        public long? Total {get;set;}

        [ScriptIgnore] public string Heading {get{return Time.Substring(5)+"   "+Activity;}}
        [ScriptIgnore] public string TotalText {get{return Total.HasValue ? Total.Value.ToString("N0")+" token" : "总量未返回";}}
        [ScriptIgnore] public string Breakdown {get{
            string counts="输入 "+Count(Input)+"   输出 "+Count(Output);
            if(Thought.HasValue)counts+="   其中思考 "+Count(Thought);
            if(Cached.HasValue)counts+="   输入缓存 "+Count(Cached);
            return counts;
        }}
        static string Count(int? value){return value.HasValue ? value.Value.ToString("N0") : "—";}
    }

    internal sealed class UsageHistory
    {
        internal static readonly UsageHistory Local=new UsageHistory(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Pisces","Usage"));
        readonly string directory;
        readonly object gate=new object();
        readonly List<UsageRecord> unsaved=new List<UsageRecord>();
        internal event Action Changed;
        internal UsageHistory(string path){directory=path;}
        internal static string CurrentMonth {get{return DateTime.Now.ToString("yyyy-MM",CultureInfo.InvariantCulture);}}

        internal void Record(string activity,Gemini.Usage usage,string status)
        {
            lock(gate)
            {
                var row=new UsageRecord {Time=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture),
                    Activity=activity,Model=usage.ModelId,Input=usage.Input,Output=usage.Output,Total=usage.Total,
                    Thought=usage.Thought,Cached=usage.Cached,Status=status};
                try
                {
                    Directory.CreateDirectory(directory);
                    string file=Path.Combine(directory,row.Time.Substring(0,7)+".jsonl");
                    byte[] line=Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(row)+"\n");
                    using(var stream=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.Read))
                    {
                        if(stream.Length>0){
                            stream.Seek(-1,SeekOrigin.End);
                            if(stream.ReadByte()!='\n')stream.WriteByte((byte)'\n');
                        }
                        stream.Write(line,0,line.Length);
                    }
                }
                catch(IOException){unsaved.Add(row);}
                catch(UnauthorizedAccessException){unsaved.Add(row);}
            }
            var notify=Changed;
            if(notify!=null)notify();
        }

        internal UsageRecord[] Read(string month,out string[] months,out string warning)
        {
            lock(gate)
            {
                var available=new SortedSet<string>(StringComparer.Ordinal){CurrentMonth};
                var records=new List<UsageRecord>();
                warning=null;
                try
                {
                    if(Directory.Exists(directory))
                    {
                        foreach(var file in Directory.EnumerateFiles(directory,"????-??.jsonl"))
                        {
                            string key=Path.GetFileNameWithoutExtension(file);
                            DateTime first;
                            if(DateTime.TryParseExact(key+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out first))available.Add(key);
                        }
                        if(available.Contains(month))
                        {
                            string path=Path.Combine(directory,month+".jsonl");
                            var json=new JavaScriptSerializer();
                            if(File.Exists(path))foreach(var line in File.ReadLines(path))
                            {
                                UsageRecord row;
                                try{row=json.Deserialize<UsageRecord>(line);}
                                catch(ArgumentException){continue;}
                                catch(InvalidOperationException){continue;}
                                catch(FormatException){continue;}
                                catch(OverflowException){continue;}
                                DateTime stamp;
                                if(row!=null && DateTime.TryParseExact(row.Time,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out stamp))records.Add(row);
                            }
                        }
                    }
                }
                catch(IOException){warning="部分本地记录暂时无法读取。";}
                catch(UnauthorizedAccessException){warning="无法读取用量记录目录。";}
                foreach(var row in unsaved)
                {
                    string key=row.Time.Substring(0,7);
                    available.Add(key);
                    if(key==month){records.Add(row);warning="部分记录未能写入磁盘，仅在本次运行中可见。";}
                }
                months=available.Reverse().ToArray();
                records.Reverse();
                return records.OrderByDescending(row=>row.Time,StringComparer.Ordinal).ToArray();
            }
        }
    }
}
