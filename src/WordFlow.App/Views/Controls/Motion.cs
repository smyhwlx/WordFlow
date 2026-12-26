using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace WordFlow.App.Views.Controls;

public static class Motion
{
    // Only animate content containers. The layout and pointer targets stay fixed.
    public static readonly DependencyProperty CueProperty = DependencyProperty.RegisterAttached(
        "Cue", typeof(object), typeof(Motion), new PropertyMetadata(null, (d, _) => Enter((FrameworkElement)d)));

    public static object? GetCue(DependencyObject element) => element.GetValue(CueProperty);
    public static void SetCue(DependencyObject element, object? value) => element.SetValue(CueProperty, value);

    internal static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    public static void Enter(FrameworkElement content)
    {
        if (!content.IsVisible || !Enabled) return;
        var translate = new TranslateTransform();
        content.RenderTransform = translate;
        translate.BeginAnimation(TranslateTransform.YProperty, Ease(5, 0, 185));
        content.BeginAnimation(UIElement.OpacityProperty, Ease(0.54, 1, 150));
    }

    public static void Press(FrameworkElement? button)
    {
        if (button is not { IsVisible: true, IsEnabled: true } || !Enabled) return;
        var scale = new ScaleTransform();
        button.RenderTransformOrigin = new Point(.5, .5);
        button.RenderTransform = scale;
        var rebound = Ease(.955, 1, 165);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, rebound);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, rebound);
    }

    internal static DoubleAnimation Ease(double from, double to, int milliseconds) =>
        new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
}
