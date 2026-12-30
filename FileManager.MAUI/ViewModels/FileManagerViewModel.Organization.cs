using CommunityToolkit.Mvvm.Input;
using FileManager.Maui.Models;
using FileManager.Service;

namespace FileManager.Maui.ViewModels;

public partial class FileManagerViewModel
{
    private bool _isSelectionMode;
    private int _selectedCount;
    private bool _isRenameOverlayVisible;
    private string _renameName = string.Empty;
    private string _renameErrorMessage = string.Empty;
    private bool _isRenameErrorVisible;
    private bool _isInfoOverlayVisible;
    private string _infoTitle = string.Empty;
    private string _infoText = string.Empty;
    private string _infoPartialMessage = string.Empty;

    public bool IsSelectionMode
    {
        get => _isSelectionMode;
        private set
        {
            if (SetProperty(ref _isSelectionMode, value))
            {
                OnPropertyChanged(nameof(SelectionTitle));
                OnPropertyChanged(nameof(CanCompressSelection));
                OnPropertyChanged(nameof(CanActOnSelection));
                OnPropertyChanged(nameof(ModeTitle));
            }
        }
    }

    public int SelectedCount
    {
        get => _selectedCount;
        private set
        {
            if (SetProperty(ref _selectedCount, value))
            {
                OnPropertyChanged(nameof(SelectionTitle));
                OnPropertyChanged(nameof(CanCompressSelection));
                OnPropertyChanged(nameof(CanActOnSelection));
                OnPropertyChanged(nameof(ModeTitle));
            }
        }
    }

    public string SelectionTitle => $"已选择 {SelectedCount} 项";

    public bool CanCompressSelection => IsSelectionMode && SelectedCount > 0 && !IsBusy;

    public bool CanActOnSelection => CanCompressSelection;

    public bool IsArchiveActionVisible =>
        IsItemActionsVisible &&
        _activeItem?.IsFile == true &&
        LocalFileService.CanExtractArchive(_activeItem.Name);

    public bool IsRenameOverlayVisible
    {
        get => _isRenameOverlayVisible;
        private set => SetProperty(ref _isRenameOverlayVisible, value);
    }

    public string RenameName
    {
        get => _renameName;
        set
        {
            if (SetProperty(ref _renameName, value))
            {
                OnPropertyChanged(nameof(RenameExtensionNotice));
            }
        }
    }

    public string RenameExtensionNotice
    {
        get
        {
            if (_activeItem?.IsFile != true)
            {
                return string.Empty;
            }

            var oldExtension = Path.GetExtension(_activeItem.Name);
            var newExtension = Path.GetExtension(RenameName.Trim());
            return string.Equals(oldExtension, newExtension, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : $"扩展名将从“{oldExtension}”改为“{newExtension}”，文件打开方式可能改变。";
        }
    }

    public string RenameErrorMessage
    {
        get => _renameErrorMessage;
        private set => SetProperty(ref _renameErrorMessage, value);
    }

    public bool IsRenameErrorVisible
    {
        get => _isRenameErrorVisible;
        private set => SetProperty(ref _isRenameErrorVisible, value);
    }

    public bool IsInfoOverlayVisible
    {
        get => _isInfoOverlayVisible;
        private set => SetProperty(ref _isInfoOverlayVisible, value);
    }

    public string InfoTitle
    {
        get => _infoTitle;
        private set => SetProperty(ref _infoTitle, value);
    }

    public string InfoText
    {
        get => _infoText;
        private set => SetProperty(ref _infoText, value);
    }

    public string InfoPartialMessage
    {
        get => _infoPartialMessage;
        private set => SetProperty(ref _infoPartialMessage, value);
    }

    [RelayCommand]
    private void BeginSelection()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;
        if (item is null || item.IsPinned)
        {
            return;
        }

        EnterSelectionMode(item, selectAll: false);
    }

    [RelayCommand]
    private void BeginHeaderSelection()
    {
        IsHeaderMenuVisible = false;
        EnterSelectionMode(initialItem: null, selectAll: false);
    }

    [RelayCommand]
    private void SelectAllFromHeader()
    {
        IsHeaderMenuVisible = false;
        EnterSelectionMode(initialItem: null, selectAll: true);
    }

