using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // Static art stays off the render loop. The scope and progress mask above it
        // use only transforms and opacity, independent of the AI result layout.
        static readonly SolidColorBrush NightInk=RhineArt.Ink("#F3F2EF");
        static readonly SolidColorBrush NightMuted=RhineArt.Ink("#C2C0BE");
        static readonly SolidColorBrush NightOrange=RhineArt.Ink("#FFBB79");
        static readonly SolidColorBrush NightGreen=RhineArt.Ink("#BBE4AC");
        static readonly SolidColorBrush NightCoral=RhineArt.Ink("#FFA38F");
        static readonly SolidColorBrush NightPanel=RhineArt.Ink("#E5212225");
        static readonly SolidColorBrush NightChip=RhineArt.Ink("#DE353334");
        static readonly SolidColorBrush NightEdge=RhineArt.Ink("#616266");
        static readonly SolidColorBrush NightBlack=RhineArt.Ink("#111315");
        Brush CardAccent {get{return RhineActive?NightOrange:Accent;}}
        Brush CardMuted {get{return RhineActive?NightMuted:Muted;}}
        Brush CardGreen {get{return RhineActive?NightGreen:StudyGreenInk;}}
        Brush CardCoral {get{return RhineActive?NightCoral:StudyCoralInk;}}
        Brush CardInk {get{return RhineActive?NightInk:(Brush)view.FindResource("Ink");}}
        Grid studyInstrument;
        Canvas studyScope;
        double studyAxisShift;
        List<Action> undoStudyTheme;

        // Changing the theme must leave the original bindings, templates and layout
        // intact. Snapshot only the local properties owned by this layer.
        void StudyOverride(DependencyObject element,DependencyProperty key,object value)
        {
            object before=element.ReadLocalValue(key);
            undoStudyTheme.Add(delegate{
                if(before==DependencyProperty.UnsetValue)element.ClearValue(key);
                else element.SetValue(key,before);
            });
            element.SetValue(key,value);
        }

        void NightButton(Button button,bool restore)
        {
            var template=(ControlTemplate)studyInstrument.Resources["NightButton"];
            if(restore){
                StudyOverride(button,Control.TemplateProperty,template);
                undoStudyTheme.Add(delegate{
                    button.MouseEnter-=MoveStudyHighlight;
                    button.MouseLeave-=MoveStudyHighlight;
                });
            }
            else button.Template=template;
            button.MouseEnter+=MoveStudyHighlight;
            button.MouseLeave+=MoveStudyHighlight;
        }

        // Only the tinted surface moves. Neither text nor hit targets change shape.
        static void MoveStudyHighlight(object sender,System.Windows.Input.MouseEventArgs args)
        {
            var button=(Button)sender;
            if(!WorkspaceMotion || button.Template==null || VisualTreeHelper.GetChildrenCount(button)==0)return;
            var surface=button.Template.FindName("Highlight",button) as Border;
            if(surface==null)return;
            bool on=button.IsMouseOver;
            double level=surface.Opacity;
            if(level<=0 || level>=1)level=on?0:1;
            var scale=surface.RenderTransform as ScaleTransform;
            double width=scale!=null && scale.ScaleX<1?scale.ScaleX:on?.26:1;
            surface.RenderTransform=scale=new ScaleTransform();
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,Transition(width,on?1:.26,on?162:136));
            surface.BeginAnimation(OpacityProperty,Transition(level,on?1:0,on?112:130));
        }

        void ApplyRhineStudy()
        {
            if(view==null || RhineActive==(studyInstrument!=null))return;
            var page=Part<Grid>("StudySession");
            var hero=Part<StackPanel>("StudyFlashHeader");
            var host=(Grid)hero.Parent;
            var tools=Part<StackPanel>("StudyTools");
            var bookmarkButton=Part<Button>("StudyCardStarBtn");
            if(!RhineActive){
                ReleaseStudyOptics();
                host.Children.Remove(studyScope);
                page.Children.Remove(studyInstrument);
                tools.Children.Remove(bookmarkButton);
                host.Children.Add(bookmarkButton);
                for(int i=undoStudyTheme.Count-1;i>=0;i--)undoStudyTheme[i]();
                undoStudyTheme=null;
                studyInstrument=null;
                studyScope=null;
                UpdateAutoSpeakIcon();
                UpdateAutoAiButton();
                return;
            }

            using(var stream=typeof(LensWindow).Assembly.GetManifestResourceStream("Pisces.RhineStudy.xaml"))
                studyInstrument=(Grid)XamlReader.Load(stream);
            undoStudyTheme=new List<Action>();
            studyScope=(Canvas)studyInstrument.FindName("Scope");
            studyInstrument.Children.Remove(studyScope);
            studyScope.Visibility=Visibility.Collapsed;
            studyScope.Opacity=0;
            host.Children.Insert(0,studyScope);
            page.Children.Insert(0,studyInstrument);
            host.Children.Remove(bookmarkButton);
            tools.Children.Add(bookmarkButton);
            StudyOverride(bookmarkButton,MarginProperty,new Thickness());
            StudyOverride(hero,MarginProperty,new Thickness(9,0,9,0));
            StudyOverride(page,MaxWidthProperty,Double.PositiveInfinity);
            var surface=(ContentControl)((Grid)Part<ScrollViewer>("StudyCardScroll").Parent).Parent;
            StudyOverride(surface,Control.TemplateProperty,studyInstrument.Resources["FlatSurface"]);
            StudyOverride(surface,Control.ForegroundProperty,NightInk);
            StudyOverride(surface,MarginProperty,new Thickness(4,2,4,6));
            var header=(Grid)tools.Parent;
            StudyOverride(header,MarginProperty,new Thickness(19,8,19,8));
            var back=Part<Button>("ExitStudySession");
            var arrow=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
            arrow.Children.Add(new Path{
                Data=Geometry.Parse("M6,1 L1,6 6,11 M1,6 H15"),Width=16,Height=12,Stroke=NightInk,
                StrokeThickness=1.3,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,
                StrokeLineJoin=PenLineJoin.Round,Margin=new Thickness(0,0,7,0),VerticalAlignment=VerticalAlignment.Center});
            arrow.Children.Add(new TextBlock{Text="返回",VerticalAlignment=VerticalAlignment.Center});
            StudyOverride(back,ContentControl.ContentProperty,arrow);
            StudyOverride(back,Control.PaddingProperty,new Thickness(6,0,6,0));
            StudyOverride(back,FrameworkElement.HeightProperty,34.0);
            StudyOverride(Part<Button>("StudyAutoAiBtn"),FrameworkElement.WidthProperty,72.0);
            StudyOverride(Part<Button>("StudySpeakBtn"),Control.PaddingProperty,new Thickness());
            var ipaLine=(StackPanel)Part<TextBlock>("StudyHeroIpa").Parent;
            StudyOverride(ipaLine,MarginProperty,new Thickness(34,0,0,0));

            var pill=Part<Border>("StudyProgressPill");
            StudyOverride(pill,Border.BackgroundProperty,Brushes.Transparent);
            StudyOverride(pill,Border.PaddingProperty,new Thickness(0));
            var track=Part<Grid>("StudyProgressTrack");
            var labels=(StackPanel)pill.Child;
            var caption=Part<TextBlock>("StudyTrainingName");
            var index=new StackPanel{HorizontalAlignment=HorizontalAlignment.Center};
            pill.Child=null;
            labels.Children.Remove(track);
            index.Children.Add(labels);
            index.Children.Add(track);
            pill.Child=index;
            undoStudyTheme.Add(delegate{
                pill.Child=null;
                index.Children.Clear();
                labels.Children.Insert(1,track);
                pill.Child=labels;
            });
            StudyOverride(caption,VerticalAlignmentProperty,VerticalAlignment.Center);
            StudyOverride(caption,WidthProperty,double.NaN);
            StudyOverride(caption,TextBlock.FontSizeProperty,12.5);
            StudyOverride(labels,HorizontalAlignmentProperty,HorizontalAlignment.Center);
            StudyOverride(track,WidthProperty,78.0);
            StudyOverride(track,MarginProperty,new Thickness(0,4,0,0));
            StudyOverride(track,OpacityMaskProperty,studyInstrument.Resources["ProgressScale"]);
            StudyOverride((Border)track.Children[0],Border.BackgroundProperty,NightEdge);
            StudyOverride(Part<Border>("StudySessionBar"),Border.BackgroundProperty,NightOrange);
            StudyOverride(Part<TextBlock>("StudyProgressText"),TextBlock.FontSizeProperty,14.0);
            StudyOverride(Part<TextBlock>("StudyProgressText"),TextBlock.ForegroundProperty,NightInk);
            StudyOverride(Part<TextBlock>("StudyTrainingName"),TextBlock.ForegroundProperty,NightOrange);

            foreach(string name in new[]{"StudyContextLabel","StudyContextZh","StudyHeroIpa","StudySpellIpa",
                    "StudyMorphTitle","StudyMorphStatus","StudyExampleStatus","StudyQuizTitle"})
                StudyOverride(Part<TextBlock>(name),TextBlock.ForegroundProperty,NightMuted);
            foreach(string name in new[]{"StudyHeroWord","StudySpellPrompt","StudySpellFeedback","StudyContextText"})
                StudyOverride(Part<TextBlock>(name),TextBlock.ForegroundProperty,NightInk);
            foreach(string name in new[]{"StudyContextText","StudyContextZh","StudyExampleStatus"})
                StudyOverride(Part<TextBlock>(name),TextBlock.TextAlignmentProperty,TextAlignment.Center);
            StudyOverride(Part<TextBlock>("StudyHeroWord"),TextBlock.FontWeightProperty,FontWeights.Bold);
            StudyOverride(Part<TextBlock>("StudyHeroWord"),TextBlock.FontFamilyProperty,new FontFamily("Segoe UI, Arial"));
            var footer=Part<Grid>("StudyCardFooter");
            var marks=(Grid)studyInstrument.FindName("FootMarks");
            studyInstrument.Children.Remove(marks);
            marks.IsHitTestVisible=false;
            footer.Children.Insert(0,marks);
            undoStudyTheme.Add(delegate{footer.Children.Remove(marks);});
            StudyOverride(footer,MaxWidthProperty,double.PositiveInfinity);
            StudyOverride(Part<System.Windows.Controls.Primitives.UniformGrid>("StudyRateRow"),MaxWidthProperty,656.0);
            AlignStudyAudio();
            foreach(string name in new[]{"StudyContextBox","StudyMorphBox"}){
                var frame=Part<Border>(name);
                StudyOverride(frame,Border.BackgroundProperty,name=="StudyContextBox"?(Brush)Brushes.Transparent:NightPanel);
                StudyOverride(frame,Border.CornerRadiusProperty,new CornerRadius(0));
            }
            StudyOverride(Part<Border>("StudyContextFrame"),MarginProperty,new Thickness(0,9,0,0));
            StudyOverride(Part<Border>("StudyMorphFrame"),MarginProperty,new Thickness(0,8,0,0));
            StudyOverride(Part<Border>("StudyMorphBox"),Border.PaddingProperty,new Thickness(16,6,14,7));
            var box=Part<TextBox>("StudySpellInput");
            StudyOverride(box,Control.TemplateProperty,studyInstrument.Resources["NightInput"]);
            StudyOverride(box,Control.ForegroundProperty,NightInk);
            StudyOverride(box,TextBox.CaretBrushProperty,NightOrange);
            StudyOverride(box,TextBox.SelectionBrushProperty,NightOrange);

            foreach(string name in new[]{"ExitStudySession","StudyUndoBtn","StudyAutoSpeakBtn","StudyAutoAiBtn",
                    "StudySpeakBtn","StudySpellSpeakBtn","StudyCardStarBtn","StudyGenDict","StudyGenExample",
                    "StudySpeakContextBtn","StudyMorphAiBtn","StudyAtlasBtn","StudySpellHintBtn","StudySpellCheckBtn",
                    "StudyRevealBtn","PracticeNext","StudyRateAgain","StudyRateHard","StudyRateGood","StudyRateEasy"}){
                var btn=Part<Button>(name);
                NightButton(btn,true);
                bool solid=name=="StudyRevealBtn" || name=="PracticeNext" || name=="StudySpellCheckBtn" || name=="StudyRateGood";
                bool framed=name.StartsWith("StudyRate",StringComparison.Ordinal) || name=="StudySpellHintBtn";
                bool accent=name=="StudyGenDict" || name=="StudyGenExample" || name=="StudyAtlasBtn" || name=="StudyMorphAiBtn";
                var color=solid?NightBlack:accent?NightOrange:name=="StudyRateAgain"?NightCoral:name=="StudyRateEasy"?NightGreen:NightInk;
                StudyOverride(btn,Control.ForegroundProperty,color);
                StudyOverride(btn,Control.BackgroundProperty,solid?NightInk:framed?NightPanel:Brushes.Transparent);
                StudyOverride(btn,Control.BorderBrushProperty,framed&&!solid?NightEdge:Brushes.Transparent);
            }
            var starMap=(Path)((StackPanel)Part<Button>("StudyAtlasBtn").Content).Children[0];
            StudyOverride(starMap,Shape.StrokeProperty,NightOrange);
            var reveal=(StackPanel)Part<Button>("StudyRevealBtn").Content;
            var cap=(Border)reveal.Children[1];
            StudyOverride(cap,Border.CornerRadiusProperty,new CornerRadius());
            StudyOverride(cap,Border.BorderThicknessProperty,new Thickness(1));
            StudyOverride(cap,Border.BorderBrushProperty,NightEdge);
            StudyOverride(cap,MarginProperty,new Thickness(28,0,0,0));
            foreach(string suffix in new[]{"Again","Hard","Good","Easy"}){
                var stack=(StackPanel)Part<Button>("StudyRate"+suffix).Content;
                var key=(Border)((StackPanel)stack.Children[0]).Children[1];
                StudyOverride(key,Border.CornerRadiusProperty,new CornerRadius());
                StudyOverride(key,Border.BackgroundProperty,suffix=="Good"?RhineArt.Ink("#21000000"):RhineArt.Ink("#20FFFFFF"));
            }
            InstallStudyOptics();
            UpdateAutoSpeakIcon();
            UpdateAutoAiButton();
        }

        void AlignStudyAudio()
        {
            // The text remains exactly centred. Anchor the speaker to the outside
            // edge of the measured line, even when a translation or AI icon arrives.
            var tools=Part<StackPanel>("StudyContextTools");
            var text=Part<TextBlock>("StudyContextText");
            var speaker=Part<Button>("StudySpeakContextBtn");
            tools.Children.Remove(speaker);
            tools.Children.Insert(0,speaker);
            StudyOverride(text,HorizontalAlignmentProperty,HorizontalAlignment.Center);
            StudyOverride(tools,Grid.ColumnProperty,0);
            StudyOverride(tools,Grid.ColumnSpanProperty,2);
            StudyOverride(tools,HorizontalAlignmentProperty,HorizontalAlignment.Center);
            StudyOverride(tools,VerticalAlignmentProperty,VerticalAlignment.Center);
            StudyOverride(tools,MarginProperty,new Thickness());
            var align=new TranslateTransform();
            StudyOverride(tools,RenderTransformProperty,align);
            SizeChangedEventHandler move=delegate(object sender,SizeChangedEventArgs change){
                align.X=text.ActualWidth>0?(text.ActualWidth+tools.ActualWidth)/2+5:0;
            };
            tools.SizeChanged+=move;
            text.SizeChanged+=move;
            undoStudyTheme.Add(delegate{
                tools.SizeChanged-=move;
                text.SizeChanged-=move;
                tools.BeginAnimation(OpacityProperty,null);
                tools.Children.Remove(speaker);
                tools.Children.Add(speaker);
            });
        }

        // Only a replacement sentence cues the tools. Resizing a window or
        // revealing the translation must not flash an unchanged speaker.
        void SignalStudyAudio()
        {
            if(!WorkspaceMotion)return;
            var tools=Part<StackPanel>("StudyContextTools");
            tools.BeginAnimation(OpacityProperty,Transition(.04,1,194));
        }

        void FitRhineCard(bool shortView,double width)
        {
            var scope=studyScope;
            bool small=width<510;
            var ai=Part<Button>("StudyAutoAiBtn");
            ai.Padding=small?new Thickness(2,1,2,1):new Thickness(7,4,7,4);
            ai.Width=small?53:72;
            ((Grid)Part<StackPanel>("StudyTools").Parent).Margin=shortView?new Thickness(13,4,13,4):new Thickness(19,8,19,8);
            Part<Border>("StudyProgressPill").Margin=new Thickness(0,8,0,0);
            Part<Grid>("StudyProgressTrack").Width=width<425?56:78;
            var line=(StackPanel)Part<TextBlock>("StudyHeroIpa").Parent;
            line.Margin=String.IsNullOrWhiteSpace(Part<TextBlock>("StudyHeroIpa").Text)?new Thickness():new Thickness(34,0,0,0);
            Part<TextBlock>("StudyTrainingName").Visibility=small || String.IsNullOrWhiteSpace(Part<TextBlock>("StudyTrainingName").Text)
                ?Visibility.Collapsed:Visibility.Visible;
            Part<Grid>("StudyProgressTrack").Visibility=Visibility.Visible;
            Part<Grid>("StudyCardFooter").Margin=shortView?new Thickness(12,4,12,6):new Thickness(18,6,18,18);
            ((Grid)studyInstrument.FindName("FootMarks")).Visibility=
                width>=500 && studyMode==StudyModeKind.Flashcard?Visibility.Visible:Visibility.Collapsed;
            var ctx=Part<Border>("StudyContextBox");
            ctx.MinHeight=shortView?33:42;
            bool tight=shortView && ActualHeight<410;
            ctx.Padding=tight?new Thickness(2,1,2,2):small?new Thickness(2,3,2,4):new Thickness(8,6,8,6);
            Part<Border>("StudyContextFrame").Margin=new Thickness(0,tight?3:9,0,0);
            Part<Border>("StudyMorphFrame").Margin=new Thickness(0,tight?2:8,0,0);
            Part<Border>("StudyMorphBox").Padding=tight?new Thickness(10,1,8,1):new Thickness(16,6,14,7);
            var sentence=Part<TextBlock>("StudyContextText");
            var gen=Part<Button>("StudyGenExample");
            Grid.SetRow(sentence,0);
            // Reserve both action icons before reveal so the same sentence keeps
            // its original line breaks as the refresh action fades in.
            Grid.SetColumnSpan(sentence,2);
            double gutter=ExtraPractice?31:60;
            sentence.Margin=new Thickness(gutter,0,gutter,0);
            gen.ContentTemplate=(DataTemplate)studyInstrument.Resources["Refresh"];
            Part<TextBlock>("StudyContextLabel").Visibility=Visibility.Collapsed;
            if(!studyRevealed)
                scope.Visibility=shortView || studyMode!=StudyModeKind.Flashcard?Visibility.Collapsed:Visibility.Visible;
        }

        void FitRhineScope(double width,double height,double wordHeight,double exampleHeight,ref double start,ref double gap)
        {
            studyAxisShift=0;
            if(studyScope.Visibility!=Visibility.Visible)return;
            // Reserve a clear upper arc and cap the orbit below the word. Multi-line
            // examples may use the entire viewport; never shrink text to fit ornament.
            double free=height-exampleHeight;
            double center=Math.Floor(free*.52);
            // Tip of the scale lies 135 units from the centre of the 128-unit dial.
            double radius=Math.Min(172,Math.Min(width*.30,Math.Min(center-11,free-center-21)*(128.0/135)));
            if(radius<82 || wordHeight>radius*1.04){
                studyScope.Visibility=Visibility.Collapsed;
                return;
            }
            double size=radius/128;
            var plate=(Grid)studyInstrument.FindName("ScopePlate");
            var scale=(ScaleTransform)plate.RenderTransform;
            if(scale.IsFrozen)plate.RenderTransform=scale=scale.Clone();
            scale.ScaleX=scale.ScaleY=size;
            bool wide=Part<TextBlock>("StudyHeroWord").DesiredSize.Width>radius*1.78;
            plate.OpacityMask=wide?(Brush)studyInstrument.Resources[radius<120?"TightWordMask":"LongWordMask"]:null;
            // The axis runs through the word itself. IPA is a separate baseline.
            double wordCenter=Part<TextBlock>("StudyHeroWord").DesiredSize.Height*.52;
            studyAxisShift=wordCenter-wordHeight/2;
            start=Math.Round(center-wordCenter);
            gap=exampleHeight>0?Math.Max(10,Math.Round(135*size+3-(wordHeight-wordCenter))):0;
        }

        void TurnStudyScope(string name,double angle,int duration)
        {
            var plate=(Canvas)studyInstrument.FindName(name);
            var rotation=new RotateTransform(WorkspaceMotion?angle:0);
            plate.RenderTransform=rotation;
            if(WorkspaceMotion){
                var turn=Transition(angle,0,duration);
                turn.FillBehavior=FillBehavior.HoldEnd;
                rotation.BeginAnimation(RotateTransform.AngleProperty,turn);
            }
        }

        // Finite double pulses, confined to contacts and instrument markings.
        // Each card replaces any unfinished pulse without timers or callbacks.
        void StudyPulse(string name,int delay,double low,double peak=1)
        {
            var element=(UIElement)studyInstrument.FindName(name);
            if(!WorkspaceMotion){
                element.BeginAnimation(OpacityProperty,null);
                return;
            }
            double end=(double)element.GetAnimationBaseValue(OpacityProperty);
            RhineScope.Exposure(element,0,low,Math.Max(1,delay),low,delay+33,peak,
                delay+73,low,delay+114,peak,delay+298,end);
        }

        void LightStudyField(bool backwards)
        {
            StudyPulse("LumenLeft",backwards?113:18,.12,.85);
            StudyPulse("LumenRight",backwards?18:113,.1,.83);
            StudyPulse("Corners",0,.48);
            StudyPulse("StatusSlashes",247,.27);
        }

        // BeginAnimation can expose the base value before the first clock
        // tick. Use the current pose as the base, even during rapid reversals.
        static void StudyExposure(UIElement layer,double target,int duration)
        {
            double from=layer.Opacity;
            layer.BeginAnimation(OpacityProperty,null);
            if(!WorkspaceMotion || Math.Abs(from-target)<.001){layer.Opacity=target;return;}
            layer.Opacity=from;
            var motion=Transition(from,target,duration);
            motion.FillBehavior=FillBehavior.HoldEnd;
            layer.BeginAnimation(OpacityProperty,motion);
        }

        void ShowStudyScope(bool backwards)
        {
            if(studyInstrument==null)return;
            var fibers=(Image)studyInstrument.FindName("Fibres");
            if(fibers.Source==null)fibers.Source=RhineArt.Picture("Study");
            ((TextBlock)studyInstrument.FindName("Phase")).Text="RECALL";
            var veil=(Border)studyInstrument.FindName("Veil");
            double target=studyMode==StudyModeKind.Flashcard?0:.55;
            StudyExposure(veil,target,390);
            StudyExposure(studyScope,1,212);
            StudyExposure((Grid)studyInstrument.FindName("FootMarks"),1,175);
            LightStudyField(backwards);
            BeginStudyInstruments();
            if(studyMode!=StudyModeKind.Flashcard)return;
            // A counter-rotating scale settles between the two optical contacts.
            TurnStudyScope("Vernier",backwards?-27:27,415);
            StudyPulse("Vernier",38,.04,.66);
            StudyPulse("ContactA",78,.08);
            StudyPulse("ContactB",167,.08);
            StudyPulse("PulseA",143,0);
            StudyPulse("PulseB",232,0);
            StudyPulse("Sights",260,.03);
            TurnStudyScope("Outer",backwards?48:-48,545);
            TurnStudyScope("Inner",backwards?-9:12,510);
            var guides=(Canvas)studyInstrument.FindName("Guides");
            var scale=new ScaleTransform(WorkspaceMotion?1.46:1,1);
            guides.RenderTransform=scale;
            if(WorkspaceMotion){
                var motion=Transition(1.46,1,432);
                motion.FillBehavior=FillBehavior.HoldEnd;
                scale.BeginAnimation(ScaleTransform.ScaleXProperty,motion);
            }
        }

        int SettleStudyScope()
        {
            if(studyInstrument==null)return 0;
            var veil=(Border)studyInstrument.FindName("Veil");
            StudyExposure(veil,.64,280);
            StudyExposure(studyScope,0,128);
            StudyExposure((Grid)studyInstrument.FindName("FootMarks"),0,92);
            RefreshStudyFlow();
            // Let the optical marks clear before either line of text crosses them.
            return WorkspaceMotion && studyScope.IsVisible ? 58 : 0;
        }
    }
}
