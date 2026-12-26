using System.Windows;
using System.Windows.Media;

namespace WordFlow.App.Views.Controls;

public sealed class ProgressRing : FrameworkElement
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(ProgressRing), new PropertyMetadata(0d, OnRatioChanged));

    private static readonly DependencyProperty DisplayProperty = DependencyProperty.Register(
        "Display", typeof(double), typeof(ProgressRing),
        new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    public ProgressRing() => Loaded += (_, _) => UpdateArc(0);

    private static void OnRatioChanged(DependencyObject d, DependencyPropertyChangedEventArgs args)
    {
        var ring = (ProgressRing)d;
        ring.UpdateArc((double)ring.GetValue(DisplayProperty));
    }

    private void UpdateArc(double previous)
    {
        double next = Math.Clamp(Ratio, 0, 1);
        SetValue(DisplayProperty, next);
        BeginAnimation(DisplayProperty, IsVisible && Motion.Enabled ? Motion.Ease(previous, next, 480) : null);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        const double thickness = 9;
        double radius = (Math.Min(ActualWidth, ActualHeight) - thickness) / 2;
        if (radius <= 0) return;
        dc.DrawEllipse(null, new Pen((Brush)FindResource("Brush.AccentSurface"), thickness), center, radius, radius);
        double fraction = (double)GetValue(DisplayProperty);
        if (fraction <= 0) return;
        var pen = new Pen((Brush)FindResource("Brush.Accent"), thickness)
        {
            StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round
        };
        if (fraction >= 1)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        double angle = fraction * Math.Tau;
        var end = new Point(center.X + radius * Math.Sin(angle), center.Y - radius * Math.Cos(angle));
        var arc = new StreamGeometry();
        using (var path = arc.Open())
        {
            path.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            path.ArcTo(end, new Size(radius, radius), 0, fraction > .5, SweepDirection.Clockwise, true, false);
        }
        dc.DrawGeometry(null, pen, arc);
    }
}
