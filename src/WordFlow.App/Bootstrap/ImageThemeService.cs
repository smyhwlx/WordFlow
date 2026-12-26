using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using WordFlow.Infrastructure.Data;

namespace WordFlow.App.Bootstrap;

public enum ThemeImageFormat
{
    Png,
    Jpeg,
}

public sealed record ImageTheme(string ImagePath, double Opacity)
{
    public bool ShowWholeImage { get; init; }
    public bool IsDefault => string.IsNullOrWhiteSpace(ImagePath);
    public static ImageTheme Default => new(string.Empty, 1d);
}

public sealed class ImageThemeService
{
    public const string ImagePathKey = "theme.image_path";
    public const string LegacyImagePathKey = "theme.png_path";
    private const string WholeImageKey = "theme.show_whole";
    public const string OpacityKey = "theme.opacity";
    public const long MaxFileBytes = 64L * 1024 * 1024;
    public const int MaxImageDimension = 65_535;
    public const long MaxImagePixels = 256_000_000;

    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly byte[] JpegSignature = [255, 216, 255];
    private readonly AppPaths paths;
    private readonly SqliteAppSettingStore store;
    private readonly Action<BitmapSource, string> writeImage;
    private (string Path, long Length, DateTime Modified)? validatedImage;
    private readonly object validationLock = new();

    public ImageThemeService(AppPaths paths, SqliteAppSettingStore store)
        : this(paths, store, ThemeImageImporter.Write)
    {
    }

    internal ImageThemeService(AppPaths paths, SqliteAppSettingStore store, Action<BitmapSource, string> writeImage)
    {
        this.paths = paths ?? throw new ArgumentNullException(nameof(paths));
        this.store = store ?? throw new ArgumentNullException(nameof(store));
        this.writeImage = writeImage ?? throw new ArgumentNullException(nameof(writeImage));
    }

    public async Task<ImageTheme> RestoreAsync(CancellationToken ct = default)
    {
        try
        {
            var values = await store.GetManyAsync([ImagePathKey, LegacyImagePathKey, OpacityKey, WholeImageKey], ct).ConfigureAwait(false);
            bool restoringLegacy = values[ImagePathKey] is null && values[LegacyImagePathKey] is not null;
            string path = values[ImagePathKey] ?? values[LegacyImagePathKey] ?? string.Empty;
            double opacity = ParseOpacity(values[OpacityKey]);
            if (string.IsNullOrWhiteSpace(path)) return new ImageTheme(string.Empty, opacity);
            if (!IsSafeStoredPath(path) || !TryValidateStoredImage(path, out _)) return ImageTheme.Default;

            var theme = new ImageTheme(path, opacity) { ShowWholeImage = values[WholeImageKey] == "1" };
            if (restoringLegacy) await SaveAsync(theme, ct).ConfigureAwait(false);
            return theme;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return ImageTheme.Default; }
    }

