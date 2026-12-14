using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Softphone
{
    public sealed class RoundedWindowGrid : Grid
    {
        // The transparent window composites this clip with per-pixel coverage along the arc.
        public static readonly DependencyProperty CornerRadiusProperty =
            DependencyProperty.Register(nameof(CornerRadius), typeof(double), typeof(RoundedWindowGrid),
                new PropertyMetadata(16.0, (element, _) => ((RoundedWindowGrid)element).UpdateClip()));

        public double CornerRadius
        {
            get => (double)GetValue(CornerRadiusProperty);
            set => SetValue(CornerRadiusProperty, value);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            UpdateClip();
        }

        private void UpdateClip()
        {
            double radius = CornerRadius;
            if (radius == 0)
            {
                Clip = null;
                return;
            }

            var geometry = new RectangleGeometry(new Rect(RenderSize), radius, radius);
            geometry.Freeze();
            Clip = geometry;
        }
    }
}
