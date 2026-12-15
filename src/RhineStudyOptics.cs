using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // Only vector transforms and two short gradient sweeps move while reading.
        // No timer, bitmap copy, frame callback or layout work on the UI thread.
        sealed class StudyDrift
        {
            readonly List<AnimationClock> clocks=new List<AnimationClock>();
            bool playing;
            internal void Add(Animatable layer,DependencyProperty property,double from,double to,double seconds,bool cycle=false)
            {
                var drift=new DoubleAnimation(from,to,TimeSpan.FromSeconds(seconds)){
                    RepeatBehavior=RepeatBehavior.Forever,AutoReverse=!cycle
                };
                if(!cycle)drift.EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut};
                Bind(layer,property,drift);
            }
            internal void Follow(TranslateTransform glint,string data,double seconds)
            {
                var path=PathGeometry.CreateFromGeometry(Geometry.Parse(data));
                path.Freeze();
                foreach(bool horizontal in new[]{true,false}){
                    var movement=new DoubleAnimationUsingPath{
                        PathGeometry=path,Duration=TimeSpan.FromSeconds(seconds),
                        RepeatBehavior=RepeatBehavior.Forever,
                        Source=horizontal?PathAnimationSource.X:PathAnimationSource.Y
                    };
                    Bind(glint,horizontal?TranslateTransform.XProperty:TranslateTransform.YProperty,movement);
                }
            }
            void Bind(Animatable layer,DependencyProperty property,DoubleAnimationBase drift)
            {
                Timeline.SetDesiredFrameRate(drift,20);
                var clock=drift.CreateClock();
                clock.Controller.Pause();
                layer.ApplyAnimationClock(property,clock);
                clocks.Add(clock);
            }
            internal void Play(bool enabled)
            {
                if(playing==enabled)return;
                playing=enabled;
                foreach(var clock in clocks){
                    if(enabled)clock.Controller.Resume();
                    else clock.Controller.Pause();
                }
            }
            internal void Release()
            {
                foreach(var clock in clocks)clock.Controller.Remove();
                clocks.Clear();
                playing=false;
            }
        }
        readonly StudyDrift studyFibres=new StudyDrift();
        readonly StudyDrift studyRings=new StudyDrift();
        readonly Dictionary<string,Grid> studyTraces=new Dictionary<string,Grid>();

        void InstallStudyOptics()
        {
            // Orbit and Receiver are outside the fast turn-on calibration layer.
            // A new word can therefore restart its acquisition without resetting the drift.
            var orbit=new RotateTransform();
            var receiver=new RotateTransform();
            ((Grid)studyInstrument.FindName("Orbit")).RenderTransform=orbit;
            ((Grid)studyInstrument.FindName("Receiver")).RenderTransform=receiver;
            studyRings.Add(orbit,RotateTransform.AngleProperty,0,360,68,true);
            studyRings.Add(receiver,RotateTransform.AngleProperty,5,-5,6.2);
            InstallStudyFibres("FlareLeft",true);
            InstallStudyFibres("FlareRight",false);
            InstallStudyTrace("Sentence",(Grid)Part<Border>("StudyContextBox").Child);
            InstallStudyTrace("Definition",(Grid)Part<StackPanel>("StudyRevealArea").Children[0]);
            InstallStudyTrace("Spelling",(Grid)Part<DockPanel>("StudySpellControls").Parent);
            var morphology=Part<Border>("StudyMorphBox");
            var contents=morphology.Child;
            var section=new Grid();
            morphology.Child=null;
            section.Children.Add(contents);
            morphology.Child=section;
            undoStudyTheme.Add(delegate{section.Children.Remove(contents);morphology.Child=contents;});
            InstallStudyTrace("Formation",section);

            // ApplyDesktopAppearance updates the dynamic resource for live previews
            // and for the Reduce motion setting. This layer never handles input.
            studyInstrument.SetResourceReference(UIElement.IsEnabledProperty,"RhineControlsMotion");
            studyInstrument.IsEnabledChanged+=StudyVisibilityChanged;
            studyInstrument.IsVisibleChanged+=StudyVisibilityChanged;
            studyInstrument.Loaded+=StudyMotionLoaded;
            studyInstrument.Unloaded+=StudyMotionUnloaded;
            StateChanged+=StudyOwnerChanged;
            RefreshStudyFlow();
        }
        void ReleaseStudyOptics()
        {
            studyInstrument.IsEnabledChanged-=StudyVisibilityChanged;
            studyInstrument.IsVisibleChanged-=StudyVisibilityChanged;
            studyInstrument.Loaded-=StudyMotionLoaded;
            studyInstrument.Unloaded-=StudyMotionUnloaded;
            StateChanged-=StudyOwnerChanged;
            SystemParameters.StaticPropertyChanged-=StudyMotionChanged;
            studyFibres.Release();
            studyRings.Release();
            studyTraces.Clear();
        }
        void InstallStudyFibres(string name,bool left)
        {
            var canvas=(Canvas)studyInstrument.FindName(name);
            var path=(System.Windows.Shapes.Path)canvas.Children[0];
            var flux=(LinearGradientBrush)path.Stroke.Clone();
            var travel=new TranslateTransform();
            var drift=new TranslateTransform();
            flux.RelativeTransform=travel;
            path.Stroke=flux;
            canvas.RenderTransform=drift;
            studyFibres.Add(travel,TranslateTransform.XProperty,left?-.24:.34,left?.36:-.22,left?5.2:6.4);
            studyFibres.Add(drift,TranslateTransform.YProperty,left?-2.5:3.5,left?3.5:-3.5,left?6.9:8.1);
            var tracer=new TranslateTransform();
            canvas.Children[2].RenderTransform=tracer;
            studyFibres.Follow(tracer,left?"M160.7,99.7 Q48.7,113.4 0.5,108.0":"M162.2,194.6 Q78.1,208.7 1,188.2",left?7.3:8.9);
        }
        void StudyMotionLoaded(object sender,RoutedEventArgs args)
        {
            SystemParameters.StaticPropertyChanged-=StudyMotionChanged;
            SystemParameters.StaticPropertyChanged+=StudyMotionChanged;
            RefreshStudyFlow();
        }
        void StudyMotionUnloaded(object sender,RoutedEventArgs args)
        {
            SystemParameters.StaticPropertyChanged-=StudyMotionChanged;
            studyFibres.Play(false);
            studyRings.Play(false);
        }
        void StudyMotionChanged(object sender,PropertyChangedEventArgs args)
        {
            if(args.PropertyName=="HighContrast" || args.PropertyName=="ClientAreaAnimation")RefreshStudyFlow();
        }
        void StudyVisibilityChanged(object sender,DependencyPropertyChangedEventArgs args){RefreshStudyFlow();}
        void StudyOwnerChanged(object sender,EventArgs args){RefreshStudyFlow();}
        void RefreshStudyFlow()
        {
            bool active=studyInstrument!=null && studyInstrument.IsLoaded && studyInstrument.IsVisible &&
                studyInstrument.IsEnabled && RhineActive && WorkspaceMotion && WindowState!=WindowState.Minimized;
            studyFibres.Play(active);
            studyRings.Play(active && !studyRevealed && studyScope.IsVisible);
        }

        // Keep the staggered arrival cues behind the text. One full surface
        // handles each region without adding a bottom rule or changing its bounds.
        void InstallStudyTrace(string key,Grid host)
        {
            var glow=((LinearGradientBrush)studyInstrument.Resources["Arrival"]).Clone();
            glow.RelativeTransform=new TranslateTransform();
            var frame=new Grid{IsHitTestVisible=false,Opacity=0,Background=glow};
            Grid.SetColumnSpan(frame,5);
            Grid.SetRowSpan(frame,5);
            Panel.SetZIndex(frame,-1);
            host.Children.Add(frame);
            undoStudyTheme.Add(delegate{host.Children.Remove(frame);});
            studyTraces.Add(key,frame);
        }
        void TraceStudySection(string name,int delay)
        {
            if(studyInstrument==null || !WorkspaceMotion || !IsVisible || WindowState==WindowState.Minimized)return;
            var frame=studyTraces[name];
            // Move the light in brush space. Text, hit targets and the section's
            // measured size are independent of the sweep and remain selectable.
            var travel=(TranslateTransform)frame.Background.RelativeTransform;
            double from=name=="Definition" || name=="Spelling"?.49:-.49;
            var motion=new DoubleAnimation(from,-from,TimeSpan.FromMilliseconds(375)){
                BeginTime=TimeSpan.FromMilliseconds(delay),FillBehavior=FillBehavior.Stop,
                EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut}
            };
            travel.BeginAnimation(TranslateTransform.XProperty,motion);
            RhineScope.Exposure(frame,0,frame.Opacity,delay+1,0,delay+85,.085,delay+186,.095,delay+370,0);
        }
        void SignalStudyAction(Button button,int delay)
        {
            if(studyInstrument==null || !WorkspaceMotion || button.Visibility!=Visibility.Visible || button.Template==null)return;
            button.ApplyTemplate();
            var surface=button.Template.FindName("Transit",button) as Border;
            if(surface!=null)RhineScope.Exposure(surface,0,0,delay+1,0,delay+54,.9,delay+148,.66,delay+418,0);
        }
        void BeginStudyInstruments()
        {
            RefreshStudyFlow();
            // A quick score or undo can re-use the same section before its
            // last AI cue ended. Clear the old exposure before the next word.
            foreach(var layer in studyTraces.Values){
                layer.BeginAnimation(OpacityProperty,null);
                layer.Background.RelativeTransform.BeginAnimation(TranslateTransform.XProperty,null);
            }
            if(!WorkspaceMotion)return;
            if(studyMode==StudyModeKind.Quiz){
                int delay=115;
                foreach(var button in quizOptionButtons){
                    SignalStudyAction(button,delay);
                    delay+=56;
                }
            }else if(studyMode==StudyModeKind.Spelling){
                TraceStudySection("Spelling",115);
                SignalStudyAction(Part<Button>("StudySpellCheckBtn"),220);
            }else SignalStudyAction(Part<Button>("StudyRevealBtn"),227);
            if(Part<Border>("StudyContextFrame").Visibility==Visibility.Visible)
                TraceStudySection("Sentence",studyMode==StudyModeKind.Flashcard?131:48);
        }
        void SignalStudyAnswer()
        {
            if(studyInstrument==null || !WorkspaceMotion)return;
            TraceStudySection("Definition",132);
            if(ExtraPractice)SignalStudyAction(Part<Button>("PracticeNext"),199);
            else{
                int delay=195;
                foreach(Button button in Part<System.Windows.Controls.Primitives.UniformGrid>("StudyRateRow").Children){
                    SignalStudyAction(button,delay);
                    delay+=34;
                }
            }
        }
    }
}
