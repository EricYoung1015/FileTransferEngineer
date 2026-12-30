using System.Collections.ObjectModel;
using FileManager.Maui.Models;
using FileManager.Maui.Services;
using FileManager.Service;

namespace FileManager.Maui.Views;

public partial class PreviewPage : ContentPage
{
    private const int MaximumNestedArchiveDepth = 2;
    private readonly PreviewContentService _contentService;
    private readonly OfficePreviewBuilder _officeBuilder;
    private readonly PreviewStagingArea _stagingArea;
    private readonly IExternalFileOpener _externalOpener;
    private readonly ObservableCollection<ArchiveRow> _archiveRows = [];
    private readonly Stack<NavigationState> _history = [];
    private CancellationTokenSource _loadCancellation = new();
    private PreviewFileType _fileType = new(
        PreviewCategory.Other,
        PreviewAvailability.ExternalOnly,
        "application/octet-stream",
        "文件",
        string.Empty);
    private string _currentPath = string.Empty;
    private string _displayName = string.Empty;
    private string _archivePrefix = string.Empty;
    private int _archiveDepth;
    private bool _hasLoaded;
    private bool _isPackage;
    private bool _isLoading;
    private bool _isInstallInProgress;
    private int _previewGeneration;
    private bool _officeCompletionPending;
    private string? _pendingOfficePath;
    private PreviewCategory _pendingOfficeCategory;

