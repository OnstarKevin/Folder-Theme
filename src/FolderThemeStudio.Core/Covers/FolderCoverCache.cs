using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FolderThemeStudio.Core.Covers;

public sealed record CoverPreview(BitmapSource Image, string FolderType, bool CacheHit);

public sealed class FolderCoverCache(string? cacheDirectory = null)
{
    private const int FormatVersion = 3;
    private const int SampleLimit = 512;
    private static readonly int[] Sizes = [96, 192, 384];
    private static readonly SemaphoreSlim Jobs = new(1);
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private static readonly FileAttributes Skip = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000;
    private readonly string root = cacheDirectory ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FolderTheme", "cache");

    // Keep only cover metadata. No per-folder configuration or recent-file index is created.
    private sealed record Metadata(string FolderPath, string FolderHash, string FolderType, string CoverTemplate,
        DateTimeOffset CreatedAt, int Version, string SourceSignature, DateTime FolderStamp);

    public async Task<CoverPreview> LoadAsync(string folder, bool refresh = false, CancellationToken token = default)
    {
        await Jobs.WaitAsync(token).ConfigureAwait(false);
        try { return await Task.Run(() => LoadCoreAsync(folder, refresh, token), token).ConfigureAwait(false); }
        finally { Jobs.Release(); }
    }

