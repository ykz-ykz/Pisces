using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Pisces
{
    internal sealed class UsageBucket
    {
        internal int Requests,Missing;
        internal long Tokens;
        internal void Add(UsageRecord row)
        {
            Requests++;
            if(row.Total>=0)Tokens+=row.Total.Value;
            else Missing++;
        }
        internal long? Value(bool tokens)
        {
            if(!tokens)return Requests;
            return Requests>0 && Missing==Requests ? (long?)null : Tokens;
        }
    }

    internal sealed class UsageModel
    {
        public string Name {get;set;}
        public long? Amount {get;set;}
        public string Unit {get;set;}
        public double Share {get;set;}
        public string Caption {get{return !Amount.HasValue?"总量未返回":Amount.Value.ToString("N0")+Unit+" · "+
            (Share>0 && Share<.001?"<0.1":(Share*100).ToString("0.#"))+"%";}}
        public string Color {get;set;}
    }

    internal sealed class UsagePeriod
    {
        internal const string Today="今天";
        static readonly string[] Colors={"#7760AC","#4C7E93","#AA705A","#63856E","#998047","#927390"};
        internal UsageRecord[] Rows;
        internal UsageModel[] Models,TokenModels;
        internal UsageBucket[] Buckets;
        internal readonly UsageBucket Total=new UsageBucket();
        internal DateTime Start;
        internal bool Hourly;
        internal int Last;
        internal string Key,Warning;
        internal int? TranslationsToday;
        internal int WithBreakdown,WithThought;
        internal long Input,Output,Thought;

        internal static string ModelName(UsageRecord row)
        {
            return String.IsNullOrWhiteSpace(row.Model)?"未记录模型":row.Model.Trim();
        }
        internal static UsagePeriod Read(string key,DateTime now,out string[] periods)
        {
            bool hourly=key==Today;
            DateTime start=hourly?now.Date:DateTime.ParseExact(key+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture);
            string month=start.ToString("yyyy-MM",CultureInfo.InvariantCulture);
            string[] months;string warning;
            var rows=UsageHistory.Local.Read(month,out months,out warning);
            var data=new UsagePeriod {Key=key,Hourly=hourly,Start=start,Warning=warning};
            periods=new[]{Today}.Concat(months).ToArray();
            string prefix=start.ToString(hourly?"yyyy-MM-dd":"yyyy-MM",CultureInfo.InvariantCulture);
            data.Rows=rows.Where(row=>row.Time.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
            int size=hourly?24:DateTime.DaysInMonth(start.Year,start.Month);
            data.Buckets=Enumerable.Range(0,size).Select(i=>new UsageBucket()).ToArray();
            data.Last=hourly?now.Hour:start.Year==now.Year && start.Month==now.Month?now.Day-1:size-1;
            foreach(var row in data.Rows){
                var time=DateTime.ParseExact(row.Time,"yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture);
                int index=hourly?time.Hour:time.Day-1;
                data.Last=Math.Max(index,data.Last);
                data.Buckets[index].Add(row);
                data.Total.Add(row);
                if(row.Input>=0 && row.Output>=0){
                    data.WithBreakdown++;data.Input+=row.Input.Value;data.Output+=row.Output.Value;
                    if(row.Thought>=0){data.WithThought++;data.Thought+=row.Thought.Value;}
                }
            }
            var groups=data.Rows.GroupBy(ModelName,StringComparer.Ordinal)
                .Select(group=>{
                    var usage=new UsageBucket();
                    foreach(var row in group)usage.Add(row);
                    return new {Name=group.Key,Usage=usage};
                }).OrderByDescending(g=>g.Usage.Requests).ThenBy(g=>g.Name,StringComparer.Ordinal).ToArray();
            data.Models=groups.Select((g,i)=>new UsageModel {Name=g.Name,Amount=g.Usage.Requests,Unit=" 次",
                Share=g.Usage.Requests/(double)data.Rows.Length,Color=Colors[i%Colors.Length]}).ToArray();
            data.TokenModels=groups.Select((g,i)=>new UsageModel {Name=g.Name,Amount=g.Usage.Value(true),Unit=" token",
                Share=data.Total.Tokens>0?g.Usage.Tokens/(double)data.Total.Tokens:0,Color=Colors[i%Colors.Length]})
                .OrderByDescending(m=>m.Amount).ThenBy(m=>m.Name,StringComparer.Ordinal).ToArray();
            try {data.TranslationsToday=RecentStore.Local.CountForDay(now);}
            catch(System.IO.IOException){data.AddWarning("暂时无法读取今日翻译次数。");}
            catch(UnauthorizedAccessException){data.AddWarning("暂时无法读取今日翻译次数。");}
            if(data.Total.Missing>0)data.AddWarning(data.Total.Missing+" 次请求未返回总量，Token 仅合计已知值。");
            return data;
        }
        void AddWarning(string text){Warning=String.IsNullOrEmpty(Warning)?text:Warning+" "+text;}
        internal string Label(int index){return Hourly?index.ToString("00")+":00":Start.AddDays(index).ToString("M 月 d 日");}
        internal string Detail(int index)
        {
            var bucket=Buckets[index];
            return Label(index)+"   ·   "+bucket.Requests.ToString("N0")+" 次请求   ·   "+
                (bucket.Value(true).HasValue?bucket.Tokens.ToString("N0")+" token":"总量未返回")+
                (bucket.Missing>0 && bucket.Missing<bucket.Requests?"（部分已知）":"");
        }
    }
}
