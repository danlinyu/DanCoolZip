using System.IO;
using System.Windows.Media.Imaging;
using ImageMagick;

namespace DanCoolZip;

internal static class ImagePreview
{
    private const long MaxPixels = 50_000_000;

    static ImagePreview()
    {
        ResourceLimits.Disk = 0;
        ResourceLimits.Memory = 384 * 1024 * 1024;
        ResourceLimits.Height = ResourceLimits.Width = 32768;
        ResourceLimits.ListLength = 32;
        ResourceLimits.Thread = 2;
    }

    internal static BitmapImage Decode(byte[] data, int maxEdge)
    {
        var span = data.AsSpan();
        if (span.StartsWith("8BPS"u8) ||
            span.Length >= 12 && span.StartsWith("RIFF"u8) && span[8..].StartsWith("WEBP"u8))
        {
            var format = span.StartsWith("8BPS"u8) ? MagickFormat.Psd : MagickFormat.WebP;
            var settings = new MagickReadSettings { Format = format, FrameCount = 1 };
            using var decoded = new MagickImage();
            decoded.Ping(data, settings);
            CheckSize(decoded.Width, decoded.Height);
            decoded.Read(data, settings);
            if (Math.Max(decoded.Width, decoded.Height) > maxEdge)
                decoded.Resize((uint)maxEdge, (uint)maxEdge);
            data = decoded.ToByteArray(MagickFormat.Png);
        }
        using var source = new MemoryStream(data);
        var header = BitmapFrame.Create(source, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        CheckSize(header.PixelWidth, header.PixelHeight);
        source.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        if (header.PixelWidth >= header.PixelHeight) image.DecodePixelWidth = Math.Min(maxEdge, header.PixelWidth);
        else image.DecodePixelHeight = Math.Min(maxEdge, header.PixelHeight);
        image.StreamSource = source;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static void CheckSize(long width, long height)
    {
        if (width <= 0 || height <= 0 || width > MaxPixels / height)
            throw new InvalidDataException("Preview supports images up to 50 megapixels.");
    }
}
