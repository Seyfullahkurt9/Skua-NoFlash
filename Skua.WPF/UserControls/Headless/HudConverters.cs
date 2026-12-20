using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Skua.WPF.UserControls.Headless;

/// <summary>
/// Resolves an extracted AQW category icon key (e.g. "iibag", "iwsword") to the bundled
/// Assets/Hud/&lt;key&gt;.png resource. Returns null when the key or resource is unavailable so XAML can show a vector fallback.
/// </summary>
public sealed class HudIconConverter : IValueConverter
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        string key = (value as string ?? string.Empty).Trim();
        if (key.Length == 0 || key.Any(c => !char.IsLetterOrDigit(c)))
            return null;

        lock (Cache)
        {
            if (Cache.TryGetValue(key, out ImageSource? cached))
                return cached;
        }

        ImageSource? image = null;
        try
        {
            BitmapImage bitmap = new();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri($"pack://application:,,,/Skua.WPF;component/Assets/Hud/{key}.png", UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            image = bitmap;
        }
        catch
        {
            image = null;
        }

        lock (Cache)
            Cache[key] = image;
        return image;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
