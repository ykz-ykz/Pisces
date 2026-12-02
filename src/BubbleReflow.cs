using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Pisces
{
    internal sealed partial class TranslationBubble
    {
        bool CanAnimateContent
        {
            get { return motion && IsLoaded && IsVisible && !closing && SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast; }
        }

        static DoubleAnimation ContentTween(double from,double to,int ms,EasingMode ease)
        {
            return new DoubleAnimation(from,to,TimeSpan.FromMilliseconds(ms)){
                EasingFunction=new QuadraticEase{EasingMode=ease},FillBehavior=FillBehavior.Stop};
        }
        void RevealContent(UIElement content)
        {
            if(CanAnimateContent)
                content.BeginAnimation(OpacityProperty,ContentTween(.4,1,145,EasingMode.EaseOut));
        }

        // Compare positions in the parent's own layout coordinates. Scrolling, dragging the
        // window and animating the outer glass therefore don't register as text reflows.
        struct RowMotion
        {
            internal const int Duration=190;
            sealed class Placement
            {
                internal Vector Target;
                internal TranslateTransform Slide;
            }
            static readonly ConditionalWeakTable<FrameworkElement,Placement> positions=new ConditionalWeakTable<FrameworkElement,Placement>();
            Vector delta;
            TranslateTransform shared;

            static void VisibilityChanged(object sender,DependencyPropertyChangedEventArgs args)
            {
                if((bool)args.NewValue)return;
                var element=(FrameworkElement)sender;
                Placement old;
                if(positions.TryGetValue(element,out old) && old.Slide!=null && element.RenderTransform==old.Slide)
                    element.ClearValue(RenderTransformProperty);
                positions.Remove(element);
                element.IsVisibleChanged-=VisibilityChanged;
            }

            internal void Follow(FrameworkElement element,bool animate)
            {
                if(!element.IsVisible)return;
                var target=VisualTreeHelper.GetOffset(element);
                Placement old;
                if(!positions.TryGetValue(element,out old))
                {
                    positions.Add(element,new Placement{Target=target});
                    element.IsVisibleChanged+=VisibilityChanged;
                    return;
                }
                var change=old.Target-target;
                old.Target=target;
                if(!animate)
                {
                    if(old.Slide!=null && element.RenderTransform==old.Slide)element.ClearValue(RenderTransformProperty);
                    old.Slide=null;
                    return;
                }
                if(change.LengthSquared<.0625)return;
                if(old.Slide!=null && element.RenderTransform==old.Slide)
                    change+=new Vector(old.Slide.X,old.Slide.Y);
                else if(element.ReadLocalValue(RenderTransformProperty)!=DependencyProperty.UnsetValue)return;

                // Siblings displaced by the same row use a single compositor transform.
                if(shared==null || (change-delta).LengthSquared>.0001)
                {
                    delta=change;
                    shared=new TranslateTransform();
                    Move(shared,TranslateTransform.XProperty,change.X);
                    Move(shared,TranslateTransform.YProperty,change.Y);
                }
                element.RenderTransform=old.Slide=shared;
            }

            static void Move(TranslateTransform slide,DependencyProperty axis,double from)
            {
                if(Math.Abs(from)<.01)return;
                slide.SetValue(axis,from);
                var animation=ContentTween(from,0,Duration,EasingMode.EaseOut);
                animation.FillBehavior=FillBehavior.HoldEnd;
                animation.Completed+=delegate {
                    slide.SetValue(axis,0d);
                    slide.BeginAnimation(axis,null);
                };
                slide.BeginAnimation(axis,animation);
            }
        }

        sealed class ReflowGrid : Grid
        {
            readonly TranslationBubble owner;
            readonly int firstRow;
            internal ReflowGrid(TranslationBubble owner,int firstRow=0){this.owner=owner;this.firstRow=firstRow;}

            protected override Size ArrangeOverride(Size size)
            {
                var result=base.ArrangeOverride(size);
                var shifts=new RowMotion();
                bool animate=owner.CanAnimateContent;
                foreach(FrameworkElement child in InternalChildren)
                    if(GetRow(child)>=firstRow)shifts.Follow(child,animate);
                return result;
            }
        }
    }
}
