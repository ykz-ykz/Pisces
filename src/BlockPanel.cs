using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Pisces
{
    // Preserve the screenshot's coordinate system, making room for longer translated labels.
    internal sealed class BlockPanel : Panel
    {
        readonly ImageBlock[] blocks;
        readonly double aspect;
        readonly List<Rect> positions = new List<Rect>();
        public BlockPanel(ImageBlock[] blocks, double aspect)
        {
            this.blocks = blocks;
            this.aspect = aspect;
            foreach (var block in blocks)
                Children.Add(new TextBlock { Text = block.text, TextWrapping = TextWrapping.Wrap, FontSize = 15, LineHeight = 22 });
        }
        protected override Size MeasureOverride(Size available)
        {
            double width = Double.IsInfinity(available.Width) ? 430 : Math.Max(1, available.Width);
            positions.Clear();
            double bottom = 0;
            for (int i = 0; i < blocks.Length; i++)
            {
                int[] box = blocks[i].box;
                double x = width * box[1] / 1000;
                double y = width * aspect * box[0] / 1000;
                double w = Math.Max(1, Math.Min(width - x, Math.Max(32, width * (box[3] - box[1]) / 1000)));
                Children[i].Measure(new Size(w, Double.PositiveInfinity));
                var rect = new Rect(x, y, w, Children[i].DesiredSize.Height);
                // Moving down can hit another rectangle; visit earlier blocks in vertical order.
                foreach (Rect previous in positions.Where(p => p.Left < rect.Right && rect.Left < p.Right).OrderBy(p => p.Top))
                    if (rect.Top < previous.Bottom + 2 && rect.Bottom > previous.Top) rect.Y = previous.Bottom + 2;
                positions.Add(rect);
                bottom = Math.Max(bottom, rect.Bottom);
            }
            return new Size(width, bottom);
        }
        protected override Size ArrangeOverride(Size final)
        {
            for (int i = 0; i < positions.Count; i++) Children[i].Arrange(positions[i]);
            return final;
        }
    }
}
