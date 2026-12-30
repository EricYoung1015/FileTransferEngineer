using System.Collections.Specialized;
using FileManager.Service;
using FileManager.Maui.ViewModels;
using FileManager.Maui.Models;

namespace FileManager.Maui.Views;

public partial class FileManagerView : ContentView
{
    private const double MaximumContentWidth = 960;
    private const int FileGridColumns = 3;
    private const double FileTileHeight = 174;
    private const double FileTileSpacing = 18;
    private readonly FileManagerViewModel _viewModel;
    private FileRow? _dragSource;
    private bool _footerUpdateScheduled;

    public FileManagerView(LocalFileService service)
    {
        InitializeComponent();
        _viewModel = new FileManagerViewModel(service);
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
        if (sender is not DragGestureRecognizer ||
            row is null ||
            !_viewModel.CanInteract)
        {
            e.Cancel = true;
            return;
        }

        ClearDropTargets();
        _dragSource = row;
        e.Data.Text = row.Name;
        e.Data.Properties.Add("FileManager.RelativePath", row.Entry.RelativePath);
    }

    private void OnFolderDragOver(object? sender, DragEventArgs e)
    {
        var target = GetRow(sender);
        var canDrop = _viewModel.CanDrop(_dragSource, target);

        ClearDropTargets(target);
        if (target is not null)
        {
            target.IsDropTarget = canDrop;
        }

        e.AcceptedOperation = canDrop
            ? DataPackageOperation.Copy
            : DataPackageOperation.None;
    }

    private void OnFolderDragLeave(object? sender, DragEventArgs e)
    {
        if (GetRow(sender) is { } target)
        {
            target.IsDropTarget = false;
        }
    }

    private void OnRowClicked(object? sender, EventArgs e)
    {
        if (sender is not Button { BindingContext: FileRow row })
        {
            return;
        }

        _viewModel.OpenEntryCommand.Execute(row);
    }

    private void OnItemTapped(object? sender, TappedEventArgs e)
    {
        if (GetRow(sender) is { } row)
        {
            _viewModel.OpenEntryCommand.Execute(row);
        }
    }

    private void OnItemActionsTapped(object? sender, TappedEventArgs e)
    {
        if (GetRow(sender) is { } row)
        {
            _viewModel.ShowItemActionsCommand.Execute(row);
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
        ClearDropTargets();
        await _viewModel.MoveByDropAsync(source, target);
    }

    private void OnItemDropCompleted(object? sender, DropCompletedEventArgs e)
    {
        _dragSource = null;
        ClearDropTargets();
    }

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

    private void ClearDropTargets(FileRow? except = null)
    {
        foreach (var item in _viewModel.Entries)
        {
            if (!ReferenceEquals(item, except))
            {
                item.IsDropTarget = false;
            }
        }
    }
}
