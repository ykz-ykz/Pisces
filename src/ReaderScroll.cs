using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Pisces
{
    // WPF handles direct touch, keyboard and thumb dragging. Only wheel travel is interpolated.
    internal sealed class ReaderScroll
    {
        readonly ScrollViewer viewer;
        double target,position;
        long previous;
        bool running;

        internal ReaderScroll(ScrollViewer viewer)
        {
            this.viewer=viewer;
            viewer.PreviewMouseWheel+=Wheel;
            viewer.PreviewMouseDown+=delegate {Stop();};
            viewer.PreviewTouchDown+=delegate {Stop();};
            viewer.PreviewKeyDown+=delegate {Stop();};
            viewer.IsVisibleChanged+=delegate {if(!viewer.IsVisible)Stop();};
            viewer.Unloaded+=delegate {Stop();};
            viewer.ScrollChanged+=delegate(object sender,ScrollChangedEventArgs e) {
                if(!running || e.OriginalSource!=viewer || (e.ViewportHeightChange==0 && e.ExtentHeightChange==0))return;
                // Realizing another item can revise a virtualized menu's extent mid-gesture.
                position=Math.Min(position,viewer.ScrollableHeight);
                target=Math.Min(target,viewer.ScrollableHeight);
                if(viewer.ScrollableHeight==0)Stop();
            };
        }
        void Wheel(object sender,MouseWheelEventArgs e)
        {
            DependencyObject current=e.OriginalSource as DependencyObject;
            while(current!=null && !(current is Visual))current=LogicalTreeHelper.GetParent(current);
            var source=current as Visual;
            // WPF tunnels popup input through its logical owner, even across HWNDs.
            if(source!=null && PresentationSource.FromVisual(source)!=PresentationSource.FromVisual(viewer))return;
            for(Visual node=source;node!=null && node!=viewer;node=VisualTreeHelper.GetParent(node) as Visual)
            {
                var picker=node as ComboBox;
                if(picker!=null && picker.IsDropDownOpen)return;
                var inner=node as ScrollViewer;
                if(inner!=null && inner.ScrollableHeight>0)return;
            }
            ScrollWheel(e);
        }
        internal void ScrollWheel(MouseWheelEventArgs e)
        {
            if(e.Handled || Keyboard.Modifiers!=ModifierKeys.None)return;
            int lines=SystemParameters.WheelScrollLines;
            if(viewer.ScrollableHeight<=0 || lines==0)return;
            double step=lines<0 ? viewer.ViewportHeight : 16.0*lines;
            if(!running)position=target=viewer.VerticalOffset;
            target=Math.Max(0,Math.Min(viewer.ScrollableHeight,target-step*e.Delta/120.0));
            e.Handled=true;
            if(!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast){Stop();viewer.ScrollToVerticalOffset(target);return;}
            if(running || Math.Abs(position-target)<.1)return;
            previous=Stopwatch.GetTimestamp();running=true;CompositionTarget.Rendering+=Frame;
        }
        void Frame(object sender,EventArgs e)
        {
            long now=Stopwatch.GetTimestamp();
            double seconds=(now-previous)/(double)Stopwatch.Frequency;previous=now;
            position+=(target-position)*(1-Math.Exp(-seconds*24));
            if(Math.Abs(target-position)<.45){position=target;Stop();}
            viewer.ScrollToVerticalOffset(position);
        }
        void Stop()
        {
            if(!running)return;
            running=false;CompositionTarget.Rendering-=Frame;
        }
        internal void ToTop()
        {
            Stop();viewer.ScrollToTop();
        }
        // Glide to the end with the same easing as wheel scrolling, e.g. after a new answer arrives.
        internal void ToEnd()
        {
            ToOffset(viewer.ScrollableHeight);
        }
        internal void ToOffset(double offset)
        {
            double end=Math.Max(0,Math.Min(offset,viewer.ScrollableHeight));
            if(!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast || !viewer.IsVisible){Stop();viewer.ScrollToVerticalOffset(end);return;}
            if(!running)position=viewer.VerticalOffset;
            target=end;
            if(running || Math.Abs(position-target)<.1)return;
            previous=Stopwatch.GetTimestamp();running=true;CompositionTarget.Rendering+=Frame;
        }
    }
}
