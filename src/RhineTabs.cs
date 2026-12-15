using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class LensWindow
    {
        RhineTabStrip[] rhineStrips;

        void WireRhineTabs()
        {
            string[] first={"TabModels","TrendRequests","RankRequests","FilterAll","TabWordbookCatalog","CatAll","ShowOriginal"};
            string[] practice={"PracticeMode","PracticeGroup","PracticeQuiz","PracticeSpell","PracticeCue"};
            rhineStrips=first.Select(name=>new RhineTabStrip(this,(Panel)Part<RadioButton>(name).Parent))
                .Concat(practice.Select(name=>new RhineTabStrip(this,Part<ListBox>(name)))).ToArray();
            StateChanged+=delegate{if(WindowState==WindowState.Minimized)ResetRhineTabs();};
        }

        void ResetRhineTabs()
        {
            if(rhineStrips!=null)foreach(var strip in rhineStrips)strip.Stop();
            if(about!=null)about.StopPageMotion();
        }

        // Move a single rectangle in strip coordinates. The inverted ink in every
        // tab samples the same edge, including tabs between the source and target.
        internal sealed class RhineTabStrip
        {
            readonly Window owner;
            readonly FrameworkElement strip;
            readonly ContentControl[] tabs;
            readonly List<Border> faces=new List<Border>();
            readonly Dictionary<double,RectangleGeometry> rows=new Dictionary<double,RectangleGeometry>();
            ContentControl selected;

            internal RhineTabStrip(Window window,Panel panel)
                : this(window,panel,panel.Children.OfType<RadioButton>().ToArray())
            {
                foreach(RadioButton tab in tabs){
                    if(tab.IsChecked==true)selected=tab;
                    tab.Checked+=Select;
                }
            }
            internal RhineTabStrip(Window window,ListBox list)
                : this(window,list,list.Items.OfType<ListBoxItem>().ToArray())
            {
                foreach(ListBoxItem tab in tabs){
                    if(tab.IsSelected)selected=tab;
                    tab.Selected+=Select;
                }
            }
            RhineTabStrip(Window window,FrameworkElement panel,ContentControl[] choices)
            {
                owner=window;strip=panel;tabs=choices;
                strip.SizeChanged+=delegate{Stop();};
                strip.IsVisibleChanged+=delegate{if(!strip.IsVisible)Stop();};
            }

            Rect Bounds(ContentControl tab)
            {
                return new Rect(tab.TranslatePoint(new Point(),strip),tab.RenderSize);
            }
            static Rect Fold(Rect box,bool bottom)
            {
                return new Rect(box.X,bottom?box.Bottom:box.Y,box.Width,0);
            }
            void Select(object sender,RoutedEventArgs e)
            {
                var last=selected;
                selected=(ContentControl)sender;
                if(last!=null && last!=selected && strip.IsVisible)UiSound.SelectTab(owner,strip);
                if((owner is LensWindow && !((LensWindow)owner).RhineActive) || !WorkspaceMotion || !strip.IsVisible || owner.WindowState==WindowState.Minimized ||
                   last==null || last==selected || !last.IsVisible || last.ActualWidth<1 || selected.ActualWidth<1){
                    Stop();return;
                }
                Rect origin=Bounds(last),target=Bounds(selected);
                // Preserve the current geometry, even on a mid-flight reversal.
                var starts=rows.ToDictionary(p=>p.Key,p=>p.Value.Rect);
                if(starts.Count==0)starts.Add(origin.Y,origin);
                Stop();
                if(!starts.ContainsKey(target.Y))starts.Add(target.Y,Fold(target,target.Y<origin.Y));
                // Keep the first third readable even when two narrow tabs
                // are adjacent. Interruption still shortens the return trip.
                int duration=(int)Math.Min(263,159+Math.Abs(starts[target.Y].X-target.X)*.87);
                foreach(var entry in starts){
                    bool incoming=entry.Key==target.Y;
                    Rect start=entry.Value;
                    // A wrapped row closes in place. Never sweep diagonally over unrelated labels.
                    Rect end=incoming?target:Fold(start,entry.Key<target.Y);
                    // Before WPF's next animation tick the base value is visible.
                    // Match the current frame so even a same-dispatcher retarget is continuous.
                    var band=new RectangleGeometry(start);
                    rows.Add(entry.Key,band);
                    var motion=new RectAnimation(start,end,TimeSpan.FromMilliseconds(duration)){
                        EasingFunction=new SineEase{EasingMode=EasingMode.EaseOut}};
                    if(incoming)motion.Completed+=delegate{if(rows.ContainsValue(band))Stop();};
                    band.BeginAnimation(RectangleGeometry.RectProperty,motion);
                }
                foreach(var tab in tabs){
                    if(!tab.IsVisible || tab.Template==null)continue;
                    Rect bounds=Bounds(tab);
                    RectangleGeometry band;
                    if(!rows.TryGetValue(bounds.Y,out band))continue;
                    var face=tab.Template.FindName("TabInk",tab) as Border;
                    if(face==null)continue;
                    var clip=new GeometryGroup{Transform=new TranslateTransform(-bounds.X,-bounds.Y)};
                    clip.Children.Add(band);
                    face.Clip=clip;
                    face.Visibility=Visibility.Visible;
                    if(tab==selected && !(strip is ListBox))Reflect(face,target.X>=origin.X,duration);
                    faces.Add(face);
                }
            }

            static void Reflect(Border face,bool forward,int duration)
            {
                // A graphite reflection passes through the landing tab, under the lettering.
                var ink=RhineArt.Ink("#101311").Color;
                var glint=new LinearGradientBrush(ink,ink,16);
                glint.GradientStops.Add(new GradientStop(ink,.31));
                glint.GradientStops.Add(new GradientStop(RhineArt.Ink("#3B423B").Color,.49));
                glint.GradientStops.Add(new GradientStop(RhineArt.Ink("#242923").Color,.55));
                glint.GradientStops.Add(new GradientStop(ink,.72));
                double shift=forward?.76:-.76;
                var move=new TranslateTransform(shift,0);
                glint.RelativeTransform=move;
                face.Background=glint;
                move.BeginAnimation(TranslateTransform.XProperty,new DoubleAnimation(-shift,shift,
                    TimeSpan.FromMilliseconds(duration)){FillBehavior=FillBehavior.Stop});
            }

            internal void Stop()
            {
                foreach(var band in rows.Values)band.BeginAnimation(RectangleGeometry.RectProperty,null);
                rows.Clear();
                foreach(var face in faces){
                    face.ClearValue(ClipProperty);
                    face.ClearValue(Border.BackgroundProperty);
                    face.ClearValue(VisibilityProperty);
                }
                faces.Clear();
            }
        }
    }
}
