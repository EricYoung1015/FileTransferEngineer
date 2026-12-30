using System.Collections.Specialized;
using FileManager.Service;
using FileManager.Maui.Services;
using FileManager.Maui.ViewModels;
using FileManager.Maui.Models;
#if ANDROID
using FileManager.Maui.Platforms.Android;
#endif

namespace FileManager.Maui.Views;

public partial class FileManagerView : ContentView
{
    private const double MaximumContentWidth = 960;
    private const int FileGridColumns = 3;
    private const double FileTileHeight = 174;
    private const double FileTileSpacing = 18;
    private const string FileRowTileStyleId = "FileRowTile";
    private readonly FileManagerViewModel _viewModel;
    private FileRow? _dragSource;
    private VisualElement? _dragSourceTile;
    private FileRow? _highlightedDropRow;
    private VisualElement? _highlightedDropTile;
    private IDisposable? _dragShadow;
    private bool _dropAccepted;
    private DateTimeOffset _tapNotBefore;
    private bool _footerUpdateScheduled;

    public FileManagerView(
        LocalFileService service,
        IncomingImportTracker incomingImports,
        FileChangeNotifier fileChanges,
        IExternalFileOpener externalFileOpener,
        IFilePreviewNavigator previewNavigator)
    {
        InitializeComponent();
        _viewModel = new FileManagerViewModel(
            service,
            incomingImports,
            fileChanges,
            externalFileOpener,
            previewNavigator);
        _viewModel.VisibleEntries.CollectionChanged += OnEntriesChanged;
        BindingContext = _viewModel;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public FileManagerViewModel ViewModel => _viewModel;

    private async void OnLoaded(object? sender, EventArgs e)
    {
        await _viewModel.ActivateAsync();
    }

    private void OnUnloaded(object? sender, EventArgs e)
    {
        ResetDragState(restoreSourceTile: true);
        _tapNotBefore = DateTimeOffset.MinValue;
        _viewModel.Deactivate();
    }

    private void OnSizeChanged(object? sender, EventArgs e)
    {
        if (Width <= 0)
        {
            return;
        }

        if (Width > MaximumContentWidth)
        {
            LayoutFrame.HorizontalOptions = LayoutOptions.Center;
            LayoutFrame.WidthRequest = MaximumContentWidth;
        }
        else
        {
            LayoutFrame.HorizontalOptions = LayoutOptions.Fill;
            LayoutFrame.WidthRequest = -1;
        }

        ScheduleFooterUpdate();
    }

    private void OnEntriesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        ScheduleFooterUpdate();
    }

    private void OnListSizeChanged(object? sender, EventArgs e)
    {
        ScheduleFooterUpdate();
    }

    private void ScheduleFooterUpdate()
    {
        if (_footerUpdateScheduled)
        {
            return;
        }

        _footerUpdateScheduled = true;
        Dispatcher.Dispatch(() =>
        {
            _footerUpdateScheduled = false;
            UpdateListFooterHeight();
        });
    }

    private void UpdateListFooterHeight()
    {
        if (ListHost.Height <= 0 || _viewModel.VisibleEntries.Count == 0)
        {
            _viewModel.SetListFooterHeight(0);
            return;
        }

        var rows = (_viewModel.VisibleEntries.Count + FileGridColumns - 1) /
                   FileGridColumns;
        var usedHeight = rows * FileTileHeight +
                         Math.Max(0, rows - 1) * FileTileSpacing;
        _viewModel.SetListFooterHeight(
            Math.Max(0, Math.Floor(ListHost.Height - usedHeight - 1)));
    }

    private void OnItemDragStarting(object? sender, DragStartingEventArgs e)
    {
        var row = GetRow(sender);
        if (row is null ||
            row.IsPinned ||
            !_viewModel.CanInteract)
        {
            e.Cancel = true;
            return;
        }

        ClearDropTargets();
        _dragSource = row;
        _dragSourceTile = GetRowTile(sender);
        _dropAccepted = false;
        _tapNotBefore = DateTimeOffset.MaxValue;
        e.Data.Text = row.Name;
        e.Data.Properties.Add("FileManager.RelativePath", row.Entry.RelativePath);

#if ANDROID
        ConfigureAndroidDragShadow(e);
#endif

        if (_dragSourceTile is not null)
        {
            _ = AnimateDragLiftAsync(_dragSourceTile);
        }
    }

