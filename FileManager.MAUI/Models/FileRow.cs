using CommunityToolkit.Mvvm.ComponentModel;
using FileManager.Service;

namespace FileManager.Maui.Models;

public sealed class FileRow : ObservableObject
{
    private bool _isDropTarget;
    private bool _isSelecting;
    private bool _isSelected;

    public FileRow(FileEntry entry, bool isPinned = false)
    {
        Entry = entry;
        IsFile = entry.Kind == FileEntryKind.File;
        IsPinned = isPinned && !IsFile;
        Details = IsPinned
            ? "固定收件箱 · 其他应用保存的文件"
            : IsFile
            ? $"{FormatSize(entry.Size ?? 0)} · {entry.ModifiedAt.ToLocalTime():yyyy-MM-dd HH:mm}"
            : $"文件夹 · {entry.ModifiedAt.ToLocalTime():yyyy-MM-dd HH:mm}";
    }

    public FileEntry Entry { get; }

    public string Name => Entry.Name;

    public string Details { get; }

    public string CompactDetails => IsFile
        ? FormatSize(Entry.Size ?? 0)
        : IsPinned
            ? "固定"
            : "文件夹";

    public bool IsFile { get; }

    public bool IsDirectory => !IsFile;

    public bool IsPinned { get; }

    public string IconSource => IsFile
        ? "icon_file_tile.svg"
        : IsPinned
            ? "icon_inbox_tile.svg"
            : "icon_folder_tile.svg";

    public bool IsDropTarget
    {
        get => _isDropTarget;
        set => SetProperty(ref _isDropTarget, value);
    }

    public bool IsSelecting
    {
        get => _isSelecting;
        set => SetProperty(ref _isSelecting, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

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
