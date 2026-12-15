using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;

namespace Pisces
{
    // All WPF sound decisions are made on the UI thread. Quiet leases can
    // also be held by audio workers. Loading a window or a library does not
    // open an output device (in particular for background tray startup).
    internal static class UiSound
    {
        static readonly object Gate=new object();
        static Action<string,double> output;
        static double gain;
        static int quiet;
        static bool boot;
        static readonly Dictionary<string,int> variants=new Dictionary<string,int>();
        static readonly Random random=new Random();
        static int lastTime;
        static string last;
        static Window origin;
        static DependencyObject source;
        static int gesture;

        internal static void Start(Action<string,double> play)
        {
            lock(Gate)output=play;
        }
        internal static void Configure(bool enabled,int volume)
        {
            lock(Gate){
                gain=enabled?Math.Max(0,Math.Min(100,volume))*.01:0;
                if(gain<=0)Stop();
            }
        }
        internal static void Prepare()
        {
            lock(Gate){
                if(output==UiAudioPlayer.Play && gain>0 && quiet==0)UiAudioPlayer.Prepare();
            }
        }
        static void Stop()
        {
            boot=false;
            last=null;
            if(output!=null)UiAudioPlayer.Stop();
        }
        internal static void StopBoot(){lock(Gate)if(boot)Stop();}
        internal static void Copy(bool ok){Play(ok?"copy":"reject");}
        // A click advances through contrasting gestures. Keep the exact take
        // for volume comparisons, independent of normal randomized playback.
        static readonly string[] previews={"nav1","reveal1","turn1","send","result","right","wrong","finish"};
        static int previewIndex=-1;
        internal static void Preview(){Audition(true);}
        internal static void PreviewLevel(){Audition(false);}
        static void Audition(bool advance)
        {
            lock(Gate){
                if(output==null || quiet>0 || gain<=0)return;
                if(advance)previewIndex=(previewIndex+1)%previews.Length;
                Stop();
                Play(previews[Math.Max(previewIndex,0)],true);
            }
        }
        internal static void Intro(){Play("boot",true);}
        internal static void Shutdown()
        {
            lock(Gate){output=null;boot=false;}
            UiAudioPlayer.Dispose();
        }

        sealed class Silence : IDisposable
        {
            bool released;
            public void Dispose()
            {
                lock(Gate){
                    if(!released)quiet--;
                    released=true;
                }
            }
        }
        internal static IDisposable Quiet()
        {
            lock(Gate){
                if(++quiet==1)Stop();
                return new Silence();
            }
        }

        // Repeated takes have different contact surfaces but identical timing.
        // Pick either of the two remaining takes, never the one just heard.
        static string Take(string id)
        {
            switch(id){
            case "nav":case "tab":case "tap":case "turn":case "reveal":
                int previous;
                int i=variants.TryGetValue(id,out previous)?(previous+random.Next(1,3))%3:random.Next(3);
                variants[id]=i;
                return id+(i+1);
            default:return id;
            }
        }
        static void Play(string id,bool explicitRequest=false)
        {
            lock(Gate){
                if(output==null || quiet>0 || gain<=0)return;
                int now=Environment.TickCount;
                int elapsed=unchecked(now-lastTime);
                if(!explicitRequest && last!=null && elapsed>=0){
                    // Do not double a command forwarded by the alternate shell.
                    // A local or cached result may arrive in the same frame.
                    if(id==last && elapsed<75)return;
                    if(id=="result" && last=="send" && elapsed<144)return;
                    if(elapsed<50 && (id=="nav" || id=="tap" || id=="tab"))return;
                }
                if(boot)Stop();
                last=id;lastTime=now;boot=id=="boot";
                output(Take(id),gain);
            }
        }
        internal static void Cue(Window owner,string id)
        {
            if(owner!=null && owner.IsVisible && owner.WindowState!=WindowState.Minimized)
                Play(id);
        }

        // SelectionChanged also fires during load, restoration and auto-layout.
        // A gesture ends after the deferred navigation commit (DataBind) and
        // before a later, unrelated input can inherit it.
        static void Input(object sender,InputEventArgs args)
        {
            RememberInput((Window)sender,args.OriginalSource as DependencyObject);
        }
        static void RememberInput(Window owner,DependencyObject target)
        {
            if(output==null || gain<=0)return;
            origin=owner;
            source=target;
            while(source is FrameworkContentElement)source=((FrameworkContentElement)source).Parent;
            int current=++gesture;
            origin.Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(delegate{
                if(gesture==current){origin=null;source=null;}
            }));
        }
        internal static void Gesture(Window owner,string id)
        {
            if(owner==origin)Cue(owner,id);
        }
        internal static void SelectTab(Window owner,FrameworkElement strip)
        {
            // Pointer position is not a reliable proxy for intent. Auto-selection
            // can run underneath a stationary pointer while the user types.
            if(owner==origin && source is System.Windows.Media.Visual &&
                (source==strip || strip.IsAncestorOf(source)))Cue(owner,"tab");
        }
        internal static void Watch(Window owner)
        {
            owner.PreviewMouseDown+=Input;
            owner.PreviewMouseUp+=Input;
            owner.PreviewKeyDown+=Input;
            owner.PreviewKeyUp+=Input;
            owner.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(Click),true);
        }
        static void Click(object sender,RoutedEventArgs args)
        {
            var owner=(Window)sender;
            var b=args.OriginalSource as ButtonBase;
            if(b==null || !b.IsEnabled || b is RadioButton)return;
            // UI Automation can invoke a button without a mouse or key event.
            // Its click still precedes the deferred CommitNavigation. The
            // commit checks for an actual page change before playing a cue.
            if(owner!=origin && b is Button)RememberInput(owner,b);
            var toggle=b as CheckBox;
            if(toggle!=null){
                if(b.Name!="UiSounds")Cue(owner,toggle.IsChecked==true?"on":"off");
                return;
            }
            // Explicit allowlist: voice controls, typing, scrolling, repeat
            // buttons inside sliders, hovers and system chrome remain silent.
            switch(b.Name){
            case "Pin":case "RhinePin":Cue(owner,owner.Topmost?"pin":"unpin");break;
            case "HeaderToggle":Cue(owner,((ToggleButton)b).IsChecked==true?"open":"close");break;
            case "RecentSearchClear":case "VocabSearchClear":case "HomeClear":Cue(owner,"clear");break;
            case "HomeGrammar":case "StudyAtlasBtn":case "OpenVocabBook":
            case "OpenWordbooks":case "SwitchPlanBtn":case "StudyGoalBtn":
            case "AboutCredits":case "AboutLicense":case "ModelMenu":
            case "UsageDetails":
            case "CreateWordbookPlan":case "HomeDetail":Cue(owner,"open");break;
            case "BackFromBooks":case "BackFromVocab":case "ExitStudySession":
            case "BackFromRecent":case "SummaryBack":case "Cancel":Cue(owner,"close");break;
            case "SwapShortcuts":Cue(owner,"swap");break;
            case "StudyGenExample":case "StudyMorphAiBtn":case "RefreshModels":
            case "RefreshWordbooks":case "VocabSortBtn":case "RecentLocations":
            case "FromClipboard":case "WriteTranslation":case "StudyAutoSpeakBtn":
            case "StudyAutoAiBtn":case "CheckUpdate":Cue(owner,"tap");break;
            }
        }
    }
}