    public PreviewPage(
        PreviewSourceFile source,
        PreviewContentService contentService,
        OfficePreviewBuilder officeBuilder,
        PreviewStagingArea stagingArea,
        IExternalFileOpener externalOpener,
        int archiveDepth = 0)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(contentService);
        ArgumentNullException.ThrowIfNull(officeBuilder);
        ArgumentNullException.ThrowIfNull(stagingArea);
        ArgumentNullException.ThrowIfNull(externalOpener);
        InitializeComponent();
        _contentService = contentService;
        _officeBuilder = officeBuilder;
        _stagingArea = stagingArea;
        _externalOpener = externalOpener;
        _ = Task.Run(_stagingArea.CleanupExpired);
        _currentPath = source.FullPath;
        _displayName = source.DisplayName;
        _archiveDepth = archiveDepth;
        Loaded += OnLoaded;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_officeCompletionPending && _pendingOfficePath is not null)
        {
            RestartOfficeCompletion();
            return;
        }

        if (_hasLoaded && !_isLoading && !IsLoadedContent())
        {
            await OpenCurrentAsync();
        }
    }

    protected override void OnDisappearing()
    {
        _loadCancellation.Cancel();
        _isLoading = false;
        base.OnDisappearing();
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        if (_hasLoaded)
        {
            return;
        }

        _hasLoaded = true;
        await OpenCurrentAsync();
    }

    private bool IsLoadedContent()
    {
        return _textView?.IsVisible == true ||
               _imageView?.IsVisible == true ||
               _pdfView?.IsVisible == true ||
               _documentView?.IsVisible == true ||
               _archiveView?.IsVisible == true ||
               _messageView?.IsVisible == true && !_isLoading;
    }

    private async Task OpenCurrentAsync()
    {
        var generation = ++_previewGeneration;
        _officeCompletionPending = false;
        _pendingOfficePath = null;
        _loadCancellation.Cancel();
        _loadCancellation.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var cancellationToken = _loadCancellation.Token;
        HideContent();
        SetLoading(true, "正在准备预览…");
        TitleLabel.Text = _displayName;
        SubtitleLabel.Text = string.Empty;
        OpenWithButton.IsEnabled = false;

        try
        {
            FileInfo fileInfo;
            try
            {
                fileInfo = new FileInfo(_currentPath);
            }
            catch (ArgumentException)
            {
                ShowUnavailable("文件路径无效。", GetSuggestion(PreviewCategory.Other));
                return;
            }

            if (!fileInfo.Exists)
            {
                ShowUnavailable("文件不存在，可能已经被移动或删除。", GetSuggestion(PreviewCategory.Other));
                return;
            }

            _fileType = PreviewFileInspector.Inspect(_currentPath);
            _isPackage = _fileType.Category == PreviewCategory.Package;
            OpenWithButton.IsEnabled = true;
            SubtitleLabel.Text = BuildSubtitle(_fileType.Description, fileInfo.Length);
            OpenWithButton.Text = _isPackage ? "安装 APK" : "打开方式";

            if (_isPackage)
            {
                ShowUnavailable(
                    "应用不会直接运行安装包。点击下方按钮后，Android 系统会检查权限并请你确认安装。",
                    "推荐：使用 Android 系统安装器",
                    "用系统安装器安装",
                    isInstall: true);
                return;
            }

            switch (_fileType.Category)
            {
                case PreviewCategory.Text:
                    await OpenTextAsync(cancellationToken);
                    break;
                case PreviewCategory.Csv:
                    await OpenCsvAsync(cancellationToken);
                    break;
                case PreviewCategory.Image:
                    await OpenImageAsync(cancellationToken);
                    break;
                case PreviewCategory.Pdf:
                    SetLoading(true, "正在打开 PDF…");
                    PdfView.IsVisible = true;
                    await PdfView.OpenAsync(_currentPath, cancellationToken);
                    break;
                case PreviewCategory.Word:
                case PreviewCategory.Spreadsheet:
                case PreviewCategory.Presentation:
                    await OpenOfficeAsync(cancellationToken);
                    break;
                case PreviewCategory.Zip when _archiveDepth < MaximumNestedArchiveDepth:
                    await OpenArchiveAsync(cancellationToken);
                    break;
                case PreviewCategory.Zip:
                    ShowUnavailable(
                        "这个压缩包已经嵌套了两层。为避免重复解压占用空间，不再继续展开。",
                        GetSuggestion(PreviewCategory.Zip));
                    break;
                default:
                    ShowUnavailable(
                        $"“{_fileType.Description}”不能在应用内显示。",
                        GetSuggestion(_fileType.Category));
                    break;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileOperationException exception)
        {
            ShowUnavailable(exception.Message, GetSuggestion(_fileType.Category));
        }
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException or
                FormatException or System.Xml.XmlException)
        {
            ShowUnavailable(
                "文件内容无法读取。它可能已损坏、受到密码保护，或使用了暂不支持的格式。",
                GetSuggestion(_fileType.Category));
        }
        catch
        {
            ShowUnavailable(
                "预览时发生错误。你可以选择其他应用打开这个文件。",
                GetSuggestion(_fileType.Category));
        }
        finally
        {
            SetLoading(false);
        }
    }

    private async Task OpenTextAsync(CancellationToken cancellationToken)
    {
        SetLoading(true, "正在读取文本…");
        var preview = await _contentService.ReadTextAsync(_currentPath, cancellationToken);
        TextView.IsVisible = true;
        TextLabel.Text = preview.Content;
        var notice = $"编码：{preview.EncodingName.ToUpperInvariant()}";
        if (preview.IsTruncated)
        {
            notice += "。文件较长，仅显示前 2 MB；完整内容请用文本编辑器打开。";
        }

        SetNotice(notice);
    }

    private async Task OpenCsvAsync(CancellationToken cancellationToken)
    {
        SetLoading(true, "正在读取表格…");
        var preview = await _contentService.ReadCsvAsync(_currentPath, cancellationToken);
        DocumentView.Source = new HtmlWebViewSource
        {
            Html = PreviewHtmlFactory.BuildCsv(preview)
        };
        DocumentView.IsVisible = true;
        if (preview.IsTruncated || !string.IsNullOrWhiteSpace(preview.Message))
        {
            SetNotice(preview.Message.Length > 0
                ? preview.Message
                : "表格较大，仅显示前面的内容。");
        }
    }

    private async Task OpenImageAsync(CancellationToken cancellationToken)
    {
        SetLoading(true, "正在加载图片…");
        ImageView.IsVisible = true;
        try
        {
            await ImageView.OpenAsync(_currentPath, cancellationToken);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            ImageView.ShowMessage("图片无法解码，可能已损坏或格式暂不受支持。");
        }
    }

    private async Task OpenOfficeAsync(CancellationToken cancellationToken)
    {
        SetLoading(true, $"正在排版 {_fileType.Description}…");
        var path = _currentPath;
        var category = _fileType.Category;
        var generation = _previewGeneration;
        var preview = await _officeBuilder.BuildInitialAsync(
            path,
            category,
            cancellationToken);
        if (preview.PlainText is not null)
        {
            TextView.IsVisible = true;
            TextLabel.Text = preview.PlainText;
            if (preview.IsPartial)
            {
                SetNotice("已先显示快速可读预览，完整排版正在后台生成，完成后会自动补全。");
                StartOfficeCompletion(path, category, generation, cancellationToken);
            }
            else
            {
                _ = ShowRichCachedPreviewAsync(
                    path,
                    generation,
                    preview,
                    cancellationToken);
            }
        }
        else
        {
            DocumentView.Source = new HtmlWebViewSource { Html = preview.Html };
            DocumentView.IsVisible = true;
            SetNotice(string.Join("  ·  ", preview.Notices));
        }
    }

    private async Task ShowRichCachedPreviewAsync(
        string path,
        int generation,
        OfficePreviewContent preview,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(32, cancellationToken);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (generation != _previewGeneration ||
                    !string.Equals(_currentPath, path, StringComparison.Ordinal))
                {
                    return;
                }

                DocumentView.Source = new HtmlWebViewSource { Html = preview.Html };
                DocumentView.IsVisible = true;
                SetNotice(string.Join("  ·  ", preview.Notices));
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StartOfficeCompletion(
        string path,
        PreviewCategory category,
        int generation,
        CancellationToken cancellationToken)
    {
        _officeCompletionPending = true;
        _pendingOfficePath = path;
        _pendingOfficeCategory = category;
        _ = CompleteOfficePreviewAsync(path, category, generation, cancellationToken);
    }

    private void RestartOfficeCompletion()
    {
        var path = _pendingOfficePath!;
        var category = _pendingOfficeCategory;
        _loadCancellation.Dispose();
        _loadCancellation = new CancellationTokenSource();
        var generation = ++_previewGeneration;
        SetNotice("正在继续排版其余内容…");
        StartOfficeCompletion(
            path,
            category,
            generation,
            _loadCancellation.Token);
    }

    private async Task CompleteOfficePreviewAsync(
        string path,
        PreviewCategory category,
        int generation,
        CancellationToken cancellationToken)
    {
        var clearPendingOnExit = true;
        try
        {
            // Let the lightweight native preview complete its first frame before
            // the full layout pass starts competing for CPU and memory.
            await Task.Delay(40, cancellationToken);
            var complete = await _officeBuilder.BuildAsync(
                path,
                category,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (generation != _previewGeneration ||
                    !string.Equals(_currentPath, path, StringComparison.Ordinal))
                {
                    return;
                }

                DocumentView.Source = new HtmlWebViewSource { Html = complete.Html };
                DocumentView.IsVisible = true;
                SetNotice(string.Join("  ·  ", complete.Notices));
            });
        }
        catch (OperationCanceledException)
        {
            clearPendingOnExit = false;
        }
        catch
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (generation == _previewGeneration &&
                    string.Equals(_currentPath, path, StringComparison.Ordinal) &&
                    (_textView?.IsVisible == true || _documentView?.IsVisible == true))
                {
                    SetNotice("完整排版没有加载完成，当前仍可查看快速预览。");
                }
            });
        }
        finally
        {
            if (clearPendingOnExit && generation == _previewGeneration)
            {
                _officeCompletionPending = false;
                _pendingOfficePath = null;
            }
        }
    }

    private async Task OpenArchiveAsync(CancellationToken cancellationToken)
    {
        SetLoading(true, "正在读取压缩包目录…");
        var listing = await _contentService.ReadArchiveAsync(_currentPath, cancellationToken);
        _archiveListing = listing;
        _archivePrefix = string.Empty;
        RenderArchiveRows();
        ArchiveView.IsVisible = true;
        if (!string.IsNullOrWhiteSpace(listing.Message))
        {
            SetNotice(listing.Message);
        }
    }

    private PreviewArchiveListing? _archiveListing;

    private void RenderArchiveRows()
    {
        _archiveRows.Clear();
        var listing = _archiveListing;
        if (listing is null)
        {
            return;
        }

        var prefix = _archivePrefix;
        var folders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in listing.Entries)
        {
            if (!entry.FullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = entry.FullPath[prefix.Length..].Trim('/');
            if (relative.Length == 0)
            {
                continue;
            }

            var separator = relative.IndexOf('/');
            if (separator > 0)
            {
                var folderName = relative[..separator];
                folders.TryAdd(prefix + folderName + "/", folderName);
            }
            else if (separator < 0)
            {
                var encrypted = entry.IsEncrypted ? " · 已加密" : string.Empty;
                var link = entry.IsLink ? " · 链接" : string.Empty;
                _archiveRows.Add(new ArchiveRow(
                    entry.Name,
                    $"{FormatSize(entry.UncompressedSize)} · {entry.ModifiedAt?.ToLocalTime():yyyy-MM-dd HH:mm}{encrypted}{link}",
                    GlyphFor(entry.Name),
                    false,
                    entry.Index,
                    entry.FullPath,
                    entry.IsEncrypted,
                    entry.IsLink));
            }
        }

        foreach (var folder in folders.OrderBy(item => item.Value, StringComparer.CurrentCultureIgnoreCase))
        {
            _archiveRows.Insert(0, new ArchiveRow(
                folder.Value,
                "文件夹",
                "▱",
                true,
                -1,
                folder.Key,
                false,
                false));
        }

        ArchivePathLabel.Text = prefix.Length == 0
            ? "/"
            : "/" + prefix.TrimEnd('/').Replace("/", " / ");
        ArchiveCountLabel.Text = $"{_archiveRows.Count} 项";
        ArchiveUpButton.IsEnabled = prefix.Length > 0;
        if (_archiveRows.Count == 0)
        {
            _archiveRows.Add(new ArchiveRow(
                "这个文件夹是空的",
                string.Empty,
                "·",
                true,
                -1,
                prefix,
                false,
                false));
        }
    }

    private async void OnArchiveUpClicked(object? sender, EventArgs e)
    {
        if (_archivePrefix.Length == 0)
        {
            return;
        }

        var normalized = _archivePrefix.TrimEnd('/');
        var separator = normalized.LastIndexOf('/');
        _archivePrefix = separator < 0 ? string.Empty : normalized[..(separator + 1)];
        RenderArchiveRows();
        await Task.CompletedTask;
    }

    private async void OnArchiveSelectionChanged(
        object? sender,
        SelectionChangedEventArgs eventArgs)
    {
        if (eventArgs.CurrentSelection.FirstOrDefault() is not ArchiveRow row)
        {
            return;
        }

        ArchiveList.SelectedItem = null;
        if (row.EntryIndex < 0)
        {
            _archivePrefix = row.FullPath.EndsWith('/') ? row.FullPath : row.FullPath + "/";
            RenderArchiveRows();
            return;
        }

        if (row.IsEncrypted)
        {
            await ShowMessageAsync(
                "无法预览加密条目",
                "这个文件在压缩包中受到密码保护。应用不会尝试猜测密码，也不会生成未加密副本。",
                GetSuggestion(PreviewCategory.Zip));
            return;
        }

        if (row.IsLink)
        {
            await ShowMessageAsync(
                "不能打开这个链接",
                "压缩包中的链接可能指向设备上的其他位置，预览器不会跟随它。",
                GetSuggestion(PreviewCategory.Zip));
            return;
        }

        SetLoading(true, "正在准备压缩包中的文件…");
        try
        {
            var staged = await _stagingArea.StageArchiveEntryAsync(
                _currentPath,
                row.EntryIndex,
                row.Name,
                _contentService,
                _loadCancellation.Token);
            _history.Push(new NavigationState(
                _currentPath,
                _displayName,
                _archivePrefix,
                _archiveDepth));
            _currentPath = staged;
            _displayName = row.Name;
            _archiveDepth++;
            await OpenCurrentAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch (FileOperationException exception)
        {
            await ShowMessageAsync("无法打开压缩包中的文件", exception.Message,
                GetSuggestion(PreviewCategory.Zip));
        }
        catch
        {
            await ShowMessageAsync(
                "无法准备这个文件",
                "设备可能空间不足，或压缩包内容无法安全解压。",
                GetSuggestion(PreviewCategory.Zip));
        }
        finally
        {
            SetLoading(false);
        }
    }

    private void ShowUnavailable(
        string body,
        string suggestion,
        string buttonText = "用其他应用打开",
        bool isInstall = false)
    {
        MessageView.IsVisible = true;
        MessageGlyphLabel.Text = isInstall ? "APK" : "▧";
        MessageGlyphLabel.FontSize = isInstall ? 34 : 58;
        MessageTitleLabel.Text = isInstall ? "这是 Android 安装包" : "暂时不能在这里显示";
        MessageBodyLabel.Text = body;
        SuggestionLabel.Text = suggestion;
        PrimaryMessageButton.Text = buttonText;
        PrimaryMessageButton.CommandParameter = isInstall ? "install" : "open";
    }

    private async void OnPrimaryMessageClicked(object? sender, EventArgs e)
    {
        if (string.Equals(PrimaryMessageButton.CommandParameter as string, "install", StringComparison.Ordinal))
        {
            await InstallCurrentPackageAsync();
        }
        else
        {
            await ChooseApplicationAsync();
        }
    }

    private async void OnOpenWithClicked(object? sender, EventArgs e)
    {
        if (_isPackage)
        {
            await InstallCurrentPackageAsync();
        }
        else
        {
            await ChooseApplicationAsync();
        }
    }

    private async Task ChooseApplicationAsync()
    {
        try
        {
            var options = await _externalOpener.GetOpenOptionsAsync(
                _currentPath,
                _fileType.MimeType);
            var labels = options.Select(option =>
                option.IsRecommended ? $"推荐 · {option.Label}" : option.Label).ToList();
            labels.Add("其他应用…");
            var selection = await DisplayActionSheetAsync(
                $"选择打开方式\n{GetSuggestion(_fileType.Category)}",
                "取消",
                null,
                labels.ToArray());
            if (string.IsNullOrWhiteSpace(selection) || selection == "取消")
            {
                return;
            }

            if (selection == "其他应用…")
            {
                await _externalOpener.OpenWithAsync(
                    _currentPath,
                    _displayName,
                    _fileType.MimeType);
                return;
            }

            var index = labels.IndexOf(selection);
            await _externalOpener.OpenWithAsync(
                _currentPath,
                _displayName,
                _fileType.MimeType,
                index >= 0 && index < options.Count ? options[index] : null);
        }
        catch (ExternalFileOpenException exception)
        {
            await DisplayAlertAsync("无法打开", exception.Message, "知道了");
        }
    }

    private async Task InstallCurrentPackageAsync()
    {
        if (_isInstallInProgress)
        {
            return;
        }

        _isInstallInProgress = true;
        PrimaryMessageButton.IsEnabled = false;
        OpenWithButton.IsEnabled = false;
        try
        {
            await _externalOpener.InstallAndroidPackageAsync(
                _currentPath,
                _loadCancellation.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ExternalFileOpenException exception)
        {
            await DisplayAlertAsync("无法安装", exception.Message, "知道了");
        }
        finally
        {
            _isInstallInProgress = false;
            PrimaryMessageButton.IsEnabled = true;
            OpenWithButton.IsEnabled = true;
        }
    }

    private async void OnBackClicked(object? sender, EventArgs e)
    {
        await GoBackAsync();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = GoBackAsync();
        return true;
    }

    private async Task GoBackAsync()
    {
        _loadCancellation.Cancel();
        if (_history.TryPop(out var state))
        {
            _currentPath = state.Path;
            _displayName = state.DisplayName;
            _archiveDepth = state.Depth;
            await OpenCurrentAsync();
            if (_fileType.Category == PreviewCategory.Zip && _archiveListing is not null)
            {
                _archivePrefix = state.ArchivePrefix;
                RenderArchiveRows();
            }

            return;
        }

        if (Navigation.ModalStack.Count > 0 && Navigation.ModalStack.Contains(this))
        {
            await Navigation.PopModalAsync();
        }
        else if (Navigation.NavigationStack.Contains(this))
        {
            await Navigation.PopAsync();
        }
    }

    private void HideContent()
    {
        ContentSlot.Content = null;
        if (_documentView is not null)
        {
            _documentView.Source = null;
        }

        _textView = null;
        _textLabel = null;
        _imageView = null;
        _pdfView = null;
        _documentView = null;
        _archiveView = null;
        _archiveUpButton = null;
        _archivePathLabel = null;
        _archiveCountLabel = null;
        _archiveList = null;
        _messageView = null;
        _messageGlyphLabel = null;
        _messageTitleLabel = null;
        _messageBodyLabel = null;
        _suggestionLabel = null;
        _primaryMessageButton = null;
        NoticeBorder.IsVisible = false;
    }

    private void SetLoading(bool isLoading, string? message = null)
    {
        _isLoading = isLoading;
        LoadingView.IsVisible = isLoading;
        if (isLoading && message is not null)
        {
            LoadingLabel.Text = message;
        }
    }

    private void SetNotice(string? notice)
    {
        NoticeLabel.Text = notice ?? string.Empty;
        NoticeBorder.IsVisible = !string.IsNullOrWhiteSpace(notice);
    }

    private async Task ShowMessageAsync(string title, string body, string suggestion)
    {
        await DisplayAlertAsync(title, $"{body}\n\n{suggestion}", "知道了");
    }

    private static string BuildSubtitle(string description, long size) =>
        $"{description}  ·  {FormatSize(size)}";

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024L * 1024)
        {
            return $"{bytes / 1024d:0.#} KB";
        }

        if (bytes < 1024L * 1024 * 1024)
        {
            return $"{bytes / (1024d * 1024):0.#} MB";
        }

        return $"{bytes / (1024d * 1024 * 1024):0.##} GB";
    }

    private static string GetSuggestion(PreviewCategory category) => category switch
    {
        PreviewCategory.Pdf => "推荐：PDF 阅读器、WPS Office 或 Adobe Acrobat",
        PreviewCategory.Word => "推荐：WPS Office、Microsoft Word 或 Collabora Office",
        PreviewCategory.Spreadsheet => "推荐：WPS Office、Microsoft Excel 或 Collabora Office",
        PreviewCategory.Presentation => "推荐：WPS Office、Microsoft PowerPoint 或 Collabora Office",
        PreviewCategory.Image => "推荐：系统相册或其他图片查看器",
        PreviewCategory.Text or PreviewCategory.Csv => "推荐：文本编辑器或 WPS Office",
        PreviewCategory.Zip or PreviewCategory.Archive => "推荐：ZArchiver、RAR 或其他压缩文件管理器",
        PreviewCategory.Audio or PreviewCategory.Video => "推荐：系统媒体播放器、VLC 或其他播放器",
        PreviewCategory.Package => "推荐：使用 Android 系统安装器",
        _ => "请选择设备上能够识别这种文件的程序；未知类型可能没有合适的应用。"
    };

    private static string GlyphFor(string name)
    {
        return Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => "PDF",
            ".doc" or ".docx" or ".odt" or ".rtf" => "W",
            ".xls" or ".xlsx" or ".csv" or ".ods" => "X",
            ".ppt" or ".pptx" or ".odp" => "P",
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" => "▣",
            ".zip" or ".rar" or ".7z" => "▤",
            ".apk" => "APK",
            ".txt" or ".log" or ".md" => "≡",
            _ => "◇"
        };
    }

    private sealed record NavigationState(
        string Path,
        string DisplayName,
        string ArchivePrefix,
        int Depth);

    private sealed record ArchiveRow(
        string Name,
        string Detail,
        string Glyph,
        bool IsFolder,
        int EntryIndex,
        string FullPath,
        bool IsEncrypted,
        bool IsLink);
}