    private void EnterSelectionMode(FileRow? initialItem, bool selectAll)
    {
        if (Entries.All(row => row.IsPinned))
        {
            ShowToast("当前文件夹没有可选择项目。");
            NotifyInteractionStateChanged();
            return;
        }

        EndSelectionMode();
        IsSelectionMode = true;
        foreach (var row in Entries.Where(row => !row.IsPinned))
        {
            row.IsSelecting = true;
        }

        if (initialItem is not null)
        {
            SetRowSelected(initialItem, true);
        }
        else if (selectAll)
        {
            foreach (var row in VisibleEntries.Where(row => !row.IsPinned))
            {
                SetRowSelected(row, true);
            }
        }

        NotifyInteractionStateChanged();
    }

    public void SetRowSelected(FileRow row, bool selected)
    {
        if (!IsSelectionMode || row.IsPinned)
        {
            row.IsSelected = false;
            return;
        }

        row.IsSelected = selected;
        SelectedCount = Entries.Count(item => item.IsSelected);
    }

    [RelayCommand]
    private void SelectAllVisible()
    {
        if (!IsSelectionMode)
        {
            return;
        }

        var select = VisibleEntries.Any(row => !row.IsPinned && !row.IsSelected);
        foreach (var row in VisibleEntries.Where(row => !row.IsPinned))
        {
            SetRowSelected(row, select);
        }
    }

