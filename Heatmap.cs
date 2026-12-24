using System.Windows;
using System.Windows.Media;

namespace Overhead;

/// <summary>Per-thread load over time: one row per logical processor, one column per sample. 0% = dark, 100% = red.</summary>
public class Heatmap : FrameworkElement
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(float[][]), typeof(Heatmap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public float[][]? Data { get => (float[][]?)GetValue(DataProperty); set => SetValue(DataProperty, value); }

    private static readonly Brush[] Palette = BuildPalette();
    private static readonly Typeface Face = new("Consolas");

    private static Brush[] BuildPalette()
    {
        // dark → teal → amber → red, 21 steps (5% each)
        var stops = new (double t, Color c)[] { (0, Color.FromRgb(0x1A, 0x1A, 0x1A)), (0.4, Color.FromRgb(0x00, 0x83, 0x8F)),
                                                (0.75, Color.FromRgb(0xFF, 0x98, 0x00)), (1, Color.FromRgb(0xF4, 0x43, 0x36)) };
        var p = new Brush[21];
        for (int i = 0; i <= 20; i++)
        {
            double t = i / 20.0; int k = 1; while (k < stops.Length - 1 && t > stops[k].t) k++;
            var (t0, c0) = stops[k - 1]; var (t1, c1) = stops[k]; double f = (t - t0) / (t1 - t0);
            var b = new SolidColorBrush(Color.FromRgb((byte)(c0.R + (c1.R - c0.R) * f), (byte)(c0.G + (c1.G - c0.G) * f), (byte)(c0.B + (c1.B - c0.B) * f)));
            b.Freeze(); p[i] = b;
        }
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var d = Data;
        double w = ActualWidth, h = ActualHeight, labelW = 24;
        dc.DrawRectangle(Palette[0], null, new Rect(0, 0, w, h));
        if (d == null || d.Length == 0 || d[0].Length == 0) return;
        int rows = d[0].Length, cols = d.Length;
        double cw = (w - labelW) / cols, rh = h / rows;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int r = 0; r < rows; r++)
        {
            var label = new FormattedText($"T{r}", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, Math.Min(10, rh * 0.8), Brushes.Gray, dpi);
            dc.DrawText(label, new Point(0, r * rh + (rh - label.Height) / 2));
            for (int c = 0; c < cols; c++)
            {
                if (r >= d[c].Length) continue;
                int idx = (int)Math.Clamp(Math.Round(d[c][r] / 5), 0, 20);
                if (idx == 0) continue;
                dc.DrawRectangle(Palette[idx], null, new Rect(labelW + c * cw, r * rh, Math.Ceiling(cw), Math.Max(1, rh - 1)));
            }
        }
    }
}
