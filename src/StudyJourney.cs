using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;

namespace Pisces
{
    internal enum LessonStage { Learn, Recall, Meaning, Spell, Retry }
    internal sealed class PracticeOptions
    {
        public int Mode {get;set;} // 0 light, 1 standard, 2 deep, 3 custom
        public int Group {get;set;}
        public int Cue {get;set;} // context, meaning, audio
        public int Choices {get;set;}
        public int Spelling {get;set;}
        public PracticeOptions(){Mode=1; Group=5; Choices=Spelling=1;}
        internal int QuizScope { get{return Mode==3 ? Choices:Mode;} }
        internal int SpellScope { get{return Mode==3 ? Spelling:Mode;} }
        internal PracticeOptions Copy(){return (PracticeOptions)MemberwiseClone();}
        internal bool Valid {get{return Mode>=0 && Mode<=3 && (Group==5 || Group==10 || Group==15) &&
            Cue>=0 && Cue<=2 && Choices>=0 && Choices<=2 && Spelling>=0 && Spelling<=2;}}
    }

    // Separate from plan progress: spelling or listening never changes a recognition interval.
    internal sealed class PracticeData
    {
        public PracticeOptions Options {get;set;}
        public Dictionary<string,int> Weak {get;set;}
        public PracticeData(){Options=new PracticeOptions(); Weak=new Dictionary<string,int>();}
    }
    internal sealed partial class VocabStore
    {
        PracticeData training;
        string TrainingFile {get{return Path.Combine(directory,"practice.json");}}
        PracticeData Training()
        {
            if(training==null){
                var data=ReadData(TrainingFile,new PracticeData());
                if(data.Options==null || !data.Options.Valid)data.Options=new PracticeOptions();
                if(data.Weak==null)data.Weak=new Dictionary<string,int>();
                training=data;
            }
            return training;
        }
        internal PracticeOptions PracticeSettings(){lock(gate)return Training().Options.Copy();}
        internal void SavePracticeSettings(PracticeOptions options)
        {
            lock(gate){
                if(!options.Valid)throw new ArgumentException("Invalid practice settings");
                Training().Options=options.Copy();
                CommitTraining();
            }
        }
        void CommitTraining()
        {
            try{Persist(TrainingFile,training);}
            catch{training=null;throw;}
        }
        internal string[] WeakKeys(int bit)
        {
            lock(gate)return Training().Weak.Where(p=>(p.Value & bit)!=0).Select(p=>p.Key).ToArray();
        }
        internal int WeakSkills(string key)
        {
            lock(gate){int bits; return Training().Weak.TryGetValue(key,out bits)?bits:0;}
        }
        internal void SetWeakSkills(string key,int bits)
        {
            lock(gate){
                if(WeakSkills(key)==bits)return;
                if(bits==0)training.Weak.Remove(key);else training.Weak[key]=bits;
                CommitTraining();
            }
        }
    }

    internal sealed class LessonStep
    {
        internal readonly StudySessionCard Card;
        internal readonly LessonStage Stage;
        internal readonly int Group;
        internal LessonStep(StudySessionCard card,LessonStage stage,int group)
        {Card=card;Stage=stage;Group=group;}
    }
    internal sealed class LessonAnswer
    {
        internal LessonStep Step;
        internal int Score;
        internal int Before;
        internal LessonStep[] Queue;
    }

