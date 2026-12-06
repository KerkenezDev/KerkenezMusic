using System.Security.Cryptography;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace KerkenezMusic.Core.Library;

public sealed class CoverArtExtractor
{
    private static readonly string[] FolderArtCandidates =
    {
        "cover.jpg", "cover.jpeg", "cover.png",
        "folder.jpg", "folder.jpeg", "folder.png",
        "front.jpg", "front.jpeg", "front.png"
    };

    private readonly AppPaths _paths;

    public CoverArtExtractor(AppPaths? paths = null)
    {
        _paths = paths ?? AppPaths.Default;
        _paths.EnsureDirectories();
    }

    public byte[]? ExtractFullResolutionBytes(string localTrackPath)
    {
        if (string.IsNullOrWhiteSpace(localTrackPath) || !File.Exists(localTrackPath))
            return null;

        try
        {
            using var tagFile = TagLib.File.Create(localTrackPath);
            var pic = tagFile.Tag.Pictures?.FirstOrDefault();
            if (pic?.Data is { Count: > 0 })
            {
                return pic.Data.Data;
            }
        }
        catch
        {
            // Fallback to folder art
        }

        try
        {
            string? dir = Path.GetDirectoryName(localTrackPath);
            if (!string.IsNullOrEmpty(dir))
            {
                foreach (var candidate in FolderArtCandidates)
                {
                    string path = Path.Combine(dir, candidate);
                    if (File.Exists(path))
                    {
                        return File.ReadAllBytes(path);
                    }
                }
            }
        }
        catch { }

        return null;
    }

    public string GetThumbnailCachePath(string trackUri, int size = 48)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(trackUri.ToLowerInvariant()));
        string hex = Convert.ToHexString(hash)[..24];
        string suffix = size == 48 ? ".png" : $"_{size}.png";
        return Path.Combine(_paths.ThumbsCacheFolder, hex + suffix);
    }

    public async Task<string?> GetOrCreateThumbnailPathAsync(string localTrackPath, int size = 48, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(localTrackPath)) return null;
        string thumbPath = GetThumbnailCachePath(localTrackPath, size);
        if (File.Exists(thumbPath)) return thumbPath;

        byte[]? rawBytes = ExtractFullResolutionBytes(localTrackPath);
        if (rawBytes == null || rawBytes.Length == 0) return null;

        try
        {
            using var inputStream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(inputStream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(rawBytes);
                await writer.StoreAsync().AsTask(ct);
                await writer.FlushAsync().AsTask(ct);
                writer.DetachStream();
            }

            inputStream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(inputStream).AsTask(ct);

            using var outputStream = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, outputStream).AsTask(ct);
            var transform = new BitmapTransform
            {
                ScaledWidth = (uint)size,
                ScaledHeight = (uint)size,
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.DoNotColorManage).AsTask(ct);

            byte[] pixels = pixelProvider.DetachPixelData();
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, (uint)size, (uint)size, 96, 96, pixels);
            await encoder.FlushAsync().AsTask(ct);

            outputStream.Seek(0);
            using var reader = new DataReader(outputStream.GetInputStreamAt(0));
            uint len = (uint)outputStream.Size;
            await reader.LoadAsync(len).AsTask(ct);
            byte[] pngBytes = new byte[len];
            reader.ReadBytes(pngBytes);

            Directory.CreateDirectory(_paths.ThumbsCacheFolder);
            string tmp = thumbPath + ".tmp";
            await File.WriteAllBytesAsync(tmp, pngBytes, ct);
            File.Move(tmp, thumbPath, overwrite: true);
            return thumbPath;
        }
        catch
        {
            return null;
        }
    }

    public (int Count, long TotalBytes) GetCacheStats()
    {
        try
        {
            var dir = new DirectoryInfo(_paths.ThumbsCacheFolder);
            if (!dir.Exists) return (0, 0);
            int count = 0;
            long bytes = 0;
            foreach (var f in dir.EnumerateFiles("*.png"))
            {
                count++;
                bytes += f.Length;
            }
            return (count, bytes);
        }
        catch
        {
            return (0, 0);
        }
    }

    public void ClearCache()
    {
        try
        {
            var dir = new DirectoryInfo(_paths.ThumbsCacheFolder);
            if (!dir.Exists) return;
            foreach (var f in dir.EnumerateFiles())
            {
                try { f.Delete(); } catch { }
            }
        }
        catch { }
    }
}
