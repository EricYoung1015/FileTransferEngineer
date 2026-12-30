using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security;
using System.Security.Cryptography;
using System.Text;

namespace FileManager.Service;

/// <summary>
/// A dependency-free WebDAV class 1 server intended for a trusted local network.
/// The owner binds it to the current Wi-Fi address before starting it.
/// </summary>
public sealed partial class EmbeddedWebDavServer : IAsyncDisposable
{
    private readonly string _root;
    private readonly string _rootPrefix;
    private readonly string _userName;
    private readonly string _password;
    private readonly Action? _onFilesChanged;
    private readonly LocalFileService _browserFiles;
    private readonly ConcurrentDictionary<string, BrowserOperation> _browserOperations = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _browserSessions = new();
    private readonly ConcurrentDictionary<string, LoginState> _loginStates = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cancellation;
    private Task? _acceptLoop;

    public EmbeddedWebDavServer(
        string rootDirectory,
        int port,
        string userName,
        string password,
        Action? onFilesChanged = null)
    {
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrEmpty(password);
        if (userName.Contains(':'))
        {
            throw new ArgumentException("用户名不能包含冒号。", nameof(userName));
        }

        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _rootPrefix = Path.EndsInDirectorySeparator(_root)
            ? _root
            : _root + Path.DirectorySeparatorChar;
        _browserFiles = new LocalFileService(_root);
        _userName = userName;
        _password = password;
        _onFilesChanged = onFilesChanged;
    }

    public bool IsRunning => _listener is not null;

    public int Port { get; private set; }

