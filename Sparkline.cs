using System.Windows;
using System.Windows.Media;

namespace Overhead;

/// <summary>Lightweight line graph drawn with a single frozen StreamGeometry (no charting library).</summary>
public class Sparkline : FrameworkElement
{
    public static readonly DependencyProperty ValuesProperty = DependencyProperty.Register(nameof(Values), typeof(double[]), typeof(Sparkline),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(nameof(Maximum), typeof(double), typeof(Sparkline),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty StrokeProperty = DependencyProperty.Register(nameof(Stroke), typeof(Brush), typeof(Sparkline),
        new FrameworkPropertyMetadata(Brushes.Cyan, FrameworkPropertyMetadataOptions.AffectsRender));

    public double[]? Values { get => (double[]?)GetValue(ValuesProperty); set => SetValue(ValuesProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public Brush Stroke { get => (Brush)GetValue(StrokeProperty); set => SetValue(StrokeProperty, value); }

    private static readonly Brush Bg = TempColorConverter.Frozen(0x16, 0x16, 0x16);

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Bg, null, new Rect(0, 0, w, h));
        var v = Values;
        if (v == null || v.Length < 2 || w <= 0) return;
        double max = Maximum > 0 ? Maximum : Math.Max(1, v.Max());
        var g = new StreamGeometry();
        using (var c = g.Open())
            for (int i = 0; i < v.Length; i++)
            {
                var pt = new Point(i * w / (v.Length - 1), h - Math.Clamp(v[i] / max, 0, 1) * (h - 2) - 1);
                if (i == 0) c.BeginFigure(pt, false, false); else c.LineTo(pt, true, false);
            }
        g.Freeze();
        dc.DrawGeometry(null, new Pen(Stroke, 1.2), g);
    }
}
