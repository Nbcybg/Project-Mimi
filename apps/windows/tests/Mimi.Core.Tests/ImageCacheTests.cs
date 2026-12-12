using Mimi.Core.Net;

namespace Mimi.Core.Tests;

/// <summary>WP1f's pieces without a window: the ?w= of a picture request, the byte budget of the memory cache, and the disk cache.</summary>
public class ImageCacheTests
{
    [Theory]
    [InlineData(1, 256)]
    [InlineData(256, 256)]
    [InlineData(257, 512)]
    [InlineData(512, 512)]
    [InlineData(1000, 1024)]
    [InlineData(2000, 2048)]
    [InlineData(5000, 2048)]
    public void Widths_are_asked_in_steps(int shown, int asked) => Assert.Equal(asked, ImageRequest.Bucket(shown));

    [Fact]
    public void The_width_goes_after_the_version_stamp()
    {
        Assert.Equal("/api/x?w=512", ImageRequest.AtWidth("/api/x", 300));
        Assert.Equal("/api/x?v=abc&w=256", ImageRequest.AtWidth("/api/x?v=abc", 100));
        Assert.Equal("/api/x?v=abc", ImageRequest.AtWidth("/api/x?v=abc", null));
        Assert.Equal("/api/agent-image/mimi/avatar?v=1&w=256", MimiApi.AgentImagePath("mimi", "avatar", "1", 256));
        Assert.Equal("/api/agent-image/mimi/avatar?v=1", MimiApi.AgentImagePath("mimi", "avatar", "1"));
    }

    [Fact]
    public void The_least_recently_used_entry_goes_when_the_budget_is_passed()
    {
        var cache = new LruCache<string>(capacity: 100);
        cache.Set("a", "A", 40);
        cache.Set("b", "B", 40);
        cache.Set("c", "C", 40);
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out var b));
        Assert.Equal("B", b);
        Assert.Equal(80, cache.Used);

        // Reading b makes it the newest: the next entry pushes c out, not b.
        cache.Set("d", "D", 40);
        Assert.True(cache.TryGet("b", out _));
        Assert.False(cache.TryGet("c", out _));

        // A size that becomes known later counts too.
        cache.Resize("d", 100);
        Assert.True(cache.Used <= 100);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Removing_and_clearing_give_the_bytes_back()
    {
        var cache = new LruCache<int>(capacity: 1000);
        cache.Set("a", 1, 400);
        cache.Set("b", 2, 400);
        cache.Remove("a");
        Assert.Equal(400, cache.Used);
        cache.Clear();
        Assert.Equal(0, cache.Used);
        Assert.Equal(0, cache.Count);
    }

    [Fact]
    public void Pictures_on_disk_are_keyed_by_their_whole_path_with_the_version()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"mimi-images-{Guid.NewGuid():N}");
        try
        {
            var disk = new ImageDiskCache(folder);
            Assert.Null(disk.Read("/api/agent-image/mimi/avatar?v=1"));
            disk.Write("/api/agent-image/mimi/avatar?v=1", [1, 2, 3]);
            Assert.Equal([1, 2, 3], disk.Read("/api/agent-image/mimi/avatar?v=1"));
            // A new version is a new file: the old one is not served for it.
            Assert.Null(disk.Read("/api/agent-image/mimi/avatar?v=2"));
            // The same path at another width is another entry.
            Assert.Null(disk.Read("/api/agent-image/mimi/avatar?v=1&w=512"));
            disk.Clear();
            Assert.Null(disk.Read("/api/agent-image/mimi/avatar?v=1"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void The_disk_cache_drops_the_oldest_files_over_its_budget()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"mimi-images-{Guid.NewGuid():N}");
        try
        {
            var disk = new ImageDiskCache(folder, capacityBytes: 10);
            disk.Write("old", new byte[8]);
            var old = disk.PathFor("old");
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddMinutes(-5));
            disk.Write("new", new byte[8]);
            Assert.False(File.Exists(old));
            Assert.NotNull(disk.Read("new"));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("/api/agent-image/mimi/avatar?v=12", true)]
    [InlineData("/api/agent-image/mimi/avatar?v=12&w=256", true)]
    [InlineData("/api/files/9f7f", true)]
    [InlineData("/api/files/9f7f?w=512", true)]
    [InlineData("/api/gallery/mimi/3", false)]
    [InlineData("/api/sprite/mimi/happy?w=256", false)]
    [InlineData("/api/agent-image/mimi/avatar?v=", false)]
    public void Only_pictures_whose_address_changes_with_them_go_to_disk(string path, bool cached) =>
        Assert.Equal(cached, ImageDiskCache.Cacheable(path));

    [Fact]
    public void The_same_path_on_two_servers_is_two_pictures_and_a_read_keeps_a_file_young()
    {
        Assert.NotEqual(ImageDiskCache.KeyFor("http://127.0.0.1:8787", "/api/files/a"), ImageDiskCache.KeyFor("https://cloud.example", "/api/files/a"));
        var folder = Path.Combine(Path.GetTempPath(), $"mimi-images-{Guid.NewGuid():N}");
        try
        {
            var disk = new ImageDiskCache(folder, capacityBytes: 20);
            disk.Write("first", new byte[8]);
            disk.Write("second", new byte[8]);
            File.SetLastWriteTimeUtc(disk.PathFor("first"), DateTime.UtcNow.AddMinutes(-10));
            File.SetLastWriteTimeUtc(disk.PathFor("second"), DateTime.UtcNow.AddMinutes(-5));
            Assert.NotNull(disk.Read("first")); // looked at now: no longer the oldest
            disk.Write("third", new byte[8]);
            Assert.True(File.Exists(disk.PathFor("first")));
            Assert.False(File.Exists(disk.PathFor("second")));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
    }
}
