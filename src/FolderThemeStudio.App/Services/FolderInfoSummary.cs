using System.Globalization;

namespace FolderThemeStudio.App.Services;

/// <summary>Visible items at one level only. Size excludes all child folder contents.</summary>
public sealed record FolderInfoSummary(int FileCount, int FolderCount, long SizeBytes, bool ContentsPartial)
{
    private static readonly string[] Units = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];

    public static string FormatSize(long bytes)
    {
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < Units.Length - 1) { size /= 1024; unit++; }
        return $"{size.ToString(unit == 0 ? "0" : "0.#", CultureInfo.CurrentUICulture)} {Units[unit]}";
    }
}
