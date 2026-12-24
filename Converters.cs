using Overhead.Services;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Overhead;

public class TempColorConverter : IValueConverter
{
    public static float Warn { get; set; } = 85;
    private static readonly Brush Red = Frozen(0xF4, 0x43, 0x36), Amber = Frozen(0xFF, 0x98, 0x00), Normal = Frozen(0xE0, 0xE0, 0xE0);
    internal static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        var v = value is float f ? f : 0;
        return v >= Warn ? Red : v >= Warn - 10 ? Amber : Normal;
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public class SafetyColorConverter : IValueConverter
{
    private static readonly Brush Red = TempColorConverter.Frozen(0xF4, 0x43, 0x36), Amber = TempColorConverter.Frozen(0xFF, 0x98, 0x00), Green = TempColorConverter.Frozen(0x4C, 0xAF, 0x50);
    public object Convert(object value, Type t, object p, CultureInfo c) => value switch { SafetyClass.Red => Red, SafetyClass.Yellow => Amber, _ => Green };
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

public class StarConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c)
    {
        double v = value is double d ? d : 0;
        return new GridLength(p as string == "rest" ? Math.Max(0.0001, 1 - v) : Math.Max(0.0001, v), GridUnitType.Star);
    }
    public object ConvertBack(object v, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}