    private void OnFolderDragOver(object? sender, DragEventArgs e)
    {
        var target = GetRow(sender);
        var canDrop = _viewModel.CanDrop(_dragSource, target);
        UpdateDropTarget(target, GetRowTile(sender), canDrop);

        e.AcceptedOperation = canDrop
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private void OnFolderDragLeave(object? sender, DragEventArgs e)
    {
        if (GetRow(sender) is { } target &&
            ReferenceEquals(target, _highlightedDropRow))
        {
            ClearDropTargets();
        }
    }

    private void OnRowClicked(object? sender, EventArgs e)
    {
        if (IsTapSuppressed ||
            sender is not Button { BindingContext: FileRow row })
        {
            return;
        }

        if (_viewModel.IsSelectionMode)
        {
            _viewModel.SetRowSelected(row, !row.IsSelected);
            return;
        }

        _viewModel.OpenEntryCommand.Execute(row);
    }

    private void OnItemTapped(object? sender, TappedEventArgs e)
    {
        if (!IsTapSuppressed && GetRow(sender) is { } row)
        {
            if (_viewModel.IsSelectionMode)
            {
                _viewModel.SetRowSelected(row, !row.IsSelected);
                return;
            }

            _viewModel.OpenEntryCommand.Execute(row);
        }
    }

    private void OnItemActionsTapped(object? sender, TappedEventArgs e)
    {
        if (!IsTapSuppressed && GetRow(sender) is { } row)
        {
            if (_viewModel.IsSelectionMode)
            {
                return;
            }

            _viewModel.ShowItemActionsCommand.Execute(row);
        }
    }

    private void OnSelectionCheckedChanged(object? sender, CheckedChangedEventArgs e)
    {
        if (GetRow(sender) is { } row)
        {
            _viewModel.SetRowSelected(row, e.Value);
        }
    }

    private async void OnFolderDrop(object? sender, DropEventArgs e)
    {
        var target = GetRow(sender);
        var source = _dragSource;
        if (!_viewModel.CanDrop(source, target) || source is null || target is null)
        {
            ClearDropTargets();
            return;
        }

        e.Handled = true;
        _dropAccepted = true;
        _tapNotBefore = DateTimeOffset.UtcNow.AddMilliseconds(500);
        var sourceTile = _dragSourceTile;
        ClearDropTargets();
        await _viewModel.MoveByDropAsync(source, target);
        if (sourceTile is not null && _viewModel.Entries.Contains(source))
        {
            _ = AnimateDragReturnAsync(sourceTile);
        }
    }

    private void OnItemDropCompleted(object? sender, DropCompletedEventArgs e)
    {
        _tapNotBefore = DateTimeOffset.UtcNow.AddMilliseconds(500);
        ResetDragState(restoreSourceTile: !_dropAccepted);
    }

#if ANDROID
    private void ConfigureAndroidDragShadow(DragStartingEventArgs e)
    {
        if (_dragSourceTile?.Handler?.PlatformView is not Android.Views.View sourceTile ||
            e.PlatformArgs is not PlatformDragStartingEventArgs platformArgs)
        {
            return;
        }

        var tileLocation = new int[2];
        sourceTile.GetLocationOnScreen(tileLocation);
        var gestureSource = platformArgs.Sender;
        var gestureLocation = new int[2];
        gestureSource.GetLocationOnScreen(gestureLocation);
        var touchX = platformArgs.MotionEvent.GetX() +
                     gestureLocation[0] - tileLocation[0];
        var density = Math.Max(
            1f,
            sourceTile.Resources?.DisplayMetrics?.Density ?? 1f);

        DisposeDragShadow();
        var shadow = FileTileDragShadow.Create(
            sourceTile,
            AppThemeService.GetEffectiveTheme() == AppTheme.Dark,
            density,
            touchX);
        _dragShadow = shadow;
        platformArgs.SetDragShadowBuilder(shadow);
    }
#endif

    private void UpdateDropTarget(
        FileRow? target,
        VisualElement? targetTile,
        bool canDrop)
    {
        if (target is null || !canDrop)
        {
            ClearDropTargets();
            return;
        }

        foreach (var item in _viewModel.Entries)
        {
            item.IsDropTarget = ReferenceEquals(item, target);
        }

        if (ReferenceEquals(target, _highlightedDropRow))
        {
            return;
        }

        RestoreHighlightedDropTarget();
        _highlightedDropRow = target;
        _highlightedDropTile = targetTile;
        if (targetTile is not null)
        {
            _ = AnimateDropTargetHoverAsync(targetTile);
        }
    }

    private async Task AnimateDragLiftAsync(VisualElement tile)
    {
        try
        {
            tile.CancelAnimations();
            tile.AnchorX = 0.5;
            tile.AnchorY = 0.5;
            await Task.WhenAll(
                tile.ScaleToAsync(0.86, 460, Easing.SpringOut),
                tile.FadeToAsync(0.16, 130, Easing.CubicOut),
                tile.RotateToAsync(-1.4, 220, Easing.CubicOut));
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static async Task AnimateDragReturnAsync(VisualElement tile)
    {
        try
        {
            tile.CancelAnimations();
            await Task.WhenAll(
                tile.ScaleToAsync(1, 520, Easing.SpringOut),
                tile.FadeToAsync(1, 180, Easing.CubicOut),
                tile.RotateToAsync(0, 480, Easing.SpringOut));
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static async Task AnimateDropTargetHoverAsync(VisualElement tile)
    {
        try
        {
            tile.CancelAnimations();
            tile.AnchorX = 0.5;
            tile.AnchorY = 0.5;
            await Task.WhenAll(
                tile.ScaleToAsync(1.03, 380, Easing.SpringOut),
                tile.RotateToAsync(0.7, 340, Easing.SpringOut));
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private static async Task AnimateDropTargetReturnAsync(VisualElement tile)
    {
        try
        {
            tile.CancelAnimations();
            await Task.WhenAll(
                tile.ScaleToAsync(1, 380, Easing.SpringOut),
                tile.RotateToAsync(0, 340, Easing.SpringOut));
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void RestoreHighlightedDropTarget()
    {
        if (_highlightedDropTile is { } tile)
        {
            _ = AnimateDropTargetReturnAsync(tile);
        }

        _highlightedDropRow = null;
        _highlightedDropTile = null;
    }

    private void ResetDragState(bool restoreSourceTile)
    {
        var sourceTile = _dragSourceTile;
        _dragSource = null;
        _dragSourceTile = null;
        _dropAccepted = false;
        DisposeDragShadow();
        ClearDropTargets();

        if (restoreSourceTile && sourceTile is not null)
        {
            _ = AnimateDragReturnAsync(sourceTile);
        }
    }

    private void DisposeDragShadow()
    {
        _dragShadow?.Dispose();
        _dragShadow = null;
    }

    private bool IsTapSuppressed => DateTimeOffset.UtcNow < _tapNotBefore;

    private static FileRow? GetRow(object? sender)
    {
        var current = sender as Element;
        while (current is not null)
        {
            if (current.BindingContext is FileRow row)
            {
                return row;
            }

            current = current.Parent;
        }

        return null;
    }

    private static VisualElement? GetRowTile(object? sender)
    {
        var current = sender as Element;
        while (current is not null)
        {
            if (current is Border { StyleId: FileRowTileStyleId } tile)
            {
                return tile;
            }

            current = current.Parent;
        }

        return null;
    }

    private void ClearDropTargets()
    {
        foreach (var item in _viewModel.Entries)
        {
            item.IsDropTarget = false;
        }

        RestoreHighlightedDropTarget();
    }
}
