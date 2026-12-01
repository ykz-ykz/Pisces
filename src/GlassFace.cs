using System;
using System.Windows;
using System.Windows.Media;

namespace Pisces
{
    internal sealed class GlassFace : FrameworkElement
    {
        readonly RectangleGeometry outline=new RectangleGeometry();
        readonly Pen edge;
        Brush material;

        public GlassFace(Brush fill,Pen edge=null)
        {
            material=fill;
            this.edge=edge;
            IsHitTestVisible=false;
        }

        public Brush Material
        {
            get { return material; }
            set { if(material!=value){material=value;InvalidateVisual();} }
        }

        protected override Size ArrangeOverride(Size size)
        {
            // The pen straddles its path. Keep its outside edge on the optical silhouette.
            double inset=edge==null ? 0 : Math.Min(edge.Thickness,Math.Min(size.Width,size.Height))*.5;
            var rect=new Rect(inset,inset,size.Width-2*inset,size.Height-2*inset);
            double radius=Math.Max(0,LiquidLens.Radius(size.Width,size.Height)-inset);
            if(outline.Rect!=rect)outline.Rect=rect;
            if(outline.RadiusX!=radius)outline.RadiusX=outline.RadiusY=radius;
            return size;
        }

        protected override void OnRender(DrawingContext drawing)
        {
            drawing.DrawGeometry(material,edge,outline);
        }
    }
}
