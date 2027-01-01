using System.IO;
using System.Text.Json;
using FolderThemeStudio.Core.Covers;
using Xunit;

namespace FolderThemeStudio.Core.Tests;

public sealed class FolderCoverCacheTests
{
    [Fact]
    public async Task LocalCoverCachesOnlyCoverDataAndRecoversFromCorruption()
    {
        var root = Path.Combine(Path.GetTempPath(), "fts-cover-" + Guid.NewGuid().ToString("N"));
        var folder = Directory.CreateDirectory(Path.Combine(root, "Project")).FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(folder, "sample.csproj"), "Contents are not read");
            var cacheRoot = Path.Combine(root, "cache");
            var cache = new FolderCoverCache(cacheRoot);
            var first = await cache.LoadAsync(folder);
            Assert.Equal("project", first.FolderType);
            Assert.Equal(192, first.Image.PixelWidth);
            Assert.False(first.CacheHit);
            Assert.True((await cache.LoadAsync(folder)).CacheHit);
            Assert.Single(Directory.EnumerateFileSystemEntries(folder));
            var cacheFolder = Assert.Single(Directory.EnumerateDirectories(cacheRoot),
                d => File.Exists(Path.Combine(d, "meta.json")));
            var template = Path.GetDirectoryName(Assert.Single(Directory.EnumerateFiles(cacheRoot,
                "cover_192.png", SearchOption.AllDirectories)))!;
            using var meta = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(cacheFolder, "meta.json")));
            Assert.False(meta.RootElement.TryGetProperty("snapshot", out _));
            Assert.Single(Directory.EnumerateFiles(cacheFolder));
            var sibling = Directory.CreateDirectory(Path.Combine(root, "OtherProject")).FullName;
            await File.WriteAllTextAsync(Path.Combine(sibling, "second.csproj"), "");
            var png = Path.Combine(template, "cover_192.png");
            File.SetLastWriteTimeUtc(png, DateTime.UtcNow.AddHours(-2));
            var original = File.GetLastWriteTimeUtc(png);
            Assert.Equal("project", (await cache.LoadAsync(sibling)).FolderType);
            Assert.Equal(original, File.GetLastWriteTimeUtc(png));
            Assert.Equal(3, Directory.EnumerateFiles(cacheRoot, "*.png", SearchOption.AllDirectories).Count());
            Assert.Equal(2, Directory.EnumerateFiles(cacheRoot, "meta.json", SearchOption.AllDirectories).Count());
            await File.WriteAllTextAsync(png, "invalid");
            Assert.False((await cache.LoadAsync(folder)).CacheHit);
            Assert.False((await cache.LoadAsync(folder, refresh: true)).CacheHit);
            File.Delete(Path.Combine(folder, "sample.csproj"));
            await File.WriteAllTextAsync(Path.Combine(folder, "photo.png"), "No photo decoding");
            Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal("image", (await cache.LoadAsync(folder)).FolderType);
            var mediaDirectory = Environment.GetEnvironmentVariable("FTS_RELEASE_COVER_ASSETS");
            if (!string.IsNullOrWhiteSpace(mediaDirectory))
            {
                foreach (var (type, name) in new[] { ("image", "photo.png"), ("project", "demo.csproj"),
                             ("documents", "report.pdf"), ("downloads", "archive.zip"),
                             ("media", "song.flac"), ("generic", "sample.data") })
                {
                    var sample = Directory.CreateDirectory(Path.Combine(root, type == "downloads" ? "Downloads" : type));
                    await File.WriteAllTextAsync(Path.Combine(sample.FullName, name), "");
                    var preview = await cache.LoadAsync(sample.FullName);
                    Assert.Equal(type, preview.FolderType);
                    File.Copy(Path.Combine(Path.GetDirectoryName(template)!, type, "cover_384.png"), Path.Combine(mediaDirectory, type + ".png"), true);
                }
            }
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.LoadAsync(folder, token: canceled.Token));
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
