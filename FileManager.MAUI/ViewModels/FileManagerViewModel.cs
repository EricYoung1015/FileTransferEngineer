using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileManager.Maui.Models;
using FileManager.Maui.Services;
using FileManager.Service;

namespace FileManager.Maui.ViewModels;

public partial class FileManagerViewModel : ObservableObject
{
    private readonly LocalFileService _service;
    private readonly IncomingImportTracker _incomingImports;
    private readonly FileChangeNotifier _fileChanges;
    private readonly IExternalFileOpener _externalFileOpener;
    private readonly IFilePreviewNavigator _previewNavigator;
    private CancellationTokenSource _lifetimeCancellation = new();
    private CancellationTokenSource? _toastCancellation;
    private CancellationTokenSource? _externalRefreshCancellation;
    private CancellationTokenSource? _operationCancellation;
    private bool _isOperationRunning;
    private bool _isPreviewOpening;
    private DateTimeOffset _navigationNotBefore;
    private string _currentDirectory = string.Empty;
    private string _returnDirectory = string.Empty;
    private FileRow? _activeItem;
    private List<FileRow> _movingItems = [];
    private List<FileEntry> _clipboardItems = [];
    private List<FileRow> _pendingDeleteItems = [];
    private ObservableCollection<FileRow> _entries = [];
    private ObservableCollection<FileRow> _visibleEntries = [];
    private string _searchText = string.Empty;
    private bool _isBusy;
    private string _busyMessage = string.Empty;
    private bool _isErrorVisible;
    private string _errorMessage = string.Empty;
    private bool _isChoosingDestination;
    private bool _isHeaderMenuVisible;
    private bool _isItemActionsVisible;
    private bool _isBackgroundActionsVisible;
    private string _actionTitle = string.Empty;
    private string _actionSubtitle = string.Empty;
    private bool _isDeleteOverlayVisible;
    private string _deleteName = string.Empty;
    private string _deleteMessage = string.Empty;
    private bool _isNewFolderVisible;
    private string _newFolderName = string.Empty;
    private string _newFolderErrorMessage = string.Empty;
    private bool _isNewFolderErrorVisible;
    private bool _isToastVisible;
    private string _toastMessage = string.Empty;
    private double _listFooterHeight;
    private bool _isPreviewOverlayVisible;
    private string _previewTitle = string.Empty;
    private bool _isTextPreviewVisible;
    private string _previewText = string.Empty;
    private bool _isImagePreviewVisible;
    private ImageSource? _previewImageSource;
    private bool _isUnsupportedPreviewVisible;
    private string _unsupportedPreviewMessage = string.Empty;
    private bool _isTruncatedMessageVisible;
    private bool _isActive;

