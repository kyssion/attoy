namespace Attoy.App.Services;

public sealed record ImageInfo(string Format, int Width, int Height, long ByteLength);

public sealed record ImagePreviewData(byte[] Bytes, ImageInfo Info);

/// <summary>Bounded read-only image probing and loading for the file panel (PNG/JPEG/GIF/BMP, 16 MP limit).</summary>
public static class ImagePreviewService
{
    public const long MaxPixels = 16_000_000;
    public const long MaxBytes = 32 * 1024 * 1024;

    public static bool LooksLikeImageName(string? name)
    {
        var extension = Path.GetExtension(name ?? string.Empty).ToLowerInvariant();
        return extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp";
    }

    public static bool Probe(byte[] bytes, out ImageInfo? info, out string error)
    {
        info = null;
        error = string.Empty;
        if (bytes.Length == 0)
        {
            error = Localization.TCurrent("i18n.service.image_preview.empty");
            return false;
        }
        if (bytes.Length > MaxBytes)
        {
            error = Localization.FormatCurrent("i18n.service.image_preview.too_large", MaxBytes / 1024 / 1024);
            return false;
        }
        string? format = null;
        var width = 0;
        var height = 0;
        if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47 &&
            bytes[4] == 0x0D && bytes[5] == 0x0A && bytes[6] == 0x1A && bytes[7] == 0x0A)
        {
            format = "PNG";
            width = ReadInt32BigEndian(bytes, 16);
            height = ReadInt32BigEndian(bytes, 20);
        }
        else if (bytes.Length >= 10 &&
                 ((bytes[0] == 'G' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == '8' &&
                   (bytes[4] == '7' || bytes[4] == '9') && bytes[5] == 'a')))
        {
            format = "GIF";
            width = bytes[6] | (bytes[7] << 8);
            height = bytes[8] | (bytes[9] << 8);
        }
        else if (bytes.Length >= 26 && bytes[0] == 'B' && bytes[1] == 'M')
        {
            format = "BMP";
            var dibSize = ReadInt32LittleEndian(bytes, 14);
            if (dibSize == 12)
            {
                width = bytes[18] | (bytes[19] << 8);
                height = bytes[20] | (bytes[21] << 8);
            }
            else
            {
                width = ReadInt32LittleEndian(bytes, 18);
                height = Math.Abs(ReadInt32LittleEndian(bytes, 22));
            }
        }
        else if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            if (TryReadJpegSize(bytes, out var jpegWidth, out var jpegHeight))
            {
                format = "JPEG";
                width = jpegWidth;
                height = jpegHeight;
            }
            else
            {
                error = Localization.TCurrent("i18n.service.image_preview.jpeg_size_unreadable");
                return false;
            }
        }
        if (format is null)
        {
            error = Localization.TCurrent("i18n.service.image_preview.unsupported_format");
            return false;
        }
        if (width <= 0 || height <= 0)
        {
            error = Localization.TCurrent("i18n.service.image_preview.dimensions_unreadable");
            return false;
        }
        var pixels = (long)width * height;
        if (pixels > MaxPixels)
        {
            error = Localization.FormatCurrent("i18n.service.image_preview.pixels_too_large", width, height);
            return false;
        }
        info = new ImageInfo(format, width, height, bytes.Length);
        return true;
    }

    public static Task<ImagePreviewData> LoadAsync(IFileBackend backend, FileEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(entry);
        return LoadPathAsync(backend, entry.FullPath, cancellationToken);
    }

    /// <summary>Loads and probes one image path from the supplied local/remote backend.</summary>
    public static async Task<ImagePreviewData> LoadPathAsync(IFileBackend backend, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(backend);
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException(Localization.TCurrent("i18n.service.image_preview.path_empty"), nameof(path));
        var temp = Path.Combine(Path.GetTempPath(), "attoy-image-" + Guid.NewGuid().ToString("N"));
        try
        {
            await backend.DownloadAsync(path, temp, null, cancellationToken);
            var length = new FileInfo(temp).Length;
            if (length > MaxBytes)
                throw new IOException(Localization.FormatCurrent("i18n.service.image_preview.too_large", MaxBytes / 1024 / 1024));
            var bytes = await File.ReadAllBytesAsync(temp, cancellationToken);
            if (!Probe(bytes, out var info, out var error))
                throw new InvalidDataException(error);
            return new ImagePreviewData(bytes, info!);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
        }
    }

    private static bool TryReadJpegSize(byte[] bytes, out int width, out int height)
    {
        width = 0;
        height = 0;
        var i = 2;
        while (i + 3 < bytes.Length)
        {
            if (bytes[i] != 0xFF)
            {
                i++;
                continue;
            }
            while (i < bytes.Length && bytes[i] == 0xFF) i++;
            if (i >= bytes.Length) break;
            var marker = bytes[i++];
            if (marker == 0xD8 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD7)) continue;
            if (marker == 0xD9 || marker == 0xDA) break;
            if (i + 1 >= bytes.Length) break;
            var segmentLength = (bytes[i] << 8) | bytes[i + 1];
            if (segmentLength < 2 || i + segmentLength > bytes.Length) break;
            if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB or 0xCD or 0xCE or 0xCF)
            {
                if (segmentLength < 7 || i + 6 >= bytes.Length) break;
                height = (bytes[i + 3] << 8) | bytes[i + 4];
                width = (bytes[i + 5] << 8) | bytes[i + 6];
                return width > 0 && height > 0;
            }
            i += segmentLength;
        }
        return false;
    }

    private static int ReadInt32BigEndian(byte[] bytes, int offset) =>
        (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];

    private static int ReadInt32LittleEndian(byte[] bytes, int offset) =>
        bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16) | (bytes[offset + 3] << 24);
}
