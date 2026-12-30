using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileManager.Maui.Models;
using FileManager.Service;

namespace FileManager.Maui.ViewModels;

public partial class FileManagerViewModel : ObservableObject
{
    private readonly LocalFileService _service;
    private CancellationTokenSource _lifetimeCancellation = new();
    private string _currentDirectory = string.Empty;
    private string _returnDirectory = string.Empty;
    private FileRow? _activeFile;
    private FileRow? _movingFile;
    private ObservableCollection<FileRow> _entries = [];
    private bool _isBusy;
    private string _busyMessage = string.Empty;
    private bool _isErrorVisible;
    private string _errorMessage = string.Empty;
    private bool _isChoosingDestination;
    private bool _isActionOverlayVisible;
    private string _actionFileName = string.Empty;
    private bool _isDeleteOverlayVisible;
    private string _deleteFileName = string.Empty;
    private bool _isPreviewOverlayVisible;
    private string _previewTitle = string.Empty;
    private bool _isTextPreviewVisible;
    private string _previewText = string.Empty;
    private bool _isImagePreviewVisible;
    private ImageSource? _previewImageSource;
    private bool _isUnsupportedPreviewVisible;
    private string _unsupportedPreviewMessage = string.Empty;
    private bool _isTruncatedMessageVisible;

    public ObservableCollection<FileRow> Entries
    {
        get => _entries;
        set => SetProperty(ref _entries, value);
    }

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

    public bool IsActionOverlayVisible
    {
        get => _isActionOverlayVisible;
        set => SetProperty(ref _isActionOverlayVisible, value);
    }

    public string ActionFileName
    {
        get => _actionFileName;
        set => SetProperty(ref _actionFileName, value);
    }

    public bool IsDeleteOverlayVisible
    {
        get => _isDeleteOverlayVisible;
        set => SetProperty(ref _isDeleteOverlayVisible, value);
    }

