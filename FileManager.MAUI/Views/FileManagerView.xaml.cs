using FileManager.Service;
using FileManager.Maui.ViewModels;

namespace FileManager.Maui.Views;

public partial class FileManagerView : ContentView
{
    private readonly FileManagerViewModel _viewModel;

    public FileManagerView(LocalFileService service)
    {
        InitializeComponent();
        _viewModel = new FileManagerViewModel(service);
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
}