    [RelayCommand]
    private void CancelSelection()
    {
        EndSelectionMode();
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private async Task CompressSelectionAsync()
    {
        var paths = Entries
            .Where(row => row.IsSelected && !row.IsPinned)
            .Select(row => row.Entry.RelativePath)
            .ToArray();
        if (paths.Length == 0)
        {
            return;
        }

        var result = await RunOperationWithProgressAsync(
            "正在准备压缩…",
            (progress, token) => _service.CompressAsync(paths, progress, token));
        if (result is not null)
        {
            EndSelectionMode();
            ShowToast($"已创建“{result.Name}”");
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private void MoveSelection()
    {
        var items = SelectedRows();
        if (items.Count == 0)
        {
            return;
        }

        EndSelectionMode();
        _movingItems = items;
        _returnDirectory = _currentDirectory;
        IsChoosingDestination = true;
        HideError();
        NotifyNavigationStateChanged();
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CopySelection()
    {
        var items = SelectedRows();
        if (items.Count == 0)
        {
            return;
        }

        _clipboardItems = items.Select(item => item.Entry).ToList();
        EndSelectionMode();
        OnPropertyChanged(nameof(CanPaste));
        NotifyInteractionStateChanged();
        ShowToast($"已复制 {items.Count} 个项目，可在目标文件夹长按空白处粘贴");
    }

    [RelayCommand]
    private void RequestDeleteSelection()
    {
        var items = SelectedRows();
        if (items.Count == 0)
        {
            return;
        }

        _pendingDeleteItems = items;
        DeleteName = $"已选择的 {items.Count} 个项目";
        DeleteMessage = items.Any(item => item.IsDirectory)
            ? "将同时删除文件夹内的全部内容，且无法恢复。"
            : "删除后无法恢复。";
        IsDeleteOverlayVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private async Task CompressActiveItemAsync()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;
        if (item is null || item.IsPinned)
        {
            return;
        }

        var result = await RunOperationWithProgressAsync(
            "正在准备压缩…",
            (progress, token) => _service.CompressAsync(
                new[] { item.Entry.RelativePath },
                progress,
                token));
        if (result is not null)
        {
            ShowToast($"已创建“{result.Name}”");
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private async Task ExtractActiveItemAsync()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;
        if (item is null || !item.IsFile)
        {
            return;
        }

        var result = await RunOperationWithProgressAsync(
            "正在读取压缩包…",
            (progress, token) => _service.ExtractAsync(
                item.Entry.RelativePath,
                progress,
                token));
        if (result is not null)
        {
            ShowToast($"已解压到“{result.Name}”");
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private void RequestRenameActiveItem()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = item;
        if (item is null || item.IsPinned)
        {
            _activeItem = null;
            return;
        }

        RenameName = item.Name;
        RenameErrorMessage = string.Empty;
        IsRenameErrorVisible = false;
        IsRenameOverlayVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CancelRename()
    {
        IsRenameOverlayVisible = false;
        IsRenameErrorVisible = false;
        RenameErrorMessage = string.Empty;
        _activeItem = null;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private async Task ConfirmRenameAsync()
    {
        var item = _activeItem;
        if (IsBusy || item is null)
        {
            return;
        }

        IsRenameErrorVisible = false;
        RenameErrorMessage = string.Empty;
        if (string.Equals(RenameName, item.Name, StringComparison.Ordinal))
        {
            CancelRename();
            return;
        }

        SetBusy(true, "正在重命名…");
        var renamed = false;
        try
        {
            await _service.RenameAsync(
                item.Entry.RelativePath,
                RenameName,
                _lifetimeCancellation.Token);
            renamed = true;
            IsRenameOverlayVisible = false;
            _activeItem = null;
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileOperationException exception)
        {
            RenameErrorMessage = GetFriendlyMessage(exception);
            IsRenameErrorVisible = true;
        }
        catch
        {
            RenameErrorMessage = "无法重命名，请检查名称后重试。";
            IsRenameErrorVisible = true;
        }
        finally
        {
            SetBusy(false);
            NotifyInteractionStateChanged();
        }

        if (renamed)
        {
            InvalidateClipboardIfInside(item.Entry.RelativePath);
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private async Task ShowInfoActiveItemAsync()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;
        if (item is null)
        {
            return;
        }

        FileInfoSnapshot? info = null;
        SetBusy(true, "正在读取文件信息…");
        try
        {
            info = await _service.GetInfoAsync(
                item.Entry.RelativePath,
                _lifetimeCancellation.Token);
        }
        catch (FileOperationException exception)
        {
            ShowError(GetFriendlyMessage(exception));
        }
        catch
        {
            ShowError("无法读取文件信息，请稍后重试。");
        }
        finally
        {
            SetBusy(false);
        }

        if (info is null)
        {
            return;
        }

        InfoTitle = info.Name;
        var lines = new List<string>
        {
            $"位置：/{info.RelativePath}",
            $"类型：{(info.Kind == FileEntryKind.Directory ? "文件夹" : "文件")}",
            $"大小：{FormatSize(info.Size)}",
            $"创建时间：{info.CreatedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}",
            $"修改时间：{info.ModifiedAt.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
        };
        if (info.Kind == FileEntryKind.Directory)
        {
            lines.Add($"包含内容：{info.FileCount} 个文件，{info.FolderCount} 个文件夹");
        }

        InfoText = string.Join("\n", lines);
        InfoPartialMessage = info.IsPartial
            ? "部分内容无法读取，以上为可读取部分。"
            : string.Empty;
        IsInfoOverlayVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CloseInfo()
    {
        IsInfoOverlayVisible = false;
        NotifyInteractionStateChanged();
    }

    private async Task<FileEntry?> RunOperationWithProgressAsync(
        string message,
        Func<IProgress<FileOperationProgress>, CancellationToken, Task<FileEntry>> operation)
    {
        FileEntry? result = null;
        var succeeded = await RunOperationAsync(
            message,
            async token =>
            {
                var progress = new Progress<FileOperationProgress>(update =>
                {
                    MainThread.BeginInvokeOnMainThread(() => BusyMessage = update.Message);
                });
                result = await operation(progress, token);
            });
        return succeeded ? result : null;
    }

    private List<FileRow> SelectedRows() => Entries
        .Where(row => row.IsSelected && !row.IsPinned)
        .ToList();

    private Task DeleteItemsAsync(
        IReadOnlyList<FileRow> items,
        CancellationToken cancellationToken)
    {
        var progress = new Progress<FileOperationProgress>(update =>
        {
            MainThread.BeginInvokeOnMainThread(() => BusyMessage = update.Message);
        });
        return _service.DeleteManyAsync(
            items.Select(item => item.Entry.RelativePath).ToArray(),
            progress,
            cancellationToken);
    }

    private void EndSelectionMode()
    {
        foreach (var row in Entries)
        {
            row.IsSelecting = false;
            row.IsSelected = false;
        }

        IsSelectionMode = false;
        SelectedCount = 0;
    }

    private static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{value:0.#} {units[unit]}";
    }
}