    public string DeleteFileName
    {
        get => _deleteFileName;
        set => SetProperty(ref _deleteFileName, value);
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

    public FileManagerViewModel(LocalFileService service)
    {
        ArgumentNullException.ThrowIfNull(service);
        _service = service;
    }

    public bool IsNotBusy => !IsBusy;

    public bool CanGoUp => !IsBusy && !string.IsNullOrEmpty(_currentDirectory);

    public bool CanRefresh => !IsBusy;

    public bool CanShowFileActions => !IsBusy && !IsChoosingDestination;

    public bool CanConfirmMove =>
        !IsBusy && IsChoosingDestination && _movingFile is not null && !IsSourceDirectory();

    public string ModeTitle => IsChoosingDestination ? "选择目标文件夹" : "文件管理器";

    public string CurrentPathText => string.IsNullOrEmpty(_currentDirectory)
        ? "根目录"
        : $"/{_currentDirectory}";

    public string MoveHint => IsSourceDirectory()
        ? "文件已在此文件夹中，请选择其他文件夹"
        : "进入目标文件夹，然后确认移动";

    public async Task ActivateAsync()
    {
        if (_lifetimeCancellation.IsCancellationRequested)
        {
            _lifetimeCancellation.Dispose();
            _lifetimeCancellation = new CancellationTokenSource();
        }

        await LoadDirectoryAsync(_currentDirectory);
    }

    public void Deactivate()
    {
        _lifetimeCancellation.Cancel();
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private async Task GoUpAsync()
    {
        var separator = _currentDirectory.LastIndexOf('/');
        var parent = separator < 0 ? string.Empty : _currentDirectory[..separator];
        await LoadDirectoryAsync(parent);
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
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
        if (IsBusy || row is null)
        {
            return;
        }

        if (row.Entry.Kind == FileEntryKind.Directory)
        {
            await LoadDirectoryAsync(row.Entry.RelativePath);
        }
        else if (!IsChoosingDestination)
        {
            await OpenPreviewAsync(row);
        }
    }

    [RelayCommand]
    private void ShowActions(FileRow? row)
    {
        if (!CanShowFileActions || row is null || !row.IsFile)
        {
            return;
        }

        _activeFile = row;
        ActionFileName = row.Name;
        IsActionOverlayVisible = true;
    }

    [RelayCommand]
    private void CancelAction()
    {
        CloseActionOverlay();
    }

    [RelayCommand]
    private async Task OpenActiveFileAsync()
    {
        var file = _activeFile;
        CloseActionOverlay();

        if (file is not null)
        {
            await OpenPreviewAsync(file);
        }
    }

    [RelayCommand]
    private void BeginMoveActiveFile()
    {
        var file = _activeFile;
        CloseActionOverlay();

        if (file is null)
        {
            return;
        }

        _movingFile = file;
        _returnDirectory = _currentDirectory;
        IsChoosingDestination = true;
        HideError();
        NotifyNavigationStateChanged();
    }

    [RelayCommand]
    private void RequestDeleteActiveFile()
    {
        var file = _activeFile;
        CloseActionOverlay();

        if (file is null)
        {
            return;
        }

        _activeFile = file;
        DeleteFileName = $"“{file.Name}”";
        IsDeleteOverlayVisible = true;
    }

    [RelayCommand]
    private void CancelDelete()
    {
        IsDeleteOverlayVisible = false;
        _activeFile = null;
    }

    [RelayCommand]
    private async Task ConfirmDeleteAsync()
    {
        var file = _activeFile;
        IsDeleteOverlayVisible = false;
        _activeFile = null;

        if (file is null)
        {
            return;
        }

        var deleted = await RunOperationAsync(
            "正在删除...",
            token => _service.DeleteAsync(file.Entry.RelativePath, token));

        if (deleted)
        {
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
        var file = _movingFile;
        if (file is null || !CanConfirmMove)
        {
            return;
        }

        var destination = _currentDirectory;
        var returnDirectory = _returnDirectory;
        var moved = await RunOperationAsync(
            "正在移动...",
            token => _service.MoveAsync(file.Entry.RelativePath, destination, token));

        if (moved)
        {
            EndMoveMode();
            await LoadDirectoryAsync(returnDirectory);
        }
    }

    [RelayCommand]
    private void ClosePreview()
    {
        IsPreviewOverlayVisible = false;
        PreviewImageSource = null;
    }

    private async Task OpenPreviewAsync(FileRow file)
    {
        if (IsBusy)
        {
            return;
        }

        IsPreviewOverlayVisible = false;
        HideError();
        SetBusy(true, "正在打开...");

        try
        {
            var preview = await _service.GetPreviewAsync(
                file.Entry.RelativePath,
                _lifetimeCancellation.Token);

            ShowPreview(file.Name, preview);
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
            ShowError("无法打开文件，请稍后重试。");
        }
        finally
        {
            SetBusy(false);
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
            Entries.Clear();
            foreach (var entry in entries)
            {
                Entries.Add(new FileRow(entry));
            }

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

        try
        {
            await operation(_lifetimeCancellation.Token);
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
            SetBusy(false);
        }
    }

    private void SetBusy(bool isBusy, string? message = null)
    {
        IsBusy = isBusy;
        BusyMessage = message ?? string.Empty;
        NotifyNavigationStateChanged();
    }

    private void EndMoveMode()
    {
        _movingFile = null;
        _returnDirectory = string.Empty;
        IsChoosingDestination = false;
        NotifyNavigationStateChanged();
    }

    private void CloseActionOverlay()
    {
        IsActionOverlayVisible = false;
        _activeFile = null;
    }

    private bool IsSourceDirectory()
    {
        if (_movingFile is null)
        {
            return true;
        }

        var path = _movingFile.Entry.RelativePath;
        var sourceDirectory = path.Contains('/')
            ? path[..path.LastIndexOf('/')]
            : string.Empty;
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        return string.Equals(sourceDirectory, _currentDirectory, comparison);
    }

    private void NotifyNavigationStateChanged()
    {
        OnPropertyChanged(nameof(IsNotBusy));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanShowFileActions));
        OnPropertyChanged(nameof(CanConfirmMove));
        OnPropertyChanged(nameof(ModeTitle));
        OnPropertyChanged(nameof(CurrentPathText));
        OnPropertyChanged(nameof(MoveHint));
        GoUpCommand.NotifyCanExecuteChanged();
        RefreshCommand.NotifyCanExecuteChanged();
        ConfirmMoveCommand.NotifyCanExecuteChanged();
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

    private static string GetFriendlyMessage(FileOperationException exception)
    {
        return exception.ErrorKind switch
        {
            FileOperationErrorKind.NameConflict =>
                "目标文件夹中已有同名文件，请先处理后再移动。",
            FileOperationErrorKind.AccessDenied =>
                "没有访问该文件的权限。",
            FileOperationErrorKind.NotFound =>
                "文件或文件夹已不存在，请刷新后重试。",
            FileOperationErrorKind.InvalidOperation => exception.Message,
            FileOperationErrorKind.InvalidPath =>
                "路径无效或超出了文件管理工作目录。",
            _ => "文件操作失败，请稍后重试。"
        };
    }
}
