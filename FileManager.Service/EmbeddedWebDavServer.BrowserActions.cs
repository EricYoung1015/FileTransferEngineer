using System.Net.Sockets;
using System.Text.Json;

namespace FileManager.Service;

public sealed partial class EmbeddedWebDavServer
{
    private static readonly JsonSerializerOptions BrowserJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly object _browserOperationGate = new();

    private async Task HandleBrowserApiAsync(
        NetworkStream stream,
        DavRequest request,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(
                request.Headers.GetValueOrDefault("x-fte-request"),
                "1",
                StringComparison.Ordinal))
        {
            await DrainRequestBodyAsync(stream, request, cancellationToken);
            await WriteJsonAsync(stream, 403, new { error = "请求来源无效。" }, cancellationToken);
            return;
        }

        PruneBrowserOperations();
        var target = request.Target.Split('?', 2)[0];
        try
        {
            if (request.Method == "POST" && target == "/_fte/api/compress")
            {
                var input = await ReadJsonAsync<CompressRequest>(stream, request, cancellationToken);
                var job = StartBrowserOperation(
                    "compress",
                    "正在压缩",
                    (progress, token) => _browserFiles.CompressAsync(input.Paths, progress, token));
                await WriteJsonAsync(stream, 202, ToJobResponse(job), cancellationToken);
                return;
            }

            if (request.Method == "POST" && target == "/_fte/api/extract")
            {
                var input = await ReadJsonAsync<ExtractRequest>(stream, request, cancellationToken);
                var job = StartBrowserOperation(
                    "extract",
                    "正在解压",
                    (progress, token) => _browserFiles.ExtractAsync(input.Path, progress, token));
                await WriteJsonAsync(stream, 202, ToJobResponse(job), cancellationToken);
                return;
            }

            if (request.Method == "POST" && target == "/_fte/api/rename")
            {
                var input = await ReadJsonAsync<RenameRequest>(stream, request, cancellationToken);
                var result = await _browserFiles.RenameAsync(
                    input.Path,
                    input.NewName,
                    cancellationToken);
                NotifyFilesChanged();
                await WriteJsonAsync(stream, 200, ToEntryResponse(result), cancellationToken);
                return;
            }

            if (request.Method == "POST" && target == "/_fte/api/info")
            {
                var input = await ReadJsonAsync<PathRequest>(stream, request, cancellationToken);
                var result = await _browserFiles.GetInfoAsync(input.Path, cancellationToken);
                await WriteJsonAsync(stream, 200, result, cancellationToken);
                return;
            }

            const string operationPrefix = "/_fte/api/operations/";
            if (target.StartsWith(operationPrefix, StringComparison.Ordinal))
            {
                var id = target[operationPrefix.Length..];
                if (!_browserOperations.TryGetValue(id, out var operation))
                {
                    await WriteJsonAsync(stream, 404, new { error = "操作不存在或已过期。" }, cancellationToken);
                    return;
                }

                if (request.Method == "GET")
                {
                    await WriteJsonAsync(stream, 200, ToJobResponse(operation), cancellationToken);
                    return;
                }

                if (request.Method == "DELETE")
                {
                    lock (operation.Sync)
                    {
                        try
                        {
                            operation.Cancellation.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                        }
                    }
                    await WriteJsonAsync(stream, 200, ToJobResponse(operation), cancellationToken);
                    return;
                }
            }

            await WriteJsonAsync(stream, 404, new { error = "请求的操作不存在。" }, cancellationToken);
        }
        catch (FileOperationException exception)
        {
            await WriteJsonAsync(
                stream,
                MapBrowserError(exception.ErrorKind),
                new { error = exception.Message },
                cancellationToken);
        }
        catch (JsonException)
        {
            await WriteJsonAsync(stream, 400, new { error = "请求内容无效。" }, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            await WriteJsonAsync(stream, 400, new { error = "请求内容无效。" }, cancellationToken);
        }
    }

