using System.Windows.Media;
using System.Windows.Media.Imaging;
using SnapEdge.Core;

namespace SnapEdge.App.Services;

public sealed class ScreenshotStorage
{
    public Task<string> SavePngAsync(ArchivePlan plan, DateTimeOffset time, byte[] pixels, int width, int height,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pixels);
        if (width <= 0 || height <= 0 || pixels.Length != checked(width * height * 4))
            throw new ArgumentException("像素尺寸与 BGRA32 缓冲区不符。", nameof(pixels));

        return Task.Run(() => ArchiveWriter.Write(plan, time, stream =>
        {
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, checked(width * 4));
            bitmap.Freeze();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(stream);
        }, cancellationToken), cancellationToken);
    }
}