    private async Task<CoverPreview> LoadCoreAsync(string folder, bool refresh, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        ValidateLocalFolder(folder);
        var stamp = Directory.GetLastWriteTimeUtc(folder);
        var hash = Hash(folder.ToUpperInvariant());
        var directory = Path.Combine(root, hash);
        var metaFile = Path.Combine(directory, "meta.json");
        if (!refresh)
        {
            try
            {
                if (File.Exists(metaFile) && new FileInfo(metaFile).Length <= 8192)
                {
                    var meta = JsonSerializer.Deserialize<Metadata>(await File.ReadAllTextAsync(metaFile, token), Json);
                    if (meta is { Version: FormatVersion } && meta.FolderHash == hash && meta.FolderStamp == stamp &&
                        string.Equals(meta.FolderPath, folder, StringComparison.OrdinalIgnoreCase) &&
                        meta.FolderType is "project" or "downloads" or "image" or "media" or "documents" or "generic")
                    {
                        // Only known types may be used as directory names. A damaged
                        // shared bitmap doesn't invalidate the folder classification.
                        var hit = ReadTemplate(meta.FolderType);
                        if (hit is not null) return new CoverPreview(hit, meta.FolderType, true);
                        return new CoverPreview(await BuildTemplateAsync(meta.FolderType, token), meta.FolderType, false);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            { /* Reclassify after damaged metadata. */ }
        }

        var type = Classify(folder, token);
        token.ThrowIfCancellationRequested();
        // The six drawings depend solely on type and renderer version. Store
        // three PNGs per type, not three per visited folder.
        var image = (refresh ? null : ReadTemplate(type)) ?? await BuildTemplateAsync(type, token);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(directory);
        var metadata = new Metadata(folder, hash, type, type, DateTimeOffset.UtcNow, FormatVersion,
            Hash(stamp.Ticks + ":" + type), stamp);
        var temporary = metaFile + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(metadata, Json), token);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, metaFile, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return new CoverPreview(image, type, false);
    }

    private string TemplateDirectory(string type) => Path.Combine(root, $"templates-v{FormatVersion}", type);

    private BitmapSource? ReadTemplate(string type)
    {
        var directory = TemplateDirectory(type);
        try
        {
            if (!Directory.Exists(directory)) return null;
            foreach (var size in Sizes)
                if (!HasCoverHeader(CoverFile(directory, size), size)) return null;
            return Decode(CoverFile(directory, 192));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException
                                      or FileFormatException or ArgumentException)
        {
            return null;
        }
    }

    private async Task<BitmapSource> BuildTemplateAsync(string type, CancellationToken token)
    {
        var directory = TemplateDirectory(type);
        Directory.CreateDirectory(directory);
        await RenderAsync(directory, type, token);
        token.ThrowIfCancellationRequested();
        return Decode(CoverFile(directory, 192));
    }

    private static void ValidateLocalFolder(string folder)
    {
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || GetDriveType(Path.GetPathRoot(folder)!) == 4)
            throw new IOException("请选择本地文件夹。");
        for (var parent = new DirectoryInfo(folder); parent is not null; parent = parent.Parent)
        {
            var attributes = File.GetAttributes(parent.FullName);
            if ((attributes & FileAttributes.Directory) == 0 || (attributes & Skip) != 0)
                throw new IOException("此文件夹为链接、离线目录或云占位目录。");
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern uint GetDriveType(string rootPath);

    private static string Classify(string folder, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var count = 0;
        var photos = 0;
        var documents = 0;
        var media = 0;
        var project = false;
        var options = new EnumerationOptions { AttributesToSkip = Skip, IgnoreInaccessible = true };
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (++count > SampleLimit || clock.ElapsedMilliseconds > 400) break;
            var name = entry.Name.ToLowerInvariant();
            var ext = entry.Extension.ToLowerInvariant();
            if (name is ".git" or "package.json" or "cargo.toml" or "pyproject.toml" or "go.mod" ||
                ext is ".sln" or ".slnx" or ".csproj") project = true;
            if (entry is DirectoryInfo) continue;
            if (ext is ".png" or ".jpg" or ".jpeg" or ".heic" or ".webp" or ".gif") photos++;
            if (ext is ".pdf" or ".md" or ".txt" or ".docx" or ".pptx" or ".xlsx") documents++;
            if (ext is ".mp4" or ".mp3" or ".mov" or ".mkv" or ".flac" or ".wav") media++;
        }
        if (project) return "project";
        if (Path.GetFileName(folder).Equals("Downloads", StringComparison.OrdinalIgnoreCase)) return "downloads";
        var maximum = Math.Max(photos, Math.Max(documents, media));
        return maximum == 0 ? "generic" : photos == maximum ? "image" : media == maximum ? "media" : "documents";
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static string CoverFile(string directory, int size) => Path.Combine(directory, $"cover_{size}.png");

    private static bool HasCoverHeader(string path, int size)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 24 or > 1024 * 1024) return false;
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        return header[..8].SequenceEqual(new byte[] {137,80,78,71,13,10,26,10}) &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]) == size &&
            System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]) == size;
    }

    private static BitmapSource Decode(string path)
    {
        using var stream = File.OpenRead(path);
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.DecodePixelWidth = 192;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.EndInit();
        image.Freeze();
        return image;
    }

    private static Task RenderAsync(string directory, string type, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var size in Sizes)
                {
                    token.ThrowIfCancellationRequested();
                    var bitmap = DrawCover(type, size);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    var file = CoverFile(directory, size);
                    var temporary = file + ".tmp";
                    try
                    {
                        using (var stream = File.Create(temporary)) encoder.Save(stream);
                        token.ThrowIfCancellationRequested();
                        File.Move(temporary, file, overwrite: true);
                    }
                    finally { File.Delete(temporary); }
                }
                completion.TrySetResult();
            }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception e) { completion.TrySetException(e); }
        }) { IsBackground = true, Name = "Folder Theme cover rendering", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    private static BitmapSource DrawCover(string type, int size)
    {
        var (accent, deep, glyph) = type switch
        {
            "image" => ("#74D3BB", "#176F68", "M31,63 L42,48 51,58 58,50 68,63 M59,44 A3,3 0 1 0 65,44 A3,3 0 1 0 59,44"),
            "project" => ("#A99CF2", "#5143A5", "M41,47 L32,55 41,63 M55,47 L64,55 55,63 M51,43 L45,67"),
            "documents" => ("#83BCF4", "#2664A8", "M35,43 H61 V67 H35 Z M41,50 H55 M41,55 H55 M41,60 H52"),
            "downloads" => ("#F7BD79", "#A65C21", "M48,42 V60 M40,53 L48,61 56,53 M36,64 V69 H60 V64"),
            "media" => ("#EC9FBE", "#9B3F70", "M42,44 L61,55 42,66 Z"),
            _ => ("#97A9CE", "#43577D", "M36,49 H60 M36,56 H60 M36,63 H53")
        };
        static Color ColorOf(string hex) => (Color)ColorConverter.ConvertFromString(hex);
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 96d, size / 96d));
            var color = ColorOf(accent);
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(45, color.R, color.G, color.B)),
                null, new Rect(0, 0, 96, 96), 15, 15);
            var folder = new LinearGradientBrush(color, ColorOf(deep), 75);
            dc.DrawRoundedRectangle(folder, null, new Rect(12, 22, 36, 20), 6, 6);
            dc.DrawRoundedRectangle(folder, null, new Rect(12, 31, 72, 49), 8, 8);
            var pen = new Pen(Brushes.White, 2.8) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, Geometry.Parse(glyph));
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }
}
