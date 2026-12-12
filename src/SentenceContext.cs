using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Pisces
{
    internal static class SentenceContext
    {
        // Budget the surrounding material only. Token counts are reported by the model.
        internal const int ExtraBytes = 144;
        const string AdjacentCjk = @"[\p{IsCJKUnifiedIdeographs}\p{IsHiragana}\p{IsKatakana}“「『]";
        static readonly Regex Endings = new Regex(@"(?:[。！？!?]+|\.(?=[”’""」』）)\]]*(?:\s|$|"+AdjacentCjk+@"))|…+)[”’""」』）)\]]*",RegexOptions.Compiled);
        static readonly Regex AttachedText = new Regex(@"\G"+AdjacentCjk,RegexOptions.Compiled);

        internal static bool TryApplyBridgeContext(Reading reading,string context,int? offset)
        {
            if(String.IsNullOrWhiteSpace(context))return false;
            string selection=reading.Selection;
            int start=offset ?? -1;
            if(start<0 || start>context.Length-selection.Length ||
                String.CompareOrdinal(context,start,selection,0,selection.Length)!=0)
            {
                start=context.IndexOf(selection,StringComparison.Ordinal);
                if(start<0)start=context.IndexOf(selection,StringComparison.OrdinalIgnoreCase);
            }
            if(start<0)return false;
            reading.Before=context.Substring(0,start);
            reading.After=context.Substring(start+selection.Length);
            return true;
        }

        internal static void Trim(Reading reading)
        {
            string text=reading.Before+reading.Selection+reading.After;
            int start=reading.Before.Length, end=start+reading.Selection.Length;
            var breaks=new List<int> { 0 };
            foreach(Match match in Endings.Matches(text)) breaks.Add(match.Index+match.Length);
            if(breaks[breaks.Count-1]!=text.Length) breaks.Add(text.Length);
            int first=0;
            while(first+1<breaks.Count-1 && breaks[first+1]<=start) first++;
            int last=first+1;
            while(last<breaks.Count-1 && breaks[last]<end) last++;

            string left=text.Substring(breaks[first],start-breaks[first]);
            string right=text.Substring(end,breaks[last]-end);
            int cost=Encoding.UTF8.GetByteCount(left)+Encoding.UTF8.GetByteCount(right);
            // A short or elliptical sentence can benefit from one complete adjacent sentence.
            if(reading.Selection.Length<=64 && last==first+1 && cost<ExtraBytes/2)
            {
                if(first>0 && cost+Encoding.UTF8.GetByteCount(text.Substring(breaks[first-1],breaks[first]-breaks[first-1]))<=ExtraBytes)
                    left=text.Substring(breaks[first-1],start-breaks[first-1]);
                else if(last+1<breaks.Count && !AttachedText.IsMatch(text,breaks[last]) &&
                    cost+Encoding.UTF8.GetByteCount(text.Substring(breaks[last],breaks[last+1]-breaks[last]))<=ExtraBytes)
                    right=text.Substring(end,breaks[last+1]-end);
            }
            int leftBudget=Math.Max(ExtraBytes/2,ExtraBytes-Encoding.UTF8.GetByteCount(right));
            reading.Before=Fit(left,leftBudget,true);
            reading.After=Fit(right,ExtraBytes-Encoding.UTF8.GetByteCount(reading.Before),false);
        }
        static string Fit(string value,int budget,bool suffix)
        {
            int edge=suffix ? value.Length : 0;
            while(suffix ? edge>0 : edge<value.Length)
            {
                int index=suffix ? edge-1 : edge;
                if(suffix && index>0 && Char.IsSurrogatePair(value,index-1)) index--;
                int width=Char.IsSurrogatePair(value,index) ? 2 : 1;
                char c=value[index];
                budget-=width==2 ? 4 : c<128 ? 1 : c<2048 ? 2 : 3;
                if(budget<0) break;
                edge=suffix ? index : index+width;
            }
            return suffix ? value.Substring(edge) : value.Substring(0,edge);
        }
    }
}
