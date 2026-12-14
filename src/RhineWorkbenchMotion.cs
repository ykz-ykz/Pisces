using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // Animate only the leaf that changed. Editors, selection and caret never
        // inherit a reveal from their parent, even on a fast second response.
        readonly HashSet<FrameworkElement> deskCues=new HashSet<FrameworkElement>();
        int deskGrammarTurn,deskFilesSlot;

        static DoubleAnimationUsingKeyFrames DeskEase(double from,double to,int delay,int duration)
        {
            var curve=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
            curve.KeyFrames.Add(new LinearDoubleKeyFrame(from,TimeSpan.Zero));
            if(delay>0)curve.KeyFrames.Add(new LinearDoubleKeyFrame(from,TimeSpan.FromMilliseconds(delay)));
            curve.KeyFrames.Add(new SplineDoubleKeyFrame(to,TimeSpan.FromMilliseconds(delay+duration),new KeySpline(.19,.74,.20,1)));
            return curve;
        }
        void DeskCue(string name,int delay,double dx,double dy,double alpha=.14)
        {
            DeskCue(Desk<FrameworkElement>(name),delay,dx,dy,alpha);
        }
        void DeskCue(FrameworkElement layer,int delay,double dx,double dy,double alpha=.14)
        {
            // IsVisibleChanged travels down the tree. On the first frame the
            // workbench is visible while its children still report the old value.
            if(layer.Visibility!=Visibility.Visible || !DeskCanAnimate)return;
            var transform=layer.RenderTransform as TranslateTransform;
            if(transform==null || transform.IsFrozen)layer.RenderTransform=transform=new TranslateTransform();
            if(!deskCues.Add(layer)){
                alpha=Math.Max(alpha,layer.Opacity);
                dx=transform.X;dy=transform.Y;delay=0;
            }
            transform.BeginAnimation(TranslateTransform.XProperty,DeskEase(dx,0,delay,274));
            transform.BeginAnimation(TranslateTransform.YProperty,DeskEase(dy,0,delay,274));
            var opacity=DeskEase(alpha,1,delay,274);
            opacity.Completed+=delegate{deskCues.Remove(layer);};
            layer.BeginAnimation(OpacityProperty,opacity);
        }
        void GrowDeskLine(string name,int delay,bool reverse)
        {
            var plate=Desk<FrameworkElement>(name);
            if(plate.Visibility!=Visibility.Visible)return;
            var transform=new ScaleTransform();
            plate.RenderTransform=transform;
            plate.RenderTransformOrigin=new Point(reverse?1:0,0);
            deskCues.Add(plate);
            var draw=DeskEase(.04,1,delay,339);
            draw.Completed+=delegate{deskCues.Remove(plate);};
            transform.BeginAnimation(ScaleTransform.ScaleXProperty,draw);
        }
        void StopDeskSections()
        {
            ++deskGrammarTurn;
            foreach(var layer in deskCues){
                layer.BeginAnimation(OpacityProperty,null);
                layer.RenderTransform=Transform.Identity;
            }
            deskCues.Clear();
            Desk<Grid>("Analysis").BeginAnimation(HeightProperty,null);
        }
        void DeskLanguages(int at)
        {
            DeskCue("Language",at,-8,0);
            DeskCue("Reverse",at+41,-4,0);
            DeskCue("Target",at+93,9,0);
            DeskCue("Paste",at+128,6,0,.5);
            DeskCue("Clear",at+157,6,0,.5);
        }
        void DeskCaption(string side,int at,bool fresh)
        {
            PulseDeskPin(side+"Pin",at);
            DeskCue(side+"Title",at+12,-5,0,fresh?.18:.73);
            DeskCue(side+"Index",at+64,-11,0,fresh?.12:.44);
        }
        void RevealDeskFolio(bool opening,int at=0)
        {
            if(!DeskCanAnimate || Desk<Grid>("Folio").Visibility!=Visibility.Visible)return;
            if(opening){
                DeskCue("Folio",at,29,5,.05);
                ExposeRhinePlate(Desk<Grid>("FolioCard"),Math.Max(0,at-28));
            }
            DeskCue("FolioTab",at+54,opening?-7:-3,0,opening?.1:.63);
            DeskCue("Word",at+76,-8,0,opening?.15:.48);
            DeskCue("Sound",at+117,0,6,.22);
            DeskCue("Meaning",at+156,0,6,.22);
            DeskCue("ReadWord",at+176,5,0,.48);
            DeskCue("SaveWord",at+211,5,0,.48);
            PulseDeskPin("FolioPin",at+180);
        }
        void RefreshDeskSections(bool entering)
        {
            // Shuffle the instruments as units. The controls inside each one
            // still resolve in reading order and existing text never gets masked.
            int target=0,actions=123;
            if(entering){
                var slots=RhineOrder(9);
                const int step=36;
                int languages=slots[0]*step,origin=slots[1]*step;
                target=slots[2]*step;actions=slots[3]*step;
                int lexicon=slots[4]*step,serial=slots[5]*step,folio=slots[6]*step;
                int keys=slots[7]*step,history=slots[8]*step;
                deskFilesSlot=history+46;
                DeskLanguages(languages);
                ExposeRhinePlate(Desk<DockPanel>("LanguageBar"),languages);
                GrowDeskLine("Division",languages+26,languages>origin);
                DeskCaption("Source",origin,true);
                DeskCue("Length",origin+79,6,0);
                DeskCue("Tabs",languages,-7,0);
                DeskCue("LexiconTab",lexicon,-10,0);
                DeskCue("LexiconName",lexicon+69,0,6);
                DeskCue("SpecimenTab",serial,8,0);
                DeskCue("Barcode",serial+57,0,-6);
                ExposeRhinePlate(Desk<StackPanel>("Serial"),serial);
                RevealDeskFolio(true,folio);
                DeskCue("Keys",keys,0,8);
                ExposeRhinePlate(Desk<Grid>("Keys"),keys);
                GrowDeskLine("FileRule",history,history>keys);
                DeskCue("RecentHeading",history,-8,0);
                DeskCue("RecentIndex",history+61,-6,0);
                DeskCue("AllFiles",history+100,0,6);
                RevealDeskRows(deskFilesSlot);
                DeskCue("Translate",actions+56,9,0,.6);
                ExposeRhinePlate(Desk<DockPanel>("Actions"),actions);
            }
            DeskCaption("Target",target,entering);
            DeskCue("ReadTarget",target+58,6,0,.44);
            DeskCue("Copy",target+101,6,0,.44);
            DeskCue("Grammar",actions,0,7,.29);
            DeskCue("Detail",actions+47,0,7,.29);
            DeskCue("Tokens",actions+79,9,0,.27);
        }
        void RevealDeskRows(int delay)
        {
            var rows=Part<StackPanel>("HomeRecentRows").Children;
            if(rows.Count==0)return;
            var slot=RhineOrder(rows.Count);
            for(int i=0;i<rows.Count;i++){
                var host=(FrameworkElement)rows[i];
                var frame=host as Border;
                if(frame==null){DeskCue(host,delay,0,5);continue;}
                var line=(Grid)((Button)frame.Child).Content;
                RevealDeskRow(line,delay+slot[i]*56);
            }
        }
        void RevealDeskRow(Grid line,int at)
        {
            ExposeRhinePlate(line,Math.Max(0,at-55));
            foreach(FrameworkElement column in line.Children){
                DeskCue(column,at,-6,0,.12);at+=35;
            }
        }

        // Capture the currently displayed height before replacing a loading
        // row. The following controls track both open and close continuously.
        void RevealDeskAnalysis()
        {
            if(!DeskCanAnimate)return;
            var host=Desk<Grid>("Analysis");
            var panel=Part<Border>("WorkbenchGrammar");
            double from=host.ActualHeight;
            panel.Measure(new Size(host.ActualWidth,Double.PositiveInfinity));
            double to=panel.Visibility==Visibility.Visible?panel.DesiredSize.Height:0;
            host.BeginAnimation(HeightProperty,DeskEase(from,to,0,to>from?302:192));
            var rows=Part<StackPanel>("WorkbenchGrammarContent").Children;
            if(rows.Count==0)return;
            var order=RhineOrder(Math.Min(8,rows.Count));
            for(int i=0;i<order.Length;i++){
                var row=(FrameworkElement)rows[i];
                int at=34+order[i]*42;
                if(at<240)ExposeRhinePlate(row,at);
                DeskCue(row,at,0,8,.29);
            }
        }
        async void RequestDeskGrammar()
        {
            int turn=++deskGrammarTurn;
            var request=ToggleWorkbenchGrammar();
            if(rhineBench!=null){
                DeskCue("Grammar",0,-3,0,.78);
                RevealDeskAnalysis();
            }
            bool pending=!request.IsCompleted;
            await request;
            if(pending && turn==deskGrammarTurn && rhineBench!=null && Part<Border>("WorkbenchGrammar").IsVisible)
                RevealDeskAnalysis();
        }
    }
}