    public FileManagerViewModel(
        LocalFileService service,
        IncomingImportTracker incomingImports,
        FileChangeNotifier fileChanges,
        IExternalFileOpener externalFileOpener,
        IFilePreviewNavigator previewNavigator)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(incomingImports);
        ArgumentNullException.ThrowIfNull(fileChanges);
        ArgumentNullException.ThrowIfNull(externalFileOpener);
        ArgumentNullException.ThrowIfNull(previewNavigator);
        _service = service;
        _incomingImports = incomingImports;
        _fileChanges = fileChanges;
        _externalFileOpener = externalFileOpener;
        _previewNavigator = previewNavigator;
        _incomingImports.Changed += OnIncomingImportsChanged;
        _fileChanges.Changed += OnFilesChanged;
    }

    public ObservableCollection<FileRow> Entries
    {
        get => _entries;
        set => SetProperty(ref _entries, value);
    }

    public ObservableCollection<FileRow> VisibleEntries
    {
        get => _visibleEntries;
        set => SetProperty(ref _visibleEntries, value);
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                EndSelectionMode();
                ApplyFilter();
                NotifyInteractionStateChanged();
            }
        }
    }

    public string EmptyTitle => string.IsNullOrWhiteSpace(SearchText)
        ? "当前文件夹为空"
        : "没有匹配的项目";

    public string EmptyHint => string.IsNullOrWhiteSpace(SearchText)
        ? "长按空白处可新建文件夹或粘贴"
        : "换一个关键词试试";

    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    public string BusyMessage
    {
        get => _busyMessage;
        set => SetProperty(ref _busyMessage, value);
    }

    public bool IsErrorVisible
    {
        get => _isErrorVisible;
        set => SetProperty(ref _isErrorVisible, value);
    }

    public string ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    public bool IsChoosingDestination
    {
        get => _isChoosingDestination;
        set => SetProperty(ref _isChoosingDestination, value);
    }

    public bool IsHeaderMenuVisible
    {
        get => _isHeaderMenuVisible;
        set => SetProperty(ref _isHeaderMenuVisible, value);
    }

    public bool IsItemActionsVisible
    {
        get => _isItemActionsVisible;
        set => SetProperty(ref _isItemActionsVisible, value);
    }

    public bool IsBackgroundActionsVisible
    {
        get => _isBackgroundActionsVisible;
        set => SetProperty(ref _isBackgroundActionsVisible, value);
    }

    public bool IsActionSheetVisible =>
        IsItemActionsVisible || IsBackgroundActionsVisible;

    public bool IsFileActionVisible =>
        IsItemActionsVisible && _activeItem?.IsFile == true;

    public string ActionTitle
    {
        get => _actionTitle;
        set => SetProperty(ref _actionTitle, value);
    }

    public string ActionSubtitle
    {
        get => _actionSubtitle;
        set => SetProperty(ref _actionSubtitle, value);
    }

    public bool IsDeleteOverlayVisible
    {
        get => _isDeleteOverlayVisible;
        set => SetProperty(ref _isDeleteOverlayVisible, value);
    }

    public string DeleteName
    {
        get => _deleteName;
        set => SetProperty(ref _deleteName, value);
    }

    public string DeleteMessage
    {
        get => _deleteMessage;
        set => SetProperty(ref _deleteMessage, value);
    }

    public bool IsNewFolderVisible
    {
        get => _isNewFolderVisible;
        set => SetProperty(ref _isNewFolderVisible, value);
    }

    public string NewFolderName
    {
        get => _newFolderName;
        set => SetProperty(ref _newFolderName, value);
    }

    public string NewFolderErrorMessage
    {
        get => _newFolderErrorMessage;
        set => SetProperty(ref _newFolderErrorMessage, value);
    }

    public bool IsNewFolderErrorVisible
    {
        get => _isNewFolderErrorVisible;
        set => SetProperty(ref _isNewFolderErrorVisible, value);
    }

    public bool IsToastVisible
    {
        get => _isToastVisible;
        set => SetProperty(ref _isToastVisible, value);
    }

    public string ToastMessage
    {
        get => _toastMessage;
        set => SetProperty(ref _toastMessage, value);
    }

    public double ListFooterHeight
    {
        get => _listFooterHeight;
        private set => SetProperty(ref _listFooterHeight, value);
    }

    public bool IsPreviewOverlayVisible
    {
        get => _isPreviewOverlayVisible;
        set => SetProperty(ref _isPreviewOverlayVisible, value);
    }

    public string PreviewTitle
    {
        get => _previewTitle;
        set => SetProperty(ref _previewTitle, value);
    }

    public bool IsTextPreviewVisible
    {
        get => _isTextPreviewVisible;
        set => SetProperty(ref _isTextPreviewVisible, value);
    }

    public string PreviewText
    {
        get => _previewText;
        set => SetProperty(ref _previewText, value);
    }

    public bool IsImagePreviewVisible
    {
        get => _isImagePreviewVisible;
        set => SetProperty(ref _isImagePreviewVisible, value);
    }

    public ImageSource? PreviewImageSource
    {
        get => _previewImageSource;
        set => SetProperty(ref _previewImageSource, value);
    }

    public bool IsUnsupportedPreviewVisible
    {
        get => _isUnsupportedPreviewVisible;
        set => SetProperty(ref _isUnsupportedPreviewVisible, value);
    }

    public string UnsupportedPreviewMessage
    {
        get => _unsupportedPreviewMessage;
        set => SetProperty(ref _unsupportedPreviewMessage, value);
    }

    public bool IsTruncatedMessageVisible
    {
        get => _isTruncatedMessageVisible;
        set => SetProperty(ref _isTruncatedMessageVisible, value);
    }

    public bool IsNotBusy => !IsBusy;

    public bool CanGoUp => !IsBusy && !string.IsNullOrEmpty(_currentDirectory);

    public bool CanRefresh => !IsBusy;

    public bool CanInteract =>
        !IsBusy &&
        !IsChoosingDestination &&
        !IsHeaderMenuVisible &&
        !IsActionSheetVisible &&
        !IsDeleteOverlayVisible &&
        !IsNewFolderVisible &&
        !IsPreviewOverlayVisible &&
        !IsSelectionMode &&
        !IsRenameOverlayVisible &&
        !IsInfoOverlayVisible;

    public bool CanConfirmMove =>
        !IsBusy &&
        IsChoosingDestination &&
        _movingItems.Count > 0 &&
        IsValidMoveDestination(_currentDirectory);

    public bool CanPaste => !IsBusy && _clipboardItems.Count > 0;

    public bool CanCancelOperation => _isOperationRunning;

    public string ThemeToggleText => AppThemeService.GetToggleText();

    public string ModeTitle => IsChoosingDestination
        ? "选择目标文件夹"
        : IsSelectionMode
            ? SelectionTitle
            : "我的文件";

    public string CurrentPathText => string.IsNullOrEmpty(_currentDirectory)
        ? "根目录"
        : $"/{_currentDirectory}";

    public string MoveHint
    {
        get
        {
            if (IsSourceDirectory())
            {
                return "项目已在此文件夹中，请选择其他文件夹";
            }

            if (_movingItems.Any(item =>
                    item.IsDirectory &&
                    IsSameOrDescendantDirectory(
                        _currentDirectory,
                        item.Entry.RelativePath)))
            {
                return "不能将文件夹移动到自身或其子文件夹";
            }

            return "进入目标文件夹，然后确认移动";
        }
    }

    public async Task ActivateAsync()
    {
        if (_isActive)
        {
            return;
        }

        _isActive = true;
        if (_lifetimeCancellation.IsCancellationRequested)
        {
            _lifetimeCancellation.Dispose();
            _lifetimeCancellation = new CancellationTokenSource();
        }

        var notices = _incomingImports.TakePending();
        var directory = notices.Any(notice => notice.OpenInbox)
            ? IncomingFileImportService.InboxDirectoryName
            : _currentDirectory;
        await LoadDirectoryAsync(directory);

        if (_isActive && notices.Count > 0)
        {
            ShowToast(notices[^1].Message);
        }
    }

    public void Deactivate()
    {
        _isActive = false;
        _lifetimeCancellation.Cancel();
        _externalRefreshCancellation?.Cancel();
        _toastCancellation?.Cancel();
        ClearClipboard();
        IsHeaderMenuVisible = false;
        CloseActionSheets();
        EndSelectionMode();
    }

    private void OnIncomingImportsChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(ProcessIncomingImportNoticesAsync);
    }

    private async void ProcessIncomingImportNoticesAsync()
    {
        if (!_isActive)
        {
            return;
        }

        var notices = _incomingImports.TakePending();
        if (notices.Count == 0)
        {
            return;
        }

        if (notices.Any(notice => notice.OpenInbox))
        {
            await LoadDirectoryAsync(IncomingFileImportService.InboxDirectoryName);
        }

        if (_isActive && notices.Count > 0)
        {
            ShowToast(notices[^1].Message);
        }
    }

    private void OnFilesChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        MainThread.BeginInvokeOnMainThread(ScheduleExternalRefresh);
    }

    private void ScheduleExternalRefresh()
    {
        if (!_isActive)
        {
            return;
        }

        _externalRefreshCancellation?.Cancel();
        _externalRefreshCancellation?.Dispose();
        _externalRefreshCancellation =
            CancellationTokenSource.CreateLinkedTokenSource(
                _lifetimeCancellation.Token);
        _ = RefreshAfterExternalChangeAsync(
            _externalRefreshCancellation.Token);
    }

    private async Task RefreshAfterExternalChangeAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            // Coalesce bursts of uploads and wait until the finished uploader
            // response is visible to the file system.
            await Task.Delay(TimeSpan.FromMilliseconds(180), cancellationToken);
            while (_isActive && IsBusy)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(120), cancellationToken);
            }

            if (_isActive)
            {
                await LoadDirectoryAsync(_currentDirectory);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void SetListFooterHeight(double height)
    {
        ListFooterHeight = Math.Max(0, height);
    }

    public bool CanDrop(FileRow? source, FileRow? target)
    {
        if (IsBusy ||
            IsChoosingDestination ||
            IsSelectionMode ||
            source is null ||
            target is null ||
            !target.IsDirectory ||
            source.IsPinned ||
            ReferenceEquals(source, target))
        {
            return false;
        }

        return !source.IsDirectory ||
               !IsSameOrDescendantDirectory(
                   target.Entry.RelativePath,
                   source.Entry.RelativePath);
    }

    public async Task MoveByDropAsync(FileRow? source, FileRow? target)
    {
        if (!CanDrop(source, target) || source is null || target is null)
        {
            return;
        }

        var moved = await RunOperationAsync(
            "正在移动...",
            token => _service.MoveAsync(
                source.Entry.RelativePath,
                target.Entry.RelativePath,
                token));

        if (moved)
        {
            InvalidateClipboardIfInside(source.Entry.RelativePath);
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private async Task GoUpAsync()
    {
        var separator = _currentDirectory.LastIndexOf('/');
        var parent = separator < 0 ? string.Empty : _currentDirectory[..separator];
        await LoadDirectoryAsync(parent);
    }

    [RelayCommand]
    private void ShowHeaderMenu()
    {
        if (!CanInteract)
        {
            return;
        }

        RefreshThemeLabels();
        IsHeaderMenuVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CancelHeaderMenu()
    {
        IsHeaderMenuVisible = false;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private async Task OpenSettingsAsync()
    {
        IsHeaderMenuVisible = false;
        NotifyInteractionStateChanged();
        if (Shell.Current is { } shell)
        {
            await shell.GoToAsync("settings");
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        AppThemeService.Toggle();
        IsHeaderMenuVisible = false;
        NotifyInteractionStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        await LoadDirectoryAsync(_currentDirectory);
    }

    [RelayCommand]
    private async Task RefreshFromBackgroundAsync()
    {
        CloseActionSheets();
        await LoadDirectoryAsync(_currentDirectory);
    }

    [RelayCommand]
    private async Task RetryAsync()
    {
        HideError();
        await LoadDirectoryAsync(_currentDirectory);
    }

    [RelayCommand]
    private async Task OpenEntryAsync(FileRow? row)
    {
        if (row is null ||
            DateTimeOffset.UtcNow < _navigationNotBefore)
        {
            return;
        }

        if (IsChoosingDestination)
        {
            if (!IsBusy && row.IsDirectory)
            {
                await LoadDirectoryAsync(row.Entry.RelativePath);
            }

            return;
        }

        if (!CanInteract)
        {
            return;
        }

        if (row.IsDirectory)
        {
            await LoadDirectoryAsync(row.Entry.RelativePath);
        }
        else
        {
            await OpenPreviewAsync(row);
        }
    }

    [RelayCommand]
    private void ShowItemActions(FileRow? row)
    {
        if (IsBusy ||
            IsChoosingDestination ||
            IsSelectionMode ||
            row is null ||
            IsPreviewOverlayVisible ||
            IsDeleteOverlayVisible ||
            IsNewFolderVisible)
        {
            return;
        }

        if (row.IsPinned)
        {
            ShowToast("收件箱固定显示，不能移动或删除。");
            return;
        }

        CloseActionSheets();
        _activeItem = row;
        ActionTitle = row.Name;
        ActionSubtitle = row.IsDirectory ? "文件夹操作" : "文件操作";
        IsItemActionsVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void ShowBackgroundActions()
    {
        if (!CanInteract)
        {
            return;
        }

        CloseActionSheets();
        _activeItem = null;
        ActionTitle = string.IsNullOrEmpty(_currentDirectory)
            ? "当前文件夹"
            : CurrentPathText;
        ActionSubtitle = "文件夹操作";
        IsBackgroundActionsVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CancelActions()
    {
        CloseActionSheets();
        _activeItem = null;
    }

    [RelayCommand]
    private Task OpenWithOtherAppAsync()
    {
        return LaunchActiveFileExternallyAsync(share: false);
    }

    [RelayCommand]
    private Task ShareActiveFileAsync()
    {
        return LaunchActiveFileExternallyAsync(share: true);
    }

    private async Task LaunchActiveFileExternallyAsync(bool share)
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;

        if (item is null || !item.IsFile || IsBusy)
        {
            return;
        }

        HideError();
        try
        {
            var filePath = await _service.GetFilePathAsync(
                item.Entry.RelativePath,
                _lifetimeCancellation.Token);
            if (share)
            {
                await _externalFileOpener.ShareAsync(
                    filePath,
                    item.Name,
                    _lifetimeCancellation.Token);
            }
            else
            {
                await _externalFileOpener.OpenAsync(
                    filePath,
                    item.Name,
                    _lifetimeCancellation.Token);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileOperationException exception)
        {
            ShowError(GetFriendlyMessage(exception));
        }
        catch (ExternalFileOpenException exception)
        {
            ShowError(exception.Message);
        }
        catch
        {
            ShowError(share
                ? "无法发送文件，请稍后重试。"
                : "无法用其他应用打开，请稍后重试。");
        }
    }

    [RelayCommand]
    private void BeginMoveActiveItem()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;

        if (item is null)
        {
            return;
        }

        if (item.IsPinned)
        {
            ShowToast("收件箱固定显示，不能移动。");
            return;
        }

        _movingItems = [item];
        _returnDirectory = _currentDirectory;
        IsChoosingDestination = true;
        HideError();
        NotifyNavigationStateChanged();
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CopyActiveItem()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;

        if (item is null)
        {
            return;
        }

        _clipboardItems = [item.Entry];
        OnPropertyChanged(nameof(CanPaste));
        ShowToast($"已复制“{item.Name}”，可在目标位置长按空白处粘贴");
    }

    [RelayCommand]
    private void RequestDeleteActiveItem()
    {
        var item = _activeItem;
        CloseActionSheets();
        _activeItem = null;

        if (item is null)
        {
            return;
        }

        if (item.IsPinned)
        {
            ShowToast("收件箱固定显示，不能删除。");
            return;
        }

        _pendingDeleteItems = [item];
        DeleteName = $"“{item.Name}”";
        DeleteMessage = item.IsDirectory
            ? "将同时删除文件夹内的全部内容，且无法恢复。"
            : "删除后无法恢复。";
        IsDeleteOverlayVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeleteOverlayVisible = false;
        _pendingDeleteItems = [];
        DelayUnderlyingNavigation();
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var items = _pendingDeleteItems.ToArray();
        IsDeleteOverlayVisible = false;
        _pendingDeleteItems = [];
        DelayUnderlyingNavigation();
        NotifyInteractionStateChanged();

        if (items.Length == 0)
        {
            return;
        }

        var deleted = await RunOperationAsync(
            items.Length == 1 ? "正在删除..." : $"正在删除 {items.Length} 个项目…",
            token => DeleteItemsAsync(items, token));

        if (deleted)
        {
            foreach (var item in items)
            {
                InvalidateClipboardIfInside(item.Entry.RelativePath);
            }

            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private void RequestCreateFolder()
    {
        CloseActionSheets();
        NewFolderName = string.Empty;
        NewFolderErrorMessage = string.Empty;
        IsNewFolderErrorVisible = false;
        IsNewFolderVisible = true;
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private void CancelNewFolder()
    {
        IsNewFolderVisible = false;
        NewFolderName = string.Empty;
        NewFolderErrorMessage = string.Empty;
        IsNewFolderErrorVisible = false;
        DelayUnderlyingNavigation();
        NotifyInteractionStateChanged();
    }

    [RelayCommand]
    private async Task ConfirmNewFolderAsync()
    {
        if (IsBusy)
        {
            return;
        }

        HideNewFolderError();
        SetBusy(true, "正在新建文件夹...");
        var created = false;
        try
        {
            await _service.CreateDirectoryAsync(
                _currentDirectory,
                NewFolderName,
                _lifetimeCancellation.Token);

            created = true;
            IsNewFolderVisible = false;
            NewFolderName = string.Empty;
            DelayUnderlyingNavigation();
            NotifyInteractionStateChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileOperationException exception)
        {
            NewFolderErrorMessage = GetFriendlyMessage(exception);
            IsNewFolderErrorVisible = true;
        }
        catch
        {
            NewFolderErrorMessage = "无法新建文件夹，请稍后重试。";
            IsNewFolderErrorVisible = true;
        }
        finally
        {
            SetBusy(false);
        }

        if (created)
        {
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private async Task PasteAsync()
    {
        var clipboardItems = _clipboardItems.ToArray();
        CloseActionSheets();

        if (clipboardItems.Length == 0 || IsBusy)
        {
            return;
        }

        var progress = new Progress<FileOperationProgress>(update =>
        {
            MainThread.BeginInvokeOnMainThread(() => BusyMessage = update.Message);
        });
        var copied = await RunOperationAsync(
            clipboardItems.Length == 1 ? "正在复制..." : $"正在复制 {clipboardItems.Length} 个项目…",
            token => _service.CopyManyAsync(
                clipboardItems.Select(item => item.RelativePath).ToArray(),
                _currentDirectory,
                progress,
                token));

        if (copied)
        {
            ShowToast(clipboardItems.Length == 1
                ? $"已粘贴“{clipboardItems[0].Name}”"
                : $"已粘贴 {clipboardItems.Length} 个项目");
            await LoadDirectoryAsync(_currentDirectory);
        }
    }

    [RelayCommand]
    private async Task CancelMoveAsync()
    {
        if (IsBusy)
        {
            return;
        }

        var directory = _returnDirectory;
        EndMoveMode();
        await LoadDirectoryAsync(directory);
    }

    [RelayCommand(CanExecute = nameof(CanConfirmMove))]
    private async Task ConfirmMoveAsync()
    {
        var items = _movingItems.ToArray();
        if (items.Length == 0 || !CanConfirmMove)
        {
            return;
        }

        var destination = _currentDirectory;
        var returnDirectory = _returnDirectory;
        var progress = new Progress<FileOperationProgress>(update =>
        {
            MainThread.BeginInvokeOnMainThread(() => BusyMessage = update.Message);
        });
        var moved = await RunOperationAsync(
            items.Length == 1 ? "正在移动..." : $"正在移动 {items.Length} 个项目…",
            token => _service.MoveManyAsync(
                items.Select(item => item.Entry.RelativePath).ToArray(),
                destination,
                progress,
                token));

        if (moved)
        {
            foreach (var item in items)
            {
                InvalidateClipboardIfInside(item.Entry.RelativePath);
            }

            EndMoveMode();
            await LoadDirectoryAsync(returnDirectory);
        }
    }

    [RelayCommand]
    private void ClosePreview()
    {
        IsPreviewOverlayVisible = false;
        PreviewImageSource = null;
        DelayUnderlyingNavigation();
        NotifyInteractionStateChanged();
    }

    private async Task OpenPreviewAsync(FileRow file)
    {
        if (IsBusy || file.IsDirectory || _isPreviewOpening)
        {
            return;
        }

        _isPreviewOpening = true;
        HideError();
        try
        {
            var fullPath = await _service.GetFilePathAsync(
                file.Entry.RelativePath,
                _lifetimeCancellation.Token);
            await _previewNavigator.OpenAsync(
                new PreviewSourceFile(
                    file.Entry.RelativePath,
                    fullPath,
                    file.Name,
                    file.Entry.Size ?? new FileInfo(fullPath).Length,
                    file.Entry.ModifiedAt),
                _lifetimeCancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            ShowError("无法打开预览页面，请稍后重试。");
        }
        finally
        {
            _isPreviewOpening = false;
        }
    }

    private void ShowPreview(string fileName, FilePreview preview)
    {
        PreviewTitle = fileName;
        IsTextPreviewVisible = false;
        IsImagePreviewVisible = false;
        IsUnsupportedPreviewVisible = false;
        IsTruncatedMessageVisible = false;
        PreviewImageSource = null;
        PreviewText = string.Empty;

        switch (preview.Kind)
        {
            case FilePreviewKind.Text:
                PreviewText = preview.Text ?? string.Empty;
                IsTextPreviewVisible = true;
                IsTruncatedMessageVisible = preview.IsTruncated;
                break;
            case FilePreviewKind.Image when preview.ImageBytes is not null:
                var imageBytes = preview.ImageBytes;
                PreviewImageSource = ImageSource.FromStream(
                    () => new MemoryStream(imageBytes, writable: false));
                IsImagePreviewVisible = true;
                break;
            default:
                UnsupportedPreviewMessage =
                    preview.Message ?? "此文件暂不支持在应用内预览。";
                IsUnsupportedPreviewVisible = true;
                break;
        }

        IsPreviewOverlayVisible = true;
        NotifyInteractionStateChanged();
    }

    private async Task LoadDirectoryAsync(string directory)
    {
        if (IsBusy)
        {
            return;
        }

        HideError();
        SetBusy(true, "正在加载...");

        try
        {
            var entries = await _service.GetEntriesAsync(
                directory,
                _lifetimeCancellation.Token);

            _currentDirectory = directory;
            EndSelectionMode();
            Entries.Clear();
            if (directory.Length == 0)
            {
                var inbox = entries.FirstOrDefault(entry =>
                    entry.Kind == FileEntryKind.Directory &&
                    string.Equals(
                        entry.Name,
                        IncomingFileImportService.InboxDirectoryName,
                        StringComparison.Ordinal));
                Entries.Add(new FileRow(
                    inbox ?? new FileEntry(
                        IncomingFileImportService.InboxDirectoryName,
                        IncomingFileImportService.InboxDirectoryName,
                        FileEntryKind.Directory,
                        null,
                        DateTimeOffset.Now),
                    isPinned: true));
            }

            foreach (var entry in entries)
            {
                if (directory.Length > 0 ||
                    entry.Kind != FileEntryKind.Directory ||
                    !string.Equals(
                        entry.Name,
                        IncomingFileImportService.InboxDirectoryName,
                        StringComparison.Ordinal))
                {
                    Entries.Add(new FileRow(entry));
                }
            }

            ApplyFilter();
            NotifyNavigationStateChanged();
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileOperationException exception)
        {
            ShowError(GetFriendlyMessage(exception));
        }
        catch
        {
            ShowError("无法加载当前文件夹，请稍后重试。");
        }
        finally
        {
            SetBusy(false);
            NotifyInteractionStateChanged();
        }
    }

    private async Task<bool> RunOperationAsync(
        string message,
        Func<CancellationToken, Task> operation)
    {
        if (IsBusy)
        {
            return false;
        }

        HideError();
        SetBusy(true, message);
        _operationCancellation?.Dispose();
        _operationCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _lifetimeCancellation.Token);
        _isOperationRunning = true;
        OnPropertyChanged(nameof(CanCancelOperation));

        try
        {
            await operation(_operationCancellation.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (FileOperationException exception)
        {
            ShowError(GetFriendlyMessage(exception));
            return false;
        }
        catch
        {
            ShowError("操作未完成，请稍后重试。");
            return false;
        }
        finally
        {
            _isOperationRunning = false;
            _operationCancellation?.Dispose();
            _operationCancellation = null;
            OnPropertyChanged(nameof(CanCancelOperation));
            SetBusy(false);
        }
    }

    [RelayCommand]
    private void CancelOperation()
    {
        _operationCancellation?.Cancel();
    }

    private void SetBusy(bool isBusy, string? message = null)
    {
        IsBusy = isBusy;
        BusyMessage = message ?? string.Empty;
        NotifyNavigationStateChanged();
        NotifyInteractionStateChanged();
    }

    private void ApplyFilter()
    {
        var query = SearchText.Trim();
        VisibleEntries.Clear();
        foreach (var item in Entries)
        {
            if (query.Length == 0 ||
                item.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                VisibleEntries.Add(item);
            }
        }

        OnPropertyChanged(nameof(EmptyTitle));
        OnPropertyChanged(nameof(EmptyHint));
    }

    private void EndMoveMode()
    {
        _movingItems = [];
        _returnDirectory = string.Empty;
        IsChoosingDestination = false;
        NotifyNavigationStateChanged();
        NotifyInteractionStateChanged();
    }

    private void CloseActionSheets()
    {
        IsItemActionsVisible = false;
        IsBackgroundActionsVisible = false;
        DelayUnderlyingNavigation();
        OnPropertyChanged(nameof(IsActionSheetVisible));
        NotifyInteractionStateChanged();
    }

    private void DelayUnderlyingNavigation()
    {
        _navigationNotBefore = DateTimeOffset.UtcNow.AddMilliseconds(250);
    }

    private void RefreshThemeLabels()
    {
        OnPropertyChanged(nameof(ThemeToggleText));
    }

    private bool IsValidMoveDestination(string destination)
    {
        if (IsSourceDirectory())
        {
            return false;
        }

        return _movingItems.Count > 0 &&
               _movingItems
                   .Where(item => item.IsDirectory)
                   .All(item => !IsSameOrDescendantDirectory(
                       destination,
                       item.Entry.RelativePath));
    }

    private bool IsSourceDirectory()
    {
        if (_movingItems.Count == 0)
        {
            return true;
        }

        return _movingItems.All(item => string.Equals(
            GetParentDirectory(item.Entry.RelativePath),
            _currentDirectory,
            PathComparison));
    }

    private static string GetParentDirectory(string relativePath)
    {
        var separator = relativePath.LastIndexOf('/');
        return separator < 0 ? string.Empty : relativePath[..separator];
    }

    private static bool IsSameOrDescendantDirectory(
        string candidateDirectory,
        string sourceDirectory)
    {
        if (string.Equals(candidateDirectory, sourceDirectory, PathComparison))
        {
            return true;
        }

        return candidateDirectory.StartsWith(
            sourceDirectory + "/",
            PathComparison);
    }

    private void InvalidateClipboardIfInside(string sourcePath)
    {
        if (_clipboardItems.Count == 0)
        {
            return;
        }

        var removed = _clipboardItems.RemoveAll(item =>
            string.Equals(item.RelativePath, sourcePath, PathComparison) ||
            item.RelativePath.StartsWith(sourcePath + "/", PathComparison));
        if (removed > 0)
        {
            OnPropertyChanged(nameof(CanPaste));
        }
    }

    private void ClearClipboard()
    {
        _clipboardItems = [];
        OnPropertyChanged(nameof(CanPaste));
    }

    private void ShowToast(string message)
    {
        _toastCancellation?.Cancel();
        _toastCancellation?.Dispose();
        _toastCancellation = new CancellationTokenSource();
        var cancellationToken = _toastCancellation.Token;
        ToastMessage = message;
        IsToastVisible = true;
        _ = HideToastAsync(cancellationToken);
    }


    private async Task HideToastAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2.8), cancellationToken);
            IsToastVisible = false;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void HideNewFolderError()
    {
        NewFolderErrorMessage = string.Empty;
        IsNewFolderErrorVisible = false;
    }

    private void NotifyNavigationStateChanged()
    {
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanConfirmMove));
        OnPropertyChanged(nameof(ModeTitle));
        OnPropertyChanged(nameof(CurrentPathText));
        OnPropertyChanged(nameof(MoveHint));
        GoUpCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        ConfirmMoveCommand.NotifyCanExecuteChanged();
    }

    private void NotifyInteractionStateChanged()
    {
        OnPropertyChanged(nameof(IsActionSheetVisible));
        OnPropertyChanged(nameof(IsFileActionVisible));
        OnPropertyChanged(nameof(IsArchiveActionVisible));
        OnPropertyChanged(nameof(CanInteract));
        OnPropertyChanged(nameof(CanPaste));
        OnPropertyChanged(nameof(CanCompressSelection));
        OnPropertyChanged(nameof(CanActOnSelection));
        OnPropertyChanged(nameof(ModeTitle));
        RefreshThemeLabels();
    }

    private void ShowError(string message)
    {
        ErrorMessage = message;
        IsErrorVisible = true;
    }

    private void HideError()
    {
        IsErrorVisible = false;
        ErrorMessage = string.Empty;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static string GetFriendlyMessage(FileOperationException exception)
    {
        return exception.ErrorKind switch
        {
            FileOperationErrorKind.NameConflict =>
                "目标位置已有同名项目，请先处理后再试。",
            FileOperationErrorKind.InvalidName => exception.Message,
            FileOperationErrorKind.ArchiveUnsupported =>
                "仅支持解压 ZIP、RAR 和 7Z 压缩包。",
            FileOperationErrorKind.ArchiveProtected =>
                "暂不支持加密的压缩包。",
            FileOperationErrorKind.ArchiveCorrupt =>
                "压缩包已损坏、包含不安全路径或内容格式不受支持。",
            FileOperationErrorKind.InsufficientSpace =>
                "可用存储空间不足，无法完成操作。",
            FileOperationErrorKind.AccessDenied =>
                "没有访问该项目所需的权限。",
            FileOperationErrorKind.AuthenticationRequired =>
                "登录失败，请到设置中检查 WebDAV 用户名和密码。",
            FileOperationErrorKind.NetworkError =>
                "无法连接文件来源，请检查网络、地址和服务器证书。",
            FileOperationErrorKind.ProtocolError =>
                "文件来源返回了无法处理的数据。",
            FileOperationErrorKind.Unsupported =>
                "此 WebDAV 服务器不支持该操作。",
            FileOperationErrorKind.NotFound =>
                "该项目已不存在，请刷新后重试。",
            FileOperationErrorKind.InvalidOperation => exception.Message,
            FileOperationErrorKind.InvalidPath =>
                "路径无效、包含不支持的项目类型或超出了文件管理范围。",
            _ => "文件操作失败，请稍后重试。"
        };
    }
}
