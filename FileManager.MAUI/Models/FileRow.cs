using FileManager.Service;

namespace FileManager.Maui.Models;

public sealed class FileRow
{
    public FileRow(FileEntry entry)
    {
        Entry = entry;
        IsFile = entry.Kind == FileEntryKind.File;
        Icon = IsFile ? "▤" : "▰";
        Details = IsFile
            ? $"{FormatSize(entry.Size ?? 0)} · {entry.ModifiedAt.ToLocalTime():yyyy-MM-dd HH:mm}"
            : $"文件夹 · {entry.ModifiedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
    }

    public FileEntry Entry { get; }

    public string Name => Entry.Name;

    public string Details { get; }

    public string Icon { get; }

    public bool IsFile { get; }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        var size = (double)bytes;
        var unit = 0;

        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{bytes} {units[unit]}"
            : $"{size:0.#} {units[unit]}";
    }
}
