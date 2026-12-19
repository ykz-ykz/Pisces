using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        // Move from the live position even if the previous command is still in flight.
        // Use a gentle start: a long trip must not spend half its distance in the
        // first few busy frames while the incoming workspace is being arranged.
        static void SlideRail(UIElement element,double y,int duration,double centerCorrection=0)
        {
            var t=element.RenderTransform as TranslateTransform;
            if(t==null || t.IsFrozen){t=new TranslateTransform();element.RenderTransform=t;}
            double old=Canvas.GetTop(element);
            if(Math.Abs(old-y)<.1 && centerCorrection==0 && WorkspaceMotion)return;
            double from=old+t.Y+centerCorrection-y;
            Canvas.SetTop(element,y);
            var slide=duration>0 && Math.Abs(from)>.1 ?
                new DoubleAnimation(from,0,TimeSpan.FromMilliseconds(duration)){
                    EasingFunction=new SineEase{EasingMode=EasingMode.EaseInOut},FillBehavior=FillBehavior.Stop
                }:null;
            t.BeginAnimation(TranslateTransform.YProperty,slide);
        }

        static void RailInk(UIElement face,bool visible,int duration)
        {
            double from=face.Opacity,to=visible?1:0;
            face.Opacity=to;
            face.BeginAnimation(OpacityProperty,duration>0 && Math.Abs(from-to)>.001 ?
                new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(duration)){FillBehavior=FillBehavior.Stop} : null);
        }

        void MoveSectionPlate(int active,double left,double top,double width,double height,int duration,bool compact)
        {
            railPlate.Width=width;railPlate.Height=height;
            railPlate.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            Canvas.SetLeft(railPlate,left);
            SlideRail(railPlate,top,duration);
            for(int i=0;i<rhineTabs.Length;i++){
                var tab=rhineTabs[i];
                bool selected=i==active && !compact;
                RailInk(tab.Lettering,selected,duration==0?0:113);
                RailInk(tab.Row,!selected,duration==0?0:selected?90:210);
            }
        }
        void LayoutRhineRail(bool animate)
        {
            if(rhineRail==null || rhineTabs==null || StudyFocusLayout)return;
            double w=RhineRailWidth(rhineWidth),h=rhineRail.ActualHeight;
            if(h<130)return;
            int active=Math.Max(0,Array.IndexOf(navigationOrder,navCurrent));
            bool compact=w<100 || h<275;
            double tabWidth=compact?44:Math.Floor(Math.Min(w*.805,(h-178)*1.56));
            double tabHeight=compact?44:Math.Round(tabWidth*157/245);
            double start=compact?11:Math.Max(12,Math.Min(48,Math.Round(h*.046)));
            double row=compact?Math.Max(42,Math.Min(61,(h-15)/5)):Math.Min(Math.Min(76,w*.299),Math.Floor((h-start-tabHeight-12)/4));
            if(row<39){tabHeight=Math.Max(54,h-170-start);row=(h-start-tabHeight-6)/4;}
            double left=compact?9:Math.Round(w*.145),axis=Math.Floor(w*.848);
            var line=R<Rectangle>("RailAxis");
            double footY=start+tabHeight+row*4+Math.Min(44,h*.04);
            bool teaser=!compact && footY+88<h;
            Canvas.SetLeft(line,axis);line.Height=h;
            line.Visibility=R<Rectangle>("RailDots").Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            var foot=R<StackPanel>("RailFoot");var art=R<Grid>("RailSlides");
            foot.Visibility=art.Visibility=teaser?Visibility.Visible:Visibility.Collapsed;
            Canvas.SetTop(foot,footY);
            art.Width=w*1.05;art.Height=art.Width*270/327;Canvas.SetTop(art,Math.Max(footY+38,h-w*.79));
            var pin=R<Border>("RailMarker");
            var dash=R<Border>("RailDash");
            Canvas.SetLeft(pin,axis-9);
            pin.Visibility=dash.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
            var old=railCurrent;
            int previous=Array.IndexOf(navigationOrder,old);
            bool changing=animate && previous>=0 && old!=navCurrent && WorkspaceMotion;
            int duration=changing && !compact?218+32*Math.Abs(active-previous):0;
            if(old!=navCurrent || !animate)
                MoveSectionPlate(active,left,start+active*row,tabWidth,tabHeight,duration,compact);
            double y=start;
            for(int i=0;i<rhineTabs.Length;i++){
                var t=rhineTabs[i];bool selected=i==active;
                double height=selected?tabHeight:row;
                var b=t.Button;
                Canvas.SetLeft(b,left);
                double centerCorrection=(b.Height-height)*.5;
                b.Width=tabWidth;b.Height=height;
                SlideRail(b,y,duration,centerCorrection);
                if(selected){
                    SlideRail(pin,y-Math.Min(start-1,Math.Min(29,w*.1)),duration);
                    SlideRail(dash,y+height*.24,duration);
                    if(duration>0)DriftSlides(active-previous);
                }
                t.Row.Background=compact && selected?Brushes.Black:Brushes.Transparent;
                t.Glyph.Stroke=compact && selected?Brushes.White:Brushes.Black;
                t.Glyph.HorizontalAlignment=compact?HorizontalAlignment.Center:HorizontalAlignment.Left;
                t.Glyph.Margin=compact?new Thickness():new Thickness(4,0,0,0);
                t.Label.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
                t.Label.FontSize=w>240?18:14;
                t.Label.Margin=new Thickness(w>240?37:31,0,0,0);
                // Leave breathing room after the five-character translation label.
                t.En.Visibility=w<280 || tabWidth<216 || (i==0 && axis-left<211)?Visibility.Collapsed:Visibility.Visible;
                t.En.Margin=new Thickness(0,1,Math.Ceiling(tabWidth+left-axis+12),0);
                if(t.Count!=null){
                    t.Count.Opacity=compact?0:1;
                    t.Count.Margin=new Thickness(w>240?84:63,0,0,0);
                }
                t.Stop.Visibility=compact || selected?Visibility.Collapsed:Visibility.Visible;
                Canvas.SetLeft(t.Stop,axis-2);SlideRail(t.Stop,y+height/2-2,duration);
                y+=height;
            }
            railCurrent=navCurrent;
            RefreshRailFlow();
        }
        // One bounded scan for each switch. The idle filaments use their own clock.
        void RhineScan(int direction)
        {
            if(boot!=null){
                if(bootPreview && navCurrent!="Config")CloseBoot();
                else if(BootCoveringDesk)return;
            }
            if(!WorkspaceMotion || rhineEffects==null || !IsVisible || WindowState==WindowState.Minimized || StudyFocusLayout)return;
            AnimateRhineDetails(direction);
            var beam=R<Grid>("RailBeam");
            beam.Width=Math.Max(0,view.ActualWidth-RhineRailWidth(ActualWidth));
            Canvas.SetLeft(beam,RhineRailWidth(ActualWidth));
            var offset=new TranslateTransform();beam.RenderTransform=offset;
            double span=Math.Min(380,view.ActualHeight*.52);
            double lo=rhineHead.ActualHeight-21,hi=lo+span;
            offset.BeginAnimation(TranslateTransform.YProperty,Transition(direction>=0?lo:hi,direction>=0?hi:lo,440));
            var alpha=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
            alpha.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.Zero));
            alpha.KeyFrames.Add(new LinearDoubleKeyFrame(.56,TimeSpan.FromMilliseconds(70)));
            alpha.KeyFrames.Add(new LinearDoubleKeyFrame(0,TimeSpan.FromMilliseconds(425)));
            beam.BeginAnimation(OpacityProperty,alpha);
        }
    }
}