    public async Task<ImageTheme> ImportAsync(string sourcePath, double opacity, CancellationToken ct = default, bool showWholeImage = false)
    {
        var (image, format) = await Task.Run(() => ThemeImageImporter.DecodeAsync(sourcePath, ct), ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        EnsureSafeSkinsDirectory();
        string destination = Path.Combine(paths.SkinsDirectory, $"theme-{Guid.NewGuid():N}{GetFileExtension(format)}");
        try
        {
            writeImage(image, destination);
            ct.ThrowIfCancellationRequested();
            var theme = new ImageTheme(destination, ClampOpacity(opacity)) { ShowWholeImage = showWholeImage };
            await SaveAsync(theme, ct).ConfigureAwait(false);
            return theme;
        }
        catch
        {
            TryDeleteGeneratedDestination(destination);
            throw;
        }
    }

    public async Task SaveAsync(ImageTheme theme, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (!theme.IsDefault)
        {
            if (!IsSafeStoredPath(theme.ImagePath)) throw new ArgumentException("主题图片必须位于本地皮肤目录。", nameof(theme));
            if (!TryValidateStoredImage(theme.ImagePath, out string error)) throw new ArgumentException(error, nameof(theme));
        }
        await store.SetManyAsync(new Dictionary<string, string>
        {
            [ImagePathKey] = theme.IsDefault ? string.Empty : Path.GetFullPath(theme.ImagePath),
            [WholeImageKey] = theme.ShowWholeImage ? "1" : "0",
            [OpacityKey] = ClampOpacity(theme.Opacity).ToString(CultureInfo.InvariantCulture),
        }, ct).ConfigureAwait(false);
    }

    public Task ResetAsync(CancellationToken ct = default) => SaveAsync(ImageTheme.Default, ct);

    public static double ClampOpacity(double opacity) => double.IsFinite(opacity) ? Math.Clamp(opacity, 0d, 1d) : 1d;

    public static bool TryValidateImage(string? path, out ThemeImageFormat format, out string error)
    {
        try
        {
            var imported = Task.Run(() => ThemeImageImporter.DecodeAsync(path ?? "", default)).GetAwaiter().GetResult();
            format = imported.Format;
            error = "";
            return true;
        }
        catch (ArgumentException e)
        {
            format = default;
            error = e.Message;
            return false;
        }
    }

    // Legacy skins can be larger than new normalized files. Never apply the high source
    // limit to a full-resolution WPF decode, including on startup after a file replacement.
    private bool TryValidateStoredImage(string path, out string error)
    {
        error = "本地背景图片损坏或已丢失，请重新导入。";
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxFileBytes || !TryReadFormat(stream, out _)) return false;
            // The opacity slider only changes settings. Do not re-decode unchanged pixels.
            var stamp = (path, stream.Length, File.GetLastWriteTimeUtc(path));
            lock (validationLock)
            {
                if (validatedImage == stamp) { error = ""; return true; }
            }
            stream.Position = 0;
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (decoder.Frames.Count != 1) return false;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is <= 0 or > 8192 || frame.PixelHeight is <= 0 or > 8192
                || (long)frame.PixelWidth * frame.PixelHeight > 16L * 1024 * 1024) return false;
            stream.Position = 0;
            _ = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
            lock (validationLock) validatedImage = stamp;
            error = "";
            return true;
        }
        catch (Exception) { return false; }
    }

    private bool IsSafeStoredPath(string path)
    {
        return IsStoredImagePathSafe(path, paths.RootDirectory, paths.SkinsDirectory, File.GetAttributes)
            && HasSupportedExtension(path);
    }

    internal static bool IsManagedPathWithoutReparse(string candidatePath, string trustedAppDataRoot, Func<string, FileAttributes> getAttributes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidatePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(trustedAppDataRoot);
        ArgumentNullException.ThrowIfNull(getAttributes);

        try
        {
            string root = Path.GetFullPath(trustedAppDataRoot).TrimEnd(Path.DirectorySeparatorChar);
            string full = Path.GetFullPath(candidatePath);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;

            string relative = Path.GetRelativePath(root, full);
            string current = root;
            if (HasReparsePoint(current, getAttributes)) return false;
            foreach (string segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (string.IsNullOrEmpty(segment) || segment == ".") continue;
                current = Path.Combine(current, segment);
                if (HasReparsePoint(current, getAttributes)) return false;
            }
            return true;
        }
        catch { return false; }
    }

    internal static bool IsStoredImagePathSafe(
        string candidatePath,
        string trustedAppDataRoot,
        string skinsDirectory,
        Func<string, FileAttributes> getAttributes)
    {
        try
        {
            string full = Path.GetFullPath(candidatePath);
            string skins = Path.GetFullPath(skinsDirectory).TrimEnd(Path.DirectorySeparatorChar);
            return full.StartsWith(skins + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                && IsManagedPathWithoutReparse(full, trustedAppDataRoot, getAttributes);
        }
        catch { return false; }
    }

    private void EnsureSafeSkinsDirectory()
    {
        if (!Directory.Exists(paths.RootDirectory) || !IsManagedPathWithoutReparse(paths.SkinsDirectory, paths.RootDirectory, File.GetAttributes))
            throw new InvalidOperationException("皮肤目录不安全，无法导入图片。");
        Directory.CreateDirectory(paths.SkinsDirectory);
        if (!IsManagedPathWithoutReparse(paths.SkinsDirectory, paths.RootDirectory, File.GetAttributes))
            throw new InvalidOperationException("皮肤目录不安全，无法导入图片。");
    }

    private void TryDeleteGeneratedDestination(string destination)
    {
        try
        {
            if (File.Exists(destination) && IsManagedPathWithoutReparse(destination, paths.RootDirectory, File.GetAttributes))
                File.Delete(destination);
        }
        catch { }
    }

    private static bool HasReparsePoint(string path, Func<string, FileAttributes> getAttributes)
    {
        try { return (getAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static bool TryReadFormat(Stream stream, out ThemeImageFormat format)
    {
        Span<byte> header = stackalloc byte[PngSignature.Length];
        int bytesRead = stream.Read(header);
        if (bytesRead >= PngSignature.Length && header.SequenceEqual(PngSignature))
        {
            format = ThemeImageFormat.Png;
            return true;
        }
        if (bytesRead >= JpegSignature.Length && header[..JpegSignature.Length].SequenceEqual(JpegSignature))
        {
            format = ThemeImageFormat.Jpeg;
            return true;
        }
        format = default;
        return false;
    }

    private static bool HasSupportedExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".png", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".jpg", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".jpeg", StringComparison.OrdinalIgnoreCase);
    }

    private static string GetFileExtension(ThemeImageFormat format) => format == ThemeImageFormat.Png ? ".png" : ".jpg";

    private static double ParseOpacity(string? value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? ClampOpacity(parsed) : 1d;
}
