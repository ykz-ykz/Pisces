using System;
using System.Collections.Generic;

namespace Pisces
{
    // Optimal string alignment: backtrack the edit path, including adjacent swaps.
    internal sealed class SpellingDiff
    {
        internal readonly bool[] Input,Target;
        internal int Missing,Extra,Replaced,Swapped;
        internal bool Correct {get{return Missing+Extra+Replaced+Swapped==0;}}
        static bool Equal(char a,char b){return Char.ToUpperInvariant(a)==Char.ToUpperInvariant(b);}
        internal SpellingDiff(string typed,string word)
        {
            int n=typed.Length,m=word.Length;
            Input=new bool[n]; Target=new bool[m];
            if(String.Equals(typed,word,StringComparison.OrdinalIgnoreCase))return;
            // Bound work even for a large pasted note.
            if((long)(n+1)*(m+1)>500000){Replaced=1;return;}
            var cost=new int[n+1,m+1];
            for(int i=0;i<=n;i++)cost[i,0]=i;
            for(int j=0;j<=m;j++)cost[0,j]=j;
            for(int i=1;i<=n;i++)for(int j=1;j<=m;j++){
                int best=Math.Min(cost[i-1,j],cost[i,j-1])+1;
                best=Math.Min(best,cost[i-1,j-1]+(Equal(typed[i-1],word[j-1])?0:1));
                if(i>1 && j>1 && Equal(typed[i-2],word[j-1]) && Equal(typed[i-1],word[j-2]))
                    best=Math.Min(best,cost[i-2,j-2]+1);
                cost[i,j]=best;
            }
            while(n>0 || m>0){
                if(n>0 && m>0 && Equal(typed[n-1],word[m-1])){n--;m--;continue;}
                if(n>1 && m>1 && Equal(typed[n-2],word[m-1]) && Equal(typed[n-1],word[m-2]) && cost[n,m]==cost[n-2,m-2]+1){
                    Input[n-1]=Input[n-2]=Target[m-1]=Target[m-2]=true;
                    n-=2;m-=2;Swapped++;
                }else if(n>0 && cost[n,m]==cost[n-1,m]+1){Input[--n]=true;Extra++;}
                else if(m>0 && cost[n,m]==cost[n,m-1]+1){Target[--m]=true;Missing++;}
                else{Input[--n]=Target[--m]=true;Replaced++;}
            }
        }
        internal string Description()
        {
            var parts=new List<string>();
            if(Missing>0)parts.Add("漏写");
            if(Extra>0)parts.Add("多写");
            if(Swapped>0)parts.Add("顺序颠倒");
            if(Replaced>0)parts.Add("拼写有误");
            return String.Join(" · ",parts);
        }
    }
}
