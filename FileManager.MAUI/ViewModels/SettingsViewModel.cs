using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileManager.Maui.Services;
using FileManager.Service;

namespace FileManager.Maui.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly PhoneWebDavService _server;
    private string _selectedMode = AppThemeService.GetSavedMode();
    private bool _isBusy;
    private string _message = string.Empty;

    public SettingsViewModel(PhoneWebDavService server)
    {
        _server = server;
        _server.StateChanged += OnServerStateChanged;
        RefreshView();
    }

    public ObservableCollection<string> Addresses { get; } = [];
    public string SystemCheck => _selectedMode == "System" ? "✓" : string.Empty;
    public string LightCheck => _selectedMode == "Light" ? "✓" : string.Empty;
    public string DarkCheck => _selectedMode == "Dark" ? "✓" : string.Empty;
    public bool IsRunning => _server.IsRunning;
    public bool IsNotRunning => !IsRunning;
    public string ToggleServerText => IsRunning ? "停止 WebDAV 服务" : "启动 WebDAV 服务";
    public bool IsNotBusy => !IsBusy;
    public bool IsBusy { get => _isBusy; set { if (SetProperty(ref _isBusy, value)) OnPropertyChanged(nameof(IsNotBusy)); } }
    public string UserName => _server.UserName;
    public string DynamicPassword => _server.CurrentPassword ?? "----";
    public bool IsFallbackPortVisible => IsRunning && _server.UsedFallbackPort;
    public string Message { get => _message; set { if (SetProperty(ref _message, value)) OnPropertyChanged(nameof(IsMessageVisible)); } }
    public bool IsMessageVisible => !string.IsNullOrEmpty(Message);

    public void RefreshView()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsNotRunning));
        OnPropertyChanged(nameof(ToggleServerText));
        OnPropertyChanged(nameof(UserName));
        OnPropertyChanged(nameof(DynamicPassword));
        OnPropertyChanged(nameof(IsFallbackPortVisible));
        RefreshAddresses();
    }

    [RelayCommand]
    private async Task ToggleServerAsync()
    {
        if (IsRunning)
        {
            await _server.StopAsync();
            Message = string.Empty;
            RefreshView();
            return;
        }

        IsBusy = true;
        Message = string.Empty;
        try
        {
            await _server.StartAsync();
            RefreshView();
        }
        catch (FileOperationException exception)
        {
            Message = exception.Message;
        }
        catch
        {
            Message = "无法启动服务，请确认已连接 Wi‑Fi 后重试。";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task GoBackAsync()
    {
        if (Shell.Current is { } shell) await shell.GoToAsync("..");
    }

    [RelayCommand] private void SelectSystemTheme() => SelectTheme("System");
    [RelayCommand] private void SelectLightTheme() => SelectTheme("Light");
    [RelayCommand] private void SelectDarkTheme() => SelectTheme("Dark");

    private void SelectTheme(string mode)
    {
        AppThemeService.Apply(mode);
        _selectedMode = mode;
        OnPropertyChanged(nameof(SystemCheck));
        OnPropertyChanged(nameof(LightCheck));
        OnPropertyChanged(nameof(DarkCheck));
    }

    private void OnServerStateChanged(object? sender, EventArgs e) =>
        MainThread.BeginInvokeOnMainThread(RefreshView);

    private void RefreshAddresses()
    {
        Addresses.Clear();
        if (IsRunning)
        {
            foreach (var address in _server.Addresses) Addresses.Add(address);
        }
    }
}