    internal sealed class StudyJourney
    {
        internal const int Meaning=1, Writing=2, Listening=4;
        readonly List<LessonStep> pending=new List<LessonStep>();
        internal readonly List<LessonAnswer> Answers=new List<LessonAnswer>();
        internal readonly PracticeOptions Options;
        readonly VocabStore store;
        internal readonly bool PracticeOnly;
        internal readonly int Total;
        internal LessonStep Current {get{return pending.FirstOrDefault();}}
        internal bool CanResume(string planId)
        {
            return pending.Count!=0 && pending.All(step=>step.Card.PlanId!=null ?
                step.Card.PlanId==planId:store.Contains(step.Card.Entry.Word));
        }
        internal bool Extra {get{return Current!=null && Current.Stage!=LessonStage.Learn;}}
        internal bool SpellingNow {get{return Current!=null && (Current.Stage==LessonStage.Spell || Current.Stage==LessonStage.Retry);}}
        internal int Skill {get{return SpellingNow?(Options.Cue==2?Listening:Writing):Meaning;}}
        internal StudyJourney(StudySessionCard[] cards,PracticeOptions options,VocabStore vocab,bool only=false)
        {
            Options=options.Copy();store=vocab;PracticeOnly=only;Total=cards.Length;
            for(int i=0;i<cards.Length;i++)
                pending.Add(new LessonStep(cards[i],only?LessonStage.Spell:LessonStage.Learn,i/Options.Group));
        }
        bool SamePhase(LessonStep step)
        {
            // A retry belongs to the same set, not a new word in its denominator.
            return SpellingNow ? step.Stage==LessonStage.Spell :
                step.Stage==Current.Stage && step.Group==Current.Group;
        }
        internal int Position {get{return Answers.Count(a=>SamePhase(a.Step))+(Current.Stage==LessonStage.Retry?0:1);}}
        internal int StageTotal {get{return Answers.Count(a=>SamePhase(a.Step))+pending.Count(SamePhase);}}
        // With no distractors there is no evidence of a correct choice.
        internal void ReplaceQuizWithRecall()
        {
            var step=Current;
            if(step!=null && step.Stage==LessonStage.Meaning)
                pending[0]=new LessonStep(step.Card,LessonStage.Recall,step.Group);
        }
        internal void Advance(int score)
        {
            var step=Current;
            var key=step.Card.Entry.Key;
            int before=store.WeakSkills(key);
            if(SpellingNow || step.Stage==LessonStage.Meaning)
                store.SetWeakSkills(key,score<3?before|Skill:before & ~Skill);
            Answers.Add(new LessonAnswer{Step=step,Score=score,Before=before,Queue=pending.ToArray()});
            pending.RemoveAt(0);
            if(step.Stage==LessonStage.Learn && (Current==null || Current.Group!=step.Group)){
                var group=Answers.Where(a=>a.Step.Stage==LessonStage.Learn && a.Step.Group==step.Group).ToArray();
                var drills=new List<LessonStep>();
                foreach(var a in group.Where(a=>a.Score==1))
                    drills.Add(new LessonStep(a.Step.Card,LessonStage.Recall,step.Group));
                if(Options.QuizScope>0)foreach(var a in group){
                    if(Options.QuizScope==2 || a.Score<3 || (a.Before & Meaning)!=0)
                        drills.Add(new LessonStep(a.Step.Card,LessonStage.Meaning,step.Group));
                }
                pending.InsertRange(0,drills);
            }
            if(step.Stage==LessonStage.Spell && score<3)
                pending.Insert(Math.Min(2,pending.Count),new LessonStep(step.Card,LessonStage.Retry,step.Group));
            if(pending.Count==0 && !PracticeOnly && Options.SpellScope>0 &&
                step.Stage!=LessonStage.Spell && step.Stage!=LessonStage.Retry)ScheduleWriting();
        }
        void ScheduleWriting()
        {
            var mistakes=new HashSet<string>(Answers.Where(a=>a.Score<3).Select(a=>a.Step.Card.Entry.Key));
            var groups=Answers.Where(a=>a.Step.Stage==LessonStage.Learn).GroupBy(a=>a.Step.Group);
            foreach(var group in groups){
                var picks=group.Where(a=>Options.SpellScope==2 || mistakes.Contains(a.Step.Card.Entry.Key) ||
                    (a.Before & (Options.Cue==2?Listening:Writing))!=0).ToList();
                // Include one independent recall check per group, even for perfect ratings.
                if(Options.SpellScope==1){
                    var sample=group.Except(picks).OrderBy(a=>a.Score).ThenBy(a=>a.Step.Card.Entry.ReviewCount).FirstOrDefault();
                    if(sample!=null)picks.Add(sample);
                }
                foreach(var a in picks)pending.Add(new LessonStep(a.Step.Card,LessonStage.Spell,0));
            }
        }
        internal void Undo()
        {
            var last=Answers.Last();
            if(last.Step.Stage==LessonStage.Meaning || last.Step.Stage==LessonStage.Spell || last.Step.Stage==LessonStage.Retry)
                store.SetWeakSkills(last.Step.Card.Entry.Key,last.Before);
            pending.Clear();pending.AddRange(last.Queue);Answers.RemoveAt(Answers.Count-1);
        }
        internal StudySessionCard[] WeakCards()
        {
            return Answers.GroupBy(a=>a.Step.Card.Entry.Key).Where(g=>g.Any(a=>a.Step.Stage==LessonStage.Spell)?
                g.Last().Score<3:g.Any(a=>a.Score<3))
                .Select(g=>g.Last().Step.Card).ToArray();
        }
    }
}