    public Task StartAsync(
        int port,
        IPAddress? bindAddress = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_cancellation?.IsCancellationRequested == true, this);
        if (_listener is not null)
        {
            throw new InvalidOperationException("WebDAV 服务已经在运行。");
        }
        Directory.CreateDirectory(_root);
        var listener = new TcpListener(bindAddress ?? IPAddress.Any, port);
        try
        {
            listener.Start();
        }
        catch (SocketException exception)
        {
            throw new FileOperationException(
                FileOperationErrorKind.NetworkError, $"无法监听端口 {port}，请换一个端口后重试。", exception);
        }

        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _listener = listener;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _acceptLoop = AcceptLoopAsync(listener, _cancellation.Token);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_listener is null)
        {
            return;
        }
        _cancellation?.Cancel();
        _listener.Stop();
        var loop = _acceptLoop;
        _listener = null;
        _acceptLoop = null;
        if (loop is not null)
        {
            try { await loop; } catch (OperationCanceledException) { } catch (SocketException) { }
        }
        var operations = _browserOperations.Values
            .Select(operation => operation.Completion)
            .ToArray();
        if (operations.Length > 0)
        {
            try { await Task.WhenAll(operations); } catch (OperationCanceledException) { }
        }
        _cancellation?.Dispose();
        _cancellation = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), CancellationToken.None);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            client.NoDelay = true;
            await using var stream = client.GetStream();
            try
            {
                var request = await ReadRequestAsync(stream, cancellationToken);
                if (request is null)
                {
                    return;
                }
                var remoteAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "unknown";
                if (request.Method == "POST" && request.Target.Split('?', 2)[0] == "/_fte/login")
                {
                    await HandleBrowserLoginAsync(stream, request, remoteAddress, cancellationToken);
                    return;
                }
                if (!IsAuthorized(request))
                {
                    if (request.Method is "GET" or "HEAD" && WantsBrowserPage(request))
                    {
                        var page = WebDavLoginPage.Render();
                        await WriteResponseAsync(
                            stream, 200, "OK", request.Method == "HEAD" ? [] : page, [],
                            [("Content-Type", "text/html; charset=utf-8"),
                             ("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; connect-src 'self'; img-src data:")],
                            cancellationToken);
                        return;
                    }
                    await WriteResponseAsync(
                        stream, 401, "Unauthorized", null, [],
                        [("WWW-Authenticate", "Basic realm=\"文件传输工程师\", charset=\"UTF-8\"")],
                        cancellationToken);
                    return;
                }
                if (request.Target.StartsWith("/_fte/api/", StringComparison.Ordinal))
                {
                    await HandleBrowserApiAsync(stream, request, cancellationToken);
                    return;
                }
                await DispatchAsync(stream, request, cancellationToken);
            }
            catch (OperationCanceledException)
            {
            }
            catch (FileOperationException exception)
            {
                await TryWriteStatusAsync(stream, (int)Map(exception.ErrorKind), exception.Message, cancellationToken);
            }
            catch (UnauthorizedAccessException)
            {
                await TryWriteStatusAsync(stream, 403, "Forbidden", cancellationToken);
            }
            catch (IOException)
            {
                await TryWriteStatusAsync(stream, 507, "Insufficient Storage", cancellationToken);
            }
            catch
            {
                await TryWriteStatusAsync(stream, 500, "Internal Server Error", cancellationToken);
            }
        }
    }

    private async Task DispatchAsync(NetworkStream stream, DavRequest request, CancellationToken token)
    {
        var relative = DecodeTarget(request.Target);
        var path = ResolvePath(relative);
        switch (request.Method)
        {
            case "OPTIONS":
                await WriteResponseAsync(stream, 200, "OK", null, [],
                    [("DAV", "1"), ("MS-Author-Via", "DAV"), ("Accept-Ranges", "bytes")], token);
                break;
            case "PROPFIND":
                await HandlePropFindAsync(stream, request, relative, path, token);
                break;
            case "GET":
            case "HEAD":
                await HandleGetAsync(stream, request, relative, path, token);
                break;
            case "PUT":
                EnsureNotPinnedInbox(relative, "不能替换固定的收件箱。");
                await HandlePutAsync(stream, request, relative, path, token);
                break;
            case "MKCOL":
                Directory.CreateDirectory(path);
                NotifyFilesChanged();
                await WriteResponseAsync(stream, 201, "Created", null, [], [], token);
                break;
            case "DELETE":
                if (relative.Length == 0)
                {
                    throw new FileOperationException(FileOperationErrorKind.InvalidOperation, "不能删除共享根目录。");
                }
                EnsureNotPinnedInbox(relative, "收件箱固定显示，不能删除。");
                DeleteEntry(path);
                NotifyFilesChanged();
                await WriteResponseAsync(stream, 204, "No Content", null, [], [], token);
                break;
            case "MOVE":
            case "COPY":
                await HandleMoveOrCopyAsync(stream, request, relative, path, token);
                break;
            case "LOCK":
                await HandleLockAsync(stream, relative, token);
                break;
            case "UNLOCK":
                await WriteResponseAsync(stream, 204, "No Content", null, [], [], token);
                break;
            default:
                await WriteResponseAsync(stream, 405, "Method Not Allowed", null, [], [], token);
                break;
        }
    }

    private async Task HandlePropFindAsync(
        NetworkStream stream, DavRequest request, string relative, string path, CancellationToken token)
    {
        var depth = request.Headers.GetValueOrDefault("depth") == "0" ? 0 : 1;
        var builder = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><D:multistatus xmlns:D=\"DAV:\">");
        AppendProperties(builder, relative, path);
        if (depth == 1 && Directory.Exists(path))
        {
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }
                var childRelative = relative.Length == 0 ? entry.Name : relative + "/" + entry.Name;
                AppendProperties(builder, childRelative, entry.FullName);
            }
        }
        builder.Append("</D:multistatus>");
        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        await WriteResponseAsync(stream, 207, "Multi-Status", bytes, [], [("Content-Type", "application/xml; charset=utf-8")], token);
    }

    private static void AppendProperties(StringBuilder builder, string relative, string path)
    {
        var isDirectory = Directory.Exists(path);
        var hrefSegments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(Uri.EscapeDataString);
        var href = "/" + string.Join("/", hrefSegments) + (isDirectory && relative.Length > 0 ? "/" : string.Empty);
        builder.Append("<D:response><D:href>").Append(SecurityElement.Escape(href)).Append("</D:href><D:propstat><D:prop>");
        builder.Append("<D:displayname>").Append(SecurityElement.Escape(Path.GetFileName(path))).Append("</D:displayname>");
        if (isDirectory)
        {
            builder.Append("<D:resourcetype><D:collection/></D:resourcetype>");
        }
        else
        {
            var info = new FileInfo(path);
            builder.Append("<D:resourcetype/>");
            builder.Append("<D:getcontentlength>").Append(info.Length.ToString(CultureInfo.InvariantCulture)).Append("</D:getcontentlength>");
            builder.Append("<D:getcontenttype>").Append(SecurityElement.Escape(GetContentType(info.Extension))).Append("</D:getcontenttype>");
            builder.Append("<D:getetag>\"").Append(info.Length.ToString(CultureInfo.InvariantCulture)).Append('-')
                .Append(info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture)).Append("\"</D:getetag>");
        }
        builder.Append("<D:getlastmodified>")
            .Append(File.GetLastWriteTimeUtc(path).ToString("R", CultureInfo.InvariantCulture))
            .Append("</D:getlastmodified>");
        builder.Append("<D:supportedlock><D:lockentry><D:lockscope><D:exclusive/></D:lockscope><D:locktype><D:write/></D:locktype></D:lockentry></D:supportedlock>");
        builder.Append("</D:prop><D:status>HTTP/1.1 200 OK</D:status></D:propstat></D:response>");
    }

    private async Task HandleGetAsync(
        NetworkStream stream, DavRequest request, string relative, string path, CancellationToken token)
    {
        if (Directory.Exists(path))
        {
            if (!request.Target.EndsWith('/'))
            {
                await WriteResponseAsync(stream, 301, "Moved Permanently", null, [],
                    [("Location", "/" + string.Join("/", relative.Split('/').Select(Uri.EscapeDataString)) + "/")], token);
                return;
            }
            var html = WebDavBrowserPage.Render(relative, path);
            await WriteResponseAsync(stream, 200, "OK", request.Method == "HEAD" ? [] : html,
                [], [("Content-Type", "text/html; charset=utf-8")], token);
            return;
        }
        if (!File.Exists(path))
        {
            await WriteResponseAsync(stream, 404, "Not Found", null, [], [], token);
            return;
        }

        var info = new FileInfo(path);
        long offset = 0;
        long length = info.Length;
        var status = 200;
        var extra = new List<(string, string)> { ("Accept-Ranges", "bytes") };
        if (request.Headers.TryGetValue("range", out var range) &&
            range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            var parts = range[6..].Split('-', 2);
            if (long.TryParse(parts[0], out var start) && start >= 0 && start < info.Length)
            {
                offset = start;
                if (parts.Length > 1 && long.TryParse(parts[1], out var end))
                {
                    length = Math.Min(end, info.Length - 1) - start + 1;
                }
                else
                {
                    length = info.Length - start;
                }
                status = 206;
                extra.Add(("Content-Range", $"bytes {offset}-{offset + length - 1}/{info.Length}"));
            }
        }

        var headers = new List<(string, string)> { ("Content-Type", GetContentType(info.Extension)) };
        headers.AddRange(extra);
        if (request.Method == "HEAD")
        {
            await WriteResponseAsync(stream, status, status == 200 ? "OK" : "Partial Content", [], [], headers, token, length);
            return;
        }
        await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, true);
        input.Position = offset;
        await WriteStreamResponseAsync(stream, status, status == 200 ? "OK" : "Partial Content", input, length, headers, token);
    }

    private static byte[] BuildDirectoryPage(string relative, string path)
    {
        var html = new StringBuilder("<!doctype html><meta charset=utf-8><title>文件传输工程师</title><h2>")
            .Append(SecurityElement.Escape("/" + relative)).Append("</h2><ul>");
        if (relative.Length > 0)
        {
            html.Append("<li><a href=\"../\">../</a></li>");
        }
        foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(item => item.Name))
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }
            var name = entry is DirectoryInfo ? entry.Name + "/" : entry.Name;
            html.Append("<li><a href=\"").Append(Uri.EscapeDataString(name.TrimEnd('/')))
                .Append(entry is DirectoryInfo ? "/" : string.Empty).Append("\">")
                .Append(SecurityElement.Escape(name)).Append("</a></li>");
        }
        return Encoding.UTF8.GetBytes(html.Append("</ul>").ToString());
    }

    private async Task HandlePutAsync(
        NetworkStream stream, DavRequest request, string relative, string path, CancellationToken token)
    {
        if (relative.Length == 0 || Directory.Exists(path))
        {
            await WriteResponseAsync(stream, 405, "Method Not Allowed", null, [], [], token);
            return;
        }
        var parent = Path.GetDirectoryName(path);
        if (parent is null || !Directory.Exists(parent))
        {
            await WriteResponseAsync(stream, 409, "Conflict", null, [], [], token);
            return;
        }
        var existed = File.Exists(path);
        var staging = Path.Combine(parent, $".fte-upload-{Guid.NewGuid():N}.tmp");
        try
        {
            if (request.Headers.TryGetValue("expect", out var expectation) &&
                expectation.Contains("100-continue", StringComparison.OrdinalIgnoreCase))
            {
                await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), token);
                await stream.FlushAsync(token);
            }
            await using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                if (request.Headers.TryGetValue("content-length", out var value))
                {
                    if (!long.TryParse(value, out var length) || length < 0)
                    {
                        throw new IOException("Invalid content length.");
                    }
                    await CopyLimitedAsync(stream, output, length, token);
                }
                else
                {
                    await CopyChunkedAsync(stream, output, token);
                }
            }
            File.Move(staging, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(staging); } catch { }
        }
        NotifyFilesChanged();
        await WriteResponseAsync(stream, existed ? 204 : 201, existed ? "No Content" : "Created", null, [], [], token);
    }

    private async Task HandleMoveOrCopyAsync(
        NetworkStream stream, DavRequest request, string relative, string source, CancellationToken token)
    {
        if (request.Method == "MOVE")
        {
            EnsureNotPinnedInbox(relative, "收件箱固定显示，不能移动。");
        }

        if (relative.Length == 0 || !request.Headers.TryGetValue("destination", out var destinationValue) ||
            !Uri.TryCreate(destinationValue, UriKind.Absolute, out var destinationUri))
        {
            await WriteResponseAsync(stream, 400, "Bad Request", null, [], [], token);
            return;
        }
        var destinationRelative = DecodeTarget(destinationUri.AbsolutePath);
        EnsureNotPinnedInbox(destinationRelative, "不能覆盖固定的收件箱。");
        var destination = ResolvePath(destinationRelative);
        if (destinationRelative.Length == 0 ||
            destination.Equals(source, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            await WriteResponseAsync(stream, 403, "Forbidden", null, [], [], token);
            return;
        }
        if (!File.Exists(source) && !Directory.Exists(source))
        {
            await WriteResponseAsync(stream, 404, "Not Found", null, [], [], token);
            return;
        }
        var overwrite = !request.Headers.TryGetValue("overwrite", out var overwriteValue) ||
                        !overwriteValue.Equals("F", StringComparison.OrdinalIgnoreCase);
        if ((File.Exists(destination) || Directory.Exists(destination)) && !overwrite)
        {
            await WriteResponseAsync(stream, 412, "Precondition Failed", null, [], [], token);
            return;
        }
        var parent = Path.GetDirectoryName(destination);
        if (parent is null || !Directory.Exists(parent))
        {
            await WriteResponseAsync(stream, 409, "Conflict", null, [], [], token);
            return;
        }
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            DeleteEntry(destination);
            token.ThrowIfCancellationRequested();
        }

        if (request.Method == "MOVE")
        {
            if (Directory.Exists(source)) Directory.Move(source, destination);
            else File.Move(source, destination);
        }
        else if (Directory.Exists(source))
        {
            CopyDirectory(source, destination);
        }
        else
        {
            File.Copy(source, destination);
        }
        NotifyFilesChanged();
        await WriteResponseAsync(stream, 201, "Created", null, [], [], token);
    }

    private static async Task HandleLockAsync(NetworkStream stream, string relative, CancellationToken token)
    {
        var tokenValue = "opaquelocktoken:" + Guid.NewGuid();
        var href = "/" + string.Join("/", relative.Split('/').Select(Uri.EscapeDataString));
        var xml = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><D:prop xmlns:D=\"DAV:\"><D:lockdiscovery><D:activelock>" +
                  "<D:locktype><D:write/></D:locktype><D:lockscope><D:exclusive/></D:lockscope><D:depth>infinity</D:depth>" +
                  $"<D:owner/><D:timeout>Second-3600</D:timeout><D:locktoken><D:href>{tokenValue}</D:href></D:locktoken>" +
                  $"<D:lockroot><D:href>{SecurityElement.Escape(href)}</D:href></D:lockroot></D:activelock></D:lockdiscovery></D:prop>";
        await WriteResponseAsync(stream, 200, "OK", Encoding.UTF8.GetBytes(xml), [],
            [("Content-Type", "application/xml; charset=utf-8"), ("Lock-Token", "<" + tokenValue + ">")], token);
    }

    private static async Task CopyLimitedAsync(Stream input, Stream output, long length, CancellationToken token)
    {
        var buffer = new byte[81920];
        while (length > 0)
        {
            var read = await input.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length)), token);
            if (read == 0) throw new IOException("Upload ended early.");
            await output.WriteAsync(buffer.AsMemory(0, read), token);
            length -= read;
        }
    }

    private static async Task CopyChunkedAsync(Stream input, Stream output, CancellationToken token)
    {
        while (true)
        {
            var line = await ReadHeaderLineAsync(input, token);
            var size = int.Parse(line.Split(';')[0].Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (size == 0)
            {
                return;
            }
            var buffer = new byte[size];
            await input.ReadExactlyAsync(buffer, token);
            await output.WriteAsync(buffer, token);
            await ReadHeaderLineAsync(input, token);
        }
    }

    private static void DeleteEntry(string path)
    {
        if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
        else if (Directory.Exists(path))
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(path, recursive: true);
        }
        else
        {
            throw new FileOperationException(FileOperationErrorKind.NotFound, "项目不存在。");
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)));
        }
    }

    private string ResolvePath(string relative)
    {
        if (relative.Length == 0)
        {
            return _root;
        }
        var segments = relative.Split('/');
        if (segments.Any(segment => segment is "" or "." or ".." || segment.IndexOfAny(['\0', '\\']) >= 0))
        {
            throw new FileOperationException(FileOperationErrorKind.InvalidPath, "路径无效。");
        }
        var path = Path.GetFullPath(Path.Combine([_root, .. segments]));
        if (!path.StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase) &&
            !path.Equals(_root, StringComparison.OrdinalIgnoreCase))
        {
            throw new FileOperationException(FileOperationErrorKind.InvalidPath, "路径超出了共享目录。");
        }
        return path;
    }

    private static string DecodeTarget(string target)
    {
        var path = target;
        if (Uri.TryCreate(target, UriKind.Absolute, out var absolute))
        {
            path = absolute.AbsolutePath;
        }
        var query = path.IndexOf('?');
        if (query >= 0) path = path[..query];
        try
        {
            return Uri.UnescapeDataString(path).Trim('/');
        }
        catch (UriFormatException exception)
        {
            throw new FileOperationException(FileOperationErrorKind.InvalidPath, "请求路径无效。", exception);
        }
    }

    private static void EnsureNotPinnedInbox(string relative, string message)
    {
        if (string.Equals(
                relative,
                IncomingFileImportService.InboxDirectoryName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                message);
        }
    }

    private void NotifyFilesChanged()
    {
        try
        {
            _onFilesChanged?.Invoke();
        }
        catch
        {
            // A UI refresh failure must not make a completed file operation fail.
        }
    }

    private bool IsAuthorized(DavRequest request)
    {
        if (IsAuthorizedBasic(request.Headers.GetValueOrDefault("authorization")))
        {
            return true;
        }
        var cookie = request.Headers.GetValueOrDefault("cookie");
        if (string.IsNullOrEmpty(cookie))
        {
            return false;
        }
        foreach (var part in cookie.Split(';'))
        {
            var pair = part.Trim().Split('=', 2);
            if (pair.Length == 2 && pair[0] == "fte_session" &&
                _browserSessions.TryGetValue(pair[1], out var expires) && expires > DateTimeOffset.UtcNow)
            {
                return true;
            }
        }
        return false;
    }

    private async Task HandleBrowserLoginAsync(
        NetworkStream stream, DavRequest request, string remoteAddress, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        if (_loginStates.TryGetValue(remoteAddress, out var state) && state.BlockedUntil > now)
        {
            await WriteResponseAsync(stream, 429, "Too Many Requests", "稍后再试"u8.ToArray(), [],
                [("Content-Type", "text/plain; charset=utf-8")], cancellationToken);
            return;
        }
        if (!long.TryParse(request.Headers.GetValueOrDefault("content-length"), out var length) ||
            length is < 1 or > 16)
        {
            await WriteResponseAsync(stream, 400, "Bad Request", null, [], [], cancellationToken);
            return;
        }
        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        var supplied = Encoding.ASCII.GetString(body);
        if (!PinMatches(supplied))
        {
            var failures = (state?.Failures ?? 0) + 1;
            _loginStates[remoteAddress] = new LoginState(
                failures >= 5 ? 0 : failures, failures >= 5 ? now.AddSeconds(30) : DateTimeOffset.MinValue);
            await WriteResponseAsync(stream, 401, "Unauthorized", null, [], [], cancellationToken);
            return;
        }

        _loginStates.TryRemove(remoteAddress, out _);
        foreach (var expired in _browserSessions.Where(item => item.Value <= now).Select(item => item.Key).ToArray())
        {
            _browserSessions.TryRemove(expired, out _);
        }
        var session = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _browserSessions[session] = now.AddHours(12);
        await WriteResponseAsync(stream, 200, "OK", "ok"u8.ToArray(), [],
            [("Content-Type", "text/plain; charset=utf-8"),
             ("Set-Cookie", $"fte_session={session}; Path=/; HttpOnly; SameSite=Strict; Max-Age=43200")],
            cancellationToken);
    }

    private bool PinMatches(string supplied)
    {
        return CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(supplied)),
            SHA256.HashData(Encoding.UTF8.GetBytes(_password)));
    }

    private static bool WantsBrowserPage(DavRequest request)
    {
        var accept = request.Headers.GetValueOrDefault("accept") ?? string.Empty;
        return request.Headers.GetValueOrDefault("sec-fetch-mode") == "navigate" ||
               accept.Contains("text/html", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsAuthorizedBasic(string? header)
    {
        if (header is null || !header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        try
        {
            var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..].Trim()));
            var separator = decoded.IndexOf(':');
            if (separator < 0) return false;
            var user = decoded[..separator];
            var password = decoded[(separator + 1)..];
            return CryptographicOperations.FixedTimeEquals(
                       SHA256.HashData(Encoding.UTF8.GetBytes(user)),
                       SHA256.HashData(Encoding.UTF8.GetBytes(_userName))) &
                   PinMatches(password);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static async Task<DavRequest?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var first = await ReadHeaderLineAsync(stream, token);
        if (first.Length == 0) return null;
        var parts = first.Split(' ', 3);
        if (parts.Length < 2) throw new IOException("Invalid request line.");
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        while (true)
        {
            var line = await ReadHeaderLineAsync(stream, token);
            if (line.Length == 0) break;
            var colon = line.IndexOf(':');
            if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            if (headers.Count > 128) throw new IOException("Too many headers.");
        }
        return new DavRequest(parts[0].ToUpperInvariant(), parts[1], headers);
    }

    private static async Task<string> ReadHeaderLineAsync(Stream stream, CancellationToken token)
    {
        using var buffer = new MemoryStream();
        var one = new byte[1];
        while (buffer.Length < 65536)
        {
            var read = await stream.ReadAsync(one, token);
            if (read == 0) return buffer.Length == 0 ? string.Empty : Encoding.UTF8.GetString(buffer.ToArray());
            if (one[0] == '\n')
            {
                var bytes = buffer.ToArray();
                var length = bytes.Length > 0 && bytes[^1] == '\r' ? bytes.Length - 1 : bytes.Length;
                return Encoding.UTF8.GetString(bytes, 0, length);
            }
            buffer.WriteByte(one[0]);
        }
        throw new IOException("HTTP header is too large.");
    }

    private static async Task WriteResponseAsync(
        NetworkStream stream,
        int status,
        string reason,
        byte[]? body,
        IReadOnlyCollection<(string Name, string Value)> _,
        IReadOnlyCollection<(string Name, string Value)> headers,
        CancellationToken token,
        long? explicitLength = null)
    {
        body ??= [];
        var builder = new StringBuilder($"HTTP/1.1 {status} {reason}\r\n");
        builder.Append("Connection: close\r\nDate: ")
            .Append(DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture)).Append("\r\n");
        AppendNoCacheHeaders(builder);
        foreach (var (name, value) in headers) builder.Append(name).Append(": ").Append(value).Append("\r\n");
        builder.Append("Content-Length: ").Append((explicitLength ?? body.Length).ToString(CultureInfo.InvariantCulture)).Append("\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), token);
        if (body.Length > 0) await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    private static async Task WriteStreamResponseAsync(
        NetworkStream stream, int status, string reason, Stream body, long length,
        IReadOnlyCollection<(string Name, string Value)> headers, CancellationToken token)
    {
        var builder = new StringBuilder($"HTTP/1.1 {status} {reason}\r\nConnection: close\r\nDate: ")
            .Append(DateTimeOffset.UtcNow.ToString("R", CultureInfo.InvariantCulture)).Append("\r\n");
        AppendNoCacheHeaders(builder);
        foreach (var (name, value) in headers) builder.Append(name).Append(": ").Append(value).Append("\r\n");
        builder.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(builder.ToString()), token);
        var buffer = new byte[81920];
        long remaining = length;
        while (remaining > 0)
        {
            var read = await body.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), token);
            if (read == 0) break;
            await stream.WriteAsync(buffer.AsMemory(0, read), token);
            remaining -= read;
        }
        await stream.FlushAsync(token);
    }

    private static void AppendNoCacheHeaders(StringBuilder builder)
    {
        builder.Append("Cache-Control: no-store, no-cache, must-revalidate, max-age=0\r\n")
            .Append("Pragma: no-cache\r\nExpires: 0\r\n");
    }

    private static async Task TryWriteStatusAsync(NetworkStream stream, int status, string reason, CancellationToken token)
    {
        try
        {
            await WriteResponseAsync(stream, status, reason, Encoding.UTF8.GetBytes(reason), [], [], token);
        }
        catch
        {
        }
    }

    private static int Map(FileOperationErrorKind kind) => kind switch
    {
        FileOperationErrorKind.NotFound => 404,
        FileOperationErrorKind.AccessDenied => 403,
        FileOperationErrorKind.InvalidPath => 400,
        FileOperationErrorKind.InvalidOperation => 403,
        FileOperationErrorKind.NetworkError => 503,
        _ => 500
    };

    private static string GetContentType(string extension) => extension.ToLowerInvariant() switch
    {
        ".txt" or ".log" or ".md" => "text/plain; charset=utf-8",
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".json" => "application/json",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".pdf" => "application/pdf",
        ".mp4" => "video/mp4",
        ".mp3" => "audio/mpeg",
        ".zip" => "application/zip",
        _ => "application/octet-stream"
    };

    private sealed record DavRequest(
        string Method,
        string Target,
        IReadOnlyDictionary<string, string> Headers);

    private sealed record LoginState(int Failures, DateTimeOffset BlockedUntil);
}

internal static class DictionaryExtensions
{
    public static string? GetValueOrDefault(
        this IReadOnlyDictionary<string, string> dictionary, string key) =>
        dictionary.TryGetValue(key, out var value) ? value : null;
}
