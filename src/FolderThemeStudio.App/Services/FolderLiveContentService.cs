using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;

namespace FolderThemeStudio.App.Services;

public sealed record RecentFolderFile(string Name, string Path, DateTime LastWriteTimeUtc)
{
    public string Modified
    {
        get
        {
            var local = LastWriteTimeUtc.ToLocalTime();
            return local.ToString(local.Date == DateTime.Today ? "HH:mm" : "yyyy-MM-dd");
        }
    }
}
public sealed record FolderDropTarget(string Name, string Path);
public sealed record FolderLiveContent(IReadOnlyList<RecentFolderFile> RecentFiles, IReadOnlyList<FolderDropTarget> DropTargets,
    FolderInfoSummary? Info = null);
public sealed record FolderDropResult(int MovedCount, IReadOnlyList<string> Errors);

public sealed class FolderLiveContentService(int maxEntries = 1024, TimeSpan? timeBudget = null)
{
    private const int RecentLimit = 3, ChildLimit = 8;
    private const FileAttributes Unavailable = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000;

    // One streaming pass. Read directory metadata only, retaining at most
    // three files and eight children, even for a very large download folder.
    public FolderLiveContent Read(string folderPath, CancellationToken token = default, bool includeTargets = true)
    {
        token.ThrowIfCancellationRequested();
        var timer = Stopwatch.StartNew();
        var budget = timeBudget ?? TimeSpan.FromMilliseconds(100);
        try
        {
            var root = Path.GetFullPath(folderPath);
            if (root.StartsWith(@"\\", StringComparison.Ordinal) ||
                (File.GetAttributes(root) & (Unavailable | FileAttributes.Directory)) != FileAttributes.Directory)
                return new([], []);
            var recent = new List<RecentFolderFile>(RecentLimit + 1);
            var targets = new List<FolderDropTarget>(includeTargets ? ChildLimit + 2 : 0);
            if (includeTargets) targets.Add(new FolderDropTarget("此文件夹", root));
            int files = 0, folders = 0, visited = 0;
            long bytes = 0;
            bool partial = false;
            var comparer = StringComparer.CurrentCultureIgnoreCase;

            // Count hidden entries towards the budget too. FileSystemEntry exposes
            // the name as a span and the timestamps/length without extra stat calls.
            bool Inspect(ref FileSystemEntry entry)
            {
                token.ThrowIfCancellationRequested();
                if (++visited > maxEntries || timer.Elapsed >= budget) return false;
                if ((entry.Attributes & (FileAttributes.Hidden | FileAttributes.System | Unavailable)) != 0)
                    return true;
                if (entry.IsDirectory)
                {
                    folders++;
                    if (!includeTargets) return true;
                    var name = entry.FileName.ToString();
                    var i = targets.Count;
                    while (i > 1 && comparer.Compare(name, targets[i - 1].Name) < 0) i--;
                    if (i <= ChildLimit)
                    {
                        targets.Insert(i, new FolderDropTarget(name, entry.ToFullPath()));
                        if (targets.Count > ChildLimit + 1) targets.RemoveAt(ChildLimit + 1);
                    }
                }
                else
                {
                    files++;
                    bytes += entry.Length;
                    var date = entry.LastWriteTimeUtc.UtcDateTime;
                    var i = recent.Count;
                    while (i > 0 && date > recent[i - 1].LastWriteTimeUtc) i--;
                    if (i < RecentLimit)
                    {
                        recent.Insert(i, new RecentFolderFile(entry.FileName.ToString(), entry.ToFullPath(), date));
                        if (recent.Count > RecentLimit) recent.RemoveAt(RecentLimit);
                    }
                }
                return true;
            }

            var options = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            foreach (var withinBudget in new FileSystemEnumerable<bool>(root, Inspect, options))
            {
                if (!withinBudget) { partial = true; break; }
            }
            token.ThrowIfCancellationRequested();
            return new(recent, targets, new(files, folders, bytes, partial));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                   or ArgumentException or NotSupportedException)
        {
            return new([], []);
        }
    }
}

public sealed class FolderDropService
{
    public FolderDropResult Move(IReadOnlyList<string> sourcePaths, string rootPath, string destinationPath)
    {
        ArgumentNullException.ThrowIfNull(sourcePaths);
        var errors = new List<string>();
        int moved = 0;
        string root;
        string destination;
        try
        {
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
            destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationPath));
            var isRoot = string.Equals(root, destination, StringComparison.OrdinalIgnoreCase);
            var isDirectChild = string.Equals(Path.GetDirectoryName(destination), root, StringComparison.OrdinalIgnoreCase);
            if ((!isRoot && !isDirectChild) || !Directory.Exists(root) || !Directory.Exists(destination) ||
                (new DirectoryInfo(root).Attributes & FileAttributes.ReparsePoint) != 0 ||
                (new DirectoryInfo(destination).Attributes & FileAttributes.ReparsePoint) != 0)
                return new(0, ["目标必须是当前文件夹或其直属子文件夹。"]);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new(0, [exception.Message]);
        }

        foreach (var sourcePath in sourcePaths)
        {
            try
            {
                var source = Path.GetFullPath(sourcePath);
                if (!File.Exists(source) || (new FileInfo(source).Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    errors.Add($"仅支持移动普通文件：{Path.GetFileName(source)}");
                    continue;
                }
                var target = Path.Combine(destination, Path.GetFileName(source));
                if (File.Exists(target) || Directory.Exists(target))
                {
                    errors.Add($"目标已有同名项目：{Path.GetFileName(source)}");
                    continue;
                }
                File.Move(source, target);
                moved++;
            }
            catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or System.Security.SecurityException)
            {
                errors.Add($"{Path.GetFileName(sourcePath)}：{exception.Message}");
            }
        }
        return new(moved, errors);
    }
}
