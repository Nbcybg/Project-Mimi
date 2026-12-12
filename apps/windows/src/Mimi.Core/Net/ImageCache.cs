using System.Security.Cryptography;
using System.Text;

namespace Mimi.Core.Net;

/// <summary>
/// The <c>?w=</c> of a picture request (WP1f): the server may answer a smaller picture for the size it is
/// shown at, and the same size is asked every time (buckets) so the cache does not fill with near copies.
/// A core that does not know <c>w</c> ignores it and sends the whole picture.
/// </summary>
public static class ImageRequest
{
    /// <summary>Widths go in steps of this many pixels.</summary>
    public const int Step = 256;
    public const int Min = 256;
    public const int Max = 2048;

    public static int Bucket(int width)
    {
        var bucket = (int)Math.Ceiling(width / (double)Step) * Step;
        return Math.Clamp(bucket, Min, Max);
    }

    /// <summary>The path with <c>w=</c> added (after an existing <c>?v=</c> stamp).</summary>
    public static string AtWidth(string path, int? width)
    {
        if (width is not > 0) return path;
        var separator = path.Contains('?') ? '&' : '?';
        return $"{path}{separator}w={Bucket(width.Value)}";
    }
}

/// <summary>
/// A least-recently-used cache with a budget in bytes (the picture cache in memory, WP1f): the oldest
/// entries go first when the budget is passed. Sizes are told later for entries that are still loading.
/// </summary>
public sealed class LruCache<T>
{
    private long capacity;

    public LruCache(long capacity) => this.capacity = capacity;
    private sealed class Entry(T value)
    {
        public T Value { get; } = value;
        public long Size { get; set; }
    }

    private readonly object gate = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, Entry Entry)>> byKey = [];
    private readonly LinkedList<(string Key, Entry Entry)> order = [];
    private long used;

    public long Capacity
    {
        get
        {
            lock (gate) return capacity;
        }
    }

    /// <summary>The budget changed at runtime (the graphics page): the oldest entries go now.</summary>
    public void SetCapacity(long value)
    {
        lock (gate)
        {
            capacity = Math.Max(0, value);
            Trim();
        }
    }
    public long Used
    {
        get
        {
            lock (gate) return used;
        }
    }

    public int Count
    {
        get
        {
            lock (gate) return byKey.Count;
        }
    }

    public bool TryGet(string key, out T value)
    {
        lock (gate)
        {
            if (!byKey.TryGetValue(key, out var node))
            {
                value = default!;
                return false;
            }
            order.Remove(node);
            order.AddFirst(node);
            value = node.Value.Entry.Value;
            return true;
        }
    }

    public void Set(string key, T value, long size = 0)
    {
        lock (gate)
        {
            if (byKey.TryGetValue(key, out var known))
            {
                used -= known.Value.Entry.Size;
                order.Remove(known);
            }
            var entry = new Entry(value) { Size = size };
            byKey[key] = order.AddFirst((key, entry));
            used += size;
            Trim();
        }
    }

    /// <summary>The size became known after the work (a decoded picture): the budget is applied again.</summary>
    public void Resize(string key, long size)
    {
        lock (gate)
        {
            if (!byKey.TryGetValue(key, out var node)) return;
            used += size - node.Value.Entry.Size;
            node.Value.Entry.Size = size;
            Trim();
        }
    }

    public void Remove(string key)
    {
        lock (gate)
        {
            if (!byKey.Remove(key, out var node)) return;
            used -= node.Value.Entry.Size;
            order.Remove(node);
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            byKey.Clear();
            order.Clear();
            used = 0;
        }
    }

    private void Trim()
    {
        while (used > capacity && order.Last is { } last)
        {
            used -= last.Value.Entry.Size;
            byKey.Remove(last.Value.Key);
            order.RemoveLast();
        }
    }
}

/// <summary>
/// Pictures on disk (WP1f): the key is the whole request path including its <c>?v=</c> stamp, so a new
/// version of a picture is a new file and the old one can be trimmed. Writes are atomic; the folder keeps
/// itself under a budget by dropping the oldest files.
/// </summary>
public sealed class ImageDiskCache(string folder, long capacityBytes = 512L * 1024 * 1024)
{
    private readonly object gate = new();

    public string Folder => folder;
    public long CapacityBytes => capacityBytes;

    public string PathFor(string key) => Path.Combine(folder, Hash(key) + ".img");

    public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant();

    /// <summary>
    /// Only a picture whose address changes when the picture does may live on disk: one with a
    /// <c>v=</c> stamp, or a chat file (<c>/api/files/&lt;id&gt;</c>, a new file is a new id). Anything else
    /// could show an old picture forever, so it stays in memory only.
    /// </summary>
    public static bool Cacheable(string path)
    {
        var query = path.IndexOf('?');
        if (path.StartsWith("/api/files/", StringComparison.Ordinal)) return true;
        if (query < 0) return false;
        foreach (var part in path[(query + 1)..].Split('&'))
        {
            if (part.StartsWith("v=", StringComparison.Ordinal) && part.Length > 2) return true;
        }
        return false;
    }

    /// <summary>The disk key: the same path on another server is another picture.</summary>
    public static string KeyFor(string server, string path) => $"{server.TrimEnd('/')}{path}";

    public byte[]? Read(string key)
    {
        try
        {
            var file = PathFor(key);
            if (!File.Exists(file)) return null;
            var bytes = File.ReadAllBytes(file);
            // Used again: the trim drops the pictures nobody looked at for longest, not the oldest written.
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow);
            return bytes;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void Write(string key, byte[] bytes)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var file = PathFor(key);
                var temp = file + ".tmp";
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, file, overwrite: true);
                Trim();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // A cache that cannot write is still a working app: the picture stays in memory.
            }
        }
    }

    private void Trim()
    {
        try
        {
            var files = new DirectoryInfo(folder).GetFiles("*.img");
            var total = files.Sum(file => file.Length);
            if (total <= capacityBytes) return;
            // Keep some room for the next pictures instead of trimming on every write.
            var target = capacityBytes * 4 / 5;
            foreach (var file in files.OrderBy(file => file.LastWriteTimeUtc))
            {
                if (total <= target) break;
                total -= file.Length;
                file.Delete();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Clear()
    {
        lock (gate)
        {
            try
            {
                if (!Directory.Exists(folder)) return;
                foreach (var file in Directory.EnumerateFiles(folder, "*.img")) File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
