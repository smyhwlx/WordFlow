using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Graphics.Imaging;
using Decoder = Windows.Graphics.Imaging.BitmapDecoder;

namespace WordFlow.App.Bootstrap;

/// <summary>Decode just the first frame, with orientation and scaling applied before it reaches WPF.</summary>
internal static class ThemeImageImporter
{
    internal const int OutputEdge = 2048;

    internal static async Task<(BitmapSource Image, ThemeImageFormat Format)> DecodeAsync(
        string path, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            throw new ArgumentException("找不到图片，请重新选择。");

        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            if (file.Length > ImageThemeService.MaxFileBytes)
                throw new InvalidDataException("图片文件超过 64 MB，请选择较小的文件。");
            using var stream = file.AsRandomAccessStream();
            var decoder = await Decoder.CreateAsync(stream).AsTask(ct).ConfigureAwait(false);
            uint width = decoder.PixelWidth, height = decoder.PixelHeight;
            if (width == 0 || height == 0 || width > ImageThemeService.MaxImageDimension
                || height > ImageThemeService.MaxImageDimension || (long)width * height > ImageThemeService.MaxImagePixels)
                throw new InvalidDataException("图片尺寸超出范围。单边最多 65,535 像素，总计最多 2.56 亿像素。");

            // BitmapTransform uses the unrotated dimensions. Windows applies EXIF after scaling.
            double scale = Math.Min(1, (double)OutputEdge / Math.Max(width, height));
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)Math.Max(1, Math.Round(width * scale)),
                ScaledHeight = (uint)Math.Max(1, Math.Round(height * scale)),
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            using var bitmap = await ReadPixelsAsync(decoder, transform, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            int stride = checked(bitmap.PixelWidth * 4);
            var pixels = new byte[checked(stride * bitmap.PixelHeight)];
            bitmap.CopyToBuffer(pixels.AsBuffer());
            var image = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96,
                PixelFormats.Pbgra32, null, pixels, stride);
            image.Freeze();
            var format = decoder.DecoderInformation.CodecId == Decoder.JpegDecoderId
                ? ThemeImageFormat.Jpeg : ThemeImageFormat.Png;
            return (image, format);
        }
        catch (OperationCanceledException) { throw; }
        catch (InvalidDataException e) { throw new ArgumentException(e.Message, e); }
        catch (UnauthorizedAccessException e) { throw new ArgumentException("无法读取这张图片，请检查文件权限。", e); }
        catch (OutOfMemoryException e) { throw new ArgumentException("可用内存不足，请换一张分辨率较低的图片。", e); }
        catch (Exception e)
        {
            throw new ArgumentException("图片已损坏，或 Windows 缺少该格式的解码器。可尝试导出为 JPEG 或 PNG。", e);
        }
    }

    private static async Task<SoftwareBitmap> ReadPixelsAsync(Decoder decoder, BitmapTransform transform, CancellationToken ct)
    {
        Task<SoftwareBitmap> Decode(ColorManagementMode color) => decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
            ExifOrientationMode.RespectExifOrientation, color).AsTask(ct);

        try { return await Decode(ColorManagementMode.ColorManageToSRgb).ConfigureAwait(false); }
        catch (Exception e) when (e is not (OutOfMemoryException or OperationCanceledException))
        {
            // A malformed embedded ICC profile need not make an otherwise valid photo unusable.
            ct.ThrowIfCancellationRequested();
            return await Decode(ColorManagementMode.DoNotColorManage).ConfigureAwait(false);
        }
    }

    internal static void Write(BitmapSource image, string path)
    {
        System.Windows.Media.Imaging.BitmapEncoder encoder = path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
            ? new JpegBitmapEncoder { QualityLevel = 94 }
            : new PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        encoder.Save(file);
    }
}
