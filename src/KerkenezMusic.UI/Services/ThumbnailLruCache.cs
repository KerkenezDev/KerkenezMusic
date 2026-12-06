using System.IO;
using System.Windows.Media.Imaging;
using KerkenezMusic.Core.Library;

namespace KerkenezMusic.UI.Services;

public sealed class ThumbnailLruCache
{
    private readonly int _capacity;
    private readonly CoverArtExtractor _extractor;
    private readonly Dictionary<string, LinkedListNode<(string Key, BitmapSource? Image)>> _map = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, BitmapSource? Image)> _lru = new();
    private readonly object _lock = new();

    public ThumbnailLruCache(int capacity = 150)
    {
        _capacity = capacity;
        _extractor = new CoverArtExtractor();
    }

    private static string MakeKey(string trackUri, int size)
        => size == 48 ? trackUri : $"{trackUri}|{size}";

    public BitmapSource? TryGetCached(string trackUri, int size = 48)
    {
        if (string.IsNullOrWhiteSpace(trackUri)) return null;
        string key = MakeKey(trackUri, size);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Image;
            }
        }
        return null;
    }

    public Task<BitmapSource?> GetOrLoadAsync(string trackUri, CancellationToken ct = default)
        => GetOrLoadAsync(trackUri, 48, ct);

    public async Task<BitmapSource?> GetOrLoadAsync(string trackUri, int size, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(trackUri)) return null;
        var cached = TryGetCached(trackUri, size);
        if (cached != null) return cached;

        string? thumbPath = await Task.Run(() => _extractor.GetOrCreateThumbnailPathAsync(trackUri, size, ct), ct);
        BitmapSource? bmp = null;

        if (!string.IsNullOrWhiteSpace(thumbPath) && File.Exists(thumbPath))
        {
            bmp = await Task.Run(() => LoadFrozenBitmap(thumbPath, size), ct);
        }

        string key = MakeKey(trackUri, size);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return existing.Value.Image;
            }

            if (_map.Count >= _capacity && _lru.Last != null)
            {
                var tail = _lru.Last;
                _lru.RemoveLast();
                _map.Remove(tail.Value.Key);
            }

            var node = new LinkedListNode<(string, BitmapSource?)>((key, bmp));
            _lru.AddFirst(node);
            _map[key] = node;
        }

        return bmp;
    }

    public static BitmapSource? LoadFullResolutionFromTrack(string trackUri)
    {
        try
        {
            var ext = new CoverArtExtractor();
            byte[]? bytes = ext.ExtractFullResolutionBytes(trackUri);
            if (bytes == null || bytes.Length == 0) return null;

            using var ms = new MemoryStream(bytes);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = 600;
            bmp.StreamSource = ms;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _map.Clear();
            _lru.Clear();
        }
    }

    private static BitmapSource? LoadFrozenBitmap(string filePath, int decodeWidth)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = fs;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
