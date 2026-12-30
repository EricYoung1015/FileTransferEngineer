using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using FileManager.Service;

namespace FileManager.Maui.Services;

/// <summary>Owns the on-device WebDAV server and its persisted start-up configuration.</summary>
public sealed class PhoneWebDavService : IAsyncDisposable
{
    private const string EnabledKey = "webdav.server.enabled";
    private const string LegacyPasswordKey = "webdav.server.password";
    private const string FixedUserName = "filemanager";
    private const int PreferredPort = 8080;
    private const int LastFallbackPort = 8099;
    private readonly FileChangeNotifier _fileChanges;
    private EmbeddedWebDavServer? _server;
    private string? _currentPassword;

    public PhoneWebDavService(FileChangeNotifier fileChanges)
    {
        ArgumentNullException.ThrowIfNull(fileChanges);
        _fileChanges = fileChanges;
    }

    public event EventHandler? StateChanged;

    public bool IsRunning => _server?.IsRunning == true;

    public int Port => _server?.Port ?? 0;

    public string UserName => FixedUserName;

    public string? CurrentPassword => IsRunning ? _currentPassword : null;

    public bool UsedFallbackPort { get; private set; }

    public string RootPath => Path.Combine(FileSystem.AppDataDirectory, "FileManager");

    public IReadOnlyList<string> Addresses
    {
        get
        {
            var port = Port;
            try
            {
                return GetWifiAddresses()
                    .Select(address => $"http://{address.Address}:{port}/")
                    .ToArray();
            }
            catch
            {
                return [];
            }
        }
    }

    public async Task RestoreAsync()
    {
        if (!Preferences.Default.Get(EnabledKey, false) || IsRunning)
        {
            return;
        }
        try
        {
            await StartAsync();
        }
        catch (FileOperationException)
        {
            // Wi-Fi may still be connecting. The settings page can start it manually.
        }
    }

    public async Task StartAsync()
    {
        await StopCoreAsync();
        var wifiAddress = GetWifiAddresses().FirstOrDefault()?.Address;
        if (wifiAddress is null)
        {
            throw new FileOperationException(
                FileOperationErrorKind.NetworkError,
                "未检测到已连接的 Wi‑Fi。此服务只允许通过 Wi‑Fi 使用，不会监听 SIM 移动网络。");
        }
        var password = RandomNumberGenerator.GetInt32(0, 10000).ToString("D4");
        EmbeddedWebDavServer? server = null;
        var selectedPort = PreferredPort;
        for (var port = PreferredPort; port <= LastFallbackPort; port++)
        {
            var candidate = new EmbeddedWebDavServer(
                RootPath,
                port,
                FixedUserName,
                password,
                _fileChanges.Notify);
            try
            {
                await candidate.StartAsync(port, wifiAddress);
                server = candidate;
                selectedPort = port;
                break;
            }
            catch (FileOperationException)
            {
                await candidate.DisposeAsync();
            }
        }
        if (server is null)
        {
            server = new EmbeddedWebDavServer(
                RootPath,
                0,
                FixedUserName,
                password,
                _fileChanges.Notify);
            await server.StartAsync(0, wifiAddress);
            selectedPort = server.Port;
        }
        _server = server;
        UsedFallbackPort = selectedPort != PreferredPort;
        _currentPassword = password;
        Preferences.Default.Set(EnabledKey, true);
        SecureStorage.Default.Remove(LegacyPasswordKey);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task StopAsync()
    {
        await StopCoreAsync();
        Preferences.Default.Set(EnabledKey, false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task StopCoreAsync()
    {
        if (_server is not null)
        {
            await _server.StopAsync();
            await _server.DisposeAsync();
            _server = null;
        }
        _currentPassword = null;
        UsedFallbackPort = false;
    }

    private static IReadOnlyList<UnicastIPAddressInformation> GetWifiAddresses()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up &&
                              (network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ||
                               network.Name.StartsWith("wlan", StringComparison.OrdinalIgnoreCase)))
            .SelectMany(network => network.GetIPProperties().UnicastAddresses)
            .Where(address => address.Address.AddressFamily ==
                              System.Net.Sockets.AddressFamily.InterNetwork &&
                              !IPAddress.IsLoopback(address.Address))
            .GroupBy(address => address.Address.ToString(), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
    }

    public async ValueTask DisposeAsync()
    {
        await StopCoreAsync();
    }
}
