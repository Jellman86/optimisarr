using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using Optimisarr.Sidecar.Core.Session;

namespace Optimisarr.Sidecar.Tray;

/// <summary>Decodes only the local worker's small, bounded preview or artwork image and keeps the pipe's bytes off the UI.</summary>
public sealed class PreviewImageConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var isArtwork = string.Equals(parameter as string, "artwork", StringComparison.OrdinalIgnoreCase);
        var limit = isArtwork ? MonitorProtocol.MaximumArtworkBytes : MonitorProtocol.MaximumPreviewBytes;
        if (value is not byte[] { Length: > 0 } bytes || bytes.Length > limit) return null;
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = isArtwork ? 360 : 160;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
