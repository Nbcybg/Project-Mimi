using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Mimi.Core.Net;
using Windows.Storage.Streams;

namespace Mimi.App.Services;

/// <summary>
/// Pictures that need the token (agent avatars, images in the chat), fetched with the Bearer header.
/// WP1f: kept on disk under the full path with its <c>?v=</c> stamp (a new picture is a new key), in
/// memory under a byte budget, asked at the width they are shown (<c>?w=</c>, ignored by an older core)
/// and decoded at that width too.
/// </summary>
internal sealed class Images(Func<MimiApi> api)
{
    private static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Mimi", "image-cache");
    private readonly LruCache<Task<BitmapImage?>> memory = new(150L * 1024 * 1024);
    private readonly ImageDiskCache disk = new(Folder);

    /// <summary>The in-memory budget in decoded bytes (the graphics page's picture-cache choice, WP4 S2).</summary>
    public long MemoryCapacityBytes => memory.Capacity;

    /// <summary>Decoded bytes currently kept (each entry is measured once its picture has decoded).</summary>
    public long MemoryUsedBytes => memory.Used;

    /// <summary>Changes the budget at runtime; the least recently used pictures go first.</summary>
    public void SetMemoryBytes(long bytes) => memory.SetCapacity(bytes);

    /// <summary>
    /// The picture at (about) <paramref name="width"/>×<paramref name="height"/> pixels — the size it is
    /// shown at, so neither the wire nor the decoder carries more (WP4 S1); the same request is cached once.
    /// </summary>
    public Task<BitmapImage?> Get(string path, int? width = null, int? height = null)
    {
        var url = ImageRequest.AtWidth(path, width);
        if (memory.TryGet(url, out var known)) return known;
        var loading = Load(url, width, height);
        memory.Set(url, loading);
        // The decoded size is known only after it arrives: the budget is applied then.
        _ = Measure(url, loading);
        return loading;
    }

    private async Task Measure(string url, Task<BitmapImage?> loading)
    {
        var bitmap = await loading;
        if (bitmap is null)
        {
            memory.Remove(url);
            return;
        }
        memory.Resize(url, (long)Math.Max(1, bitmap.PixelWidth) * Math.Max(1, bitmap.PixelHeight) * 4);
    }

    private async Task<BitmapImage?> Load(string url, int? width, int? height)
    {
        try
        {
            var client = api();
            // Only pictures whose address changes with them (?v=, a file id) are kept on disk.
            var key = ImageDiskCache.Cacheable(url) ? ImageDiskCache.KeyFor(client.Base, url) : null;
            var bytes = key is null ? null : await Task.Run(() => disk.Read(key));
            if (bytes is null)
            {
                bytes = await client.Bytes(url);
                if (key is not null) await Task.Run(() => disk.Write(key, bytes));
            }
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            // Also when the core ignores ?w=: the decoder keeps only what is shown. One side only:
            // a BitmapImage given both sizes is decoded to exactly that box and stretches the picture
            // (a tall stage made characters look stretched); one side keeps the file's own aspect.
            if (width is > 0) bitmap.DecodePixelWidth = ImageRequest.Bucket(width.Value);
            else if (height is > 0) bitmap.DecodePixelHeight = ImageRequest.Bucket(height.Value);
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception)
        {
            memory.Remove(url);
            return null;
        }
    }

    public void Clear()
    {
        memory.Clear();
        disk.Clear();
    }
}