    private BrowserOperation StartBrowserOperation(
        string kind,
        string initialMessage,
        Func<IProgress<FileOperationProgress>, CancellationToken, Task<FileEntry>> action)
    {
        BrowserOperation operation;
        lock (_browserOperationGate)
        {
            if (_browserOperations.Values.Any(item =>
                    string.Equals(item.State, "running", StringComparison.Ordinal)))
            {
                throw new FileOperationException(
                    FileOperationErrorKind.InvalidOperation,
                    "已有压缩或解压任务正在进行，请等待完成或取消后再试。");
            }

            var serverToken = _cancellation?.Token ?? CancellationToken.None;
            operation = new BrowserOperation(
                Guid.NewGuid().ToString("N"),
                kind,
                initialMessage,
                CancellationTokenSource.CreateLinkedTokenSource(serverToken));
            _browserOperations[operation.Id] = operation;
        }

        var progress = new DelegateProgress<FileOperationProgress>(update =>
        {
            lock (operation.Sync)
            {
                operation.Message = update.Message;
                operation.Percentage = update.Percentage;
            }
        });

        operation.Completion = Task.Run(async () =>
        {
            try
            {
                var result = await action(progress, operation.Cancellation.Token);
                lock (operation.Sync)
                {
                    operation.State = "succeeded";
                    operation.Message = kind == "compress" ? "压缩完成" : "解压完成";
                    operation.Percentage = 100;
                    operation.Result = ToEntryResponse(result);
                    operation.CompletedAt = DateTimeOffset.UtcNow;
                }
                NotifyFilesChanged();
            }
            catch (OperationCanceledException)
            {
                lock (operation.Sync)
                {
                    operation.State = "cancelled";
                    operation.Message = "操作已取消";
                    operation.CompletedAt = DateTimeOffset.UtcNow;
                }
            }
            catch (FileOperationException exception)
            {
                lock (operation.Sync)
                {
                    operation.State = "failed";
                    operation.Message = exception.Message;
                    operation.CompletedAt = DateTimeOffset.UtcNow;
                }
            }
            catch
            {
                lock (operation.Sync)
                {
                    operation.State = "failed";
                    operation.Message = "操作未完成，请稍后重试。";
                    operation.CompletedAt = DateTimeOffset.UtcNow;
                }
            }
            finally
            {
                operation.Cancellation.Dispose();
            }
        }, CancellationToken.None);
        return operation;
    }

    private static async Task<T> ReadJsonAsync<T>(
        NetworkStream stream,
        DavRequest request,
        CancellationToken cancellationToken)
    {
        if (!long.TryParse(
                request.Headers.GetValueOrDefault("content-length"),
                out var length) ||
            length is < 2 or > 64 * 1024)
        {
            throw new InvalidOperationException("请求长度无效。");
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken);
        return JsonSerializer.Deserialize<T>(body, BrowserJsonOptions) ??
               throw new InvalidOperationException("请求内容为空。");
    }

    private static async Task DrainRequestBodyAsync(
        NetworkStream stream,
        DavRequest request,
        CancellationToken cancellationToken)
    {
        if (long.TryParse(
                request.Headers.GetValueOrDefault("content-length"),
                out var length) &&
            length is > 0 and <= 64 * 1024)
        {
            await stream.ReadExactlyAsync(new byte[length], cancellationToken);
        }
    }

    private static async Task WriteJsonAsync<T>(
        NetworkStream stream,
        int status,
        T value,
        CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, BrowserJsonOptions);
        await WriteResponseAsync(
            stream,
            status,
            status switch
            {
                200 => "OK",
                202 => "Accepted",
                400 => "Bad Request",
                403 => "Forbidden",
                404 => "Not Found",
                409 => "Conflict",
                507 => "Insufficient Storage",
                _ => "Error"
            },
            body,
            [],
            [("Content-Type", "application/json; charset=utf-8")],
            cancellationToken);
    }

    private static object ToJobResponse(BrowserOperation operation)
    {
        lock (operation.Sync)
        {
            return new
            {
                id = operation.Id,
                kind = operation.Kind,
                state = operation.State,
                message = operation.Message,
                percentage = operation.Percentage,
                result = operation.Result
            };
        }
    }

    private static object ToEntryResponse(FileEntry entry) => new
    {
        relativePath = entry.RelativePath,
        name = entry.Name,
        kind = entry.Kind == FileEntryKind.Directory ? "directory" : "file",
        size = entry.Size,
        modifiedAt = entry.ModifiedAt
    };

    private void PruneBrowserOperations()
    {
        var cutoff = DateTimeOffset.UtcNow.AddMinutes(-15);
        foreach (var pair in _browserOperations)
        {
            DateTimeOffset? completedAt;
            lock (pair.Value.Sync)
            {
                completedAt = pair.Value.CompletedAt;
            }

            if (completedAt < cutoff)
            {
                _browserOperations.TryRemove(pair.Key, out _);
            }
        }
    }

    private static int MapBrowserError(FileOperationErrorKind kind) => kind switch
    {
        FileOperationErrorKind.InvalidPath or
        FileOperationErrorKind.InvalidName or
        FileOperationErrorKind.InvalidOperation => 400,
        FileOperationErrorKind.NotFound => 404,
        FileOperationErrorKind.NameConflict => 409,
        FileOperationErrorKind.InsufficientSpace => 507,
        _ => 400
    };

    private sealed record CompressRequest(string[] Paths);

    private sealed record ExtractRequest(string Path);

    private sealed record RenameRequest(string Path, string NewName);

    private sealed record PathRequest(string Path);

    private sealed class DelegateProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class BrowserOperation
    {
        public BrowserOperation(
            string id,
            string kind,
            string message,
            CancellationTokenSource cancellation)
        {
            Id = id;
            Kind = kind;
            Message = message;
            Cancellation = cancellation;
        }

        public object Sync { get; } = new();

        public string Id { get; }

        public string Kind { get; }

        public string State { get; set; } = "running";

        public string Message { get; set; }

        public int? Percentage { get; set; }

        public object? Result { get; set; }

        public DateTimeOffset? CompletedAt { get; set; }

        public CancellationTokenSource Cancellation { get; }

        public Task Completion { get; set; } = Task.CompletedTask;
    }
}
