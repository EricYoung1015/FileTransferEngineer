using System.Security;
using System.Text;

namespace FileManager.Service;

public sealed class LocalFileService
{
    public const int MaxTextPreviewBytes = 1024 * 1024;
    public const int MaxImagePreviewBytes = 10 * 1024 * 1024;

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".json", ".xml", ".csv", ".log", ".yaml", ".yml", ".ini",
        ".cs", ".xaml", ".config", ".html", ".htm", ".css", ".js", ".ts"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp"
    };

    private readonly string _rootDirectory;
    private readonly string _rootPrefix;
    private readonly StringComparison _pathComparison;

    public LocalFileService(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        _rootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _rootPrefix = Path.EndsInDirectorySeparator(_rootDirectory)
            ? _rootDirectory
            : _rootDirectory + Path.DirectorySeparatorChar;
        _pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        Directory.CreateDirectory(_rootDirectory);
    }

    public Task<IReadOnlyList<FileEntry>> GetEntriesAsync(
        string relativeDirectory = "",
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() => GetEntries(relativeDirectory, cancellationToken), cancellationToken);
    }

    public Task<FilePreview> GetPreviewAsync(
        string relativeFilePath,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() => GetPreview(relativeFilePath, cancellationToken), cancellationToken);
    }

    public Task MoveAsync(
        string relativeFilePath,
        string relativeDestinationDirectory,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            Move(relativeFilePath, relativeDestinationDirectory);
            return true;
        }, cancellationToken);
    }

    public Task DeleteAsync(
        string relativeFilePath,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            Delete(relativeFilePath);
            return true;
        }, cancellationToken);
    }

    private IReadOnlyList<FileEntry> GetEntries(
        string relativeDirectory,
        CancellationToken cancellationToken)
    {
        var path = ResolvePath(relativeDirectory, allowRoot: true);
        if (File.Exists(path))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "请求的路径不是文件夹。");
        }

        EnsureDirectoryExists(path);
        EnsureNoReparsePoints(path);

        var entries = new List<FileEntry>();
        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                continue;
            }

            var isDirectory = info is DirectoryInfo;
            entries.Add(new FileEntry(
                ToRelativePath(info.FullName),
                info.Name,
                isDirectory ? FileEntryKind.Directory : FileEntryKind.File,
                isDirectory ? null : ((FileInfo)info).Length,
                new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
        }

        return entries
            .OrderByDescending(entry => entry.Kind == FileEntryKind.Directory)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private FilePreview GetPreview(string relativeFilePath, CancellationToken cancellationToken)
    {
        var path = ResolveExistingFile(relativeFilePath);
        var extension = Path.GetExtension(path);

        if (TextExtensions.Contains(extension))
        {
            return ReadTextPreview(path, cancellationToken);
        }

        if (ImageExtensions.Contains(extension))
        {
            return ReadImagePreview(path, cancellationToken);
        }

        return new FilePreview(
            FilePreviewKind.Unsupported,
            Message: "此文件类型暂不支持在应用内预览。");
    }

    private static FilePreview ReadTextPreview(string path, CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 8192,
            FileOptions.SequentialScan);

        var buffer = new byte[MaxTextPreviewBytes + 1];
        var bytesRead = 0;
        while (bytesRead < buffer.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, bytesRead, buffer.Length - bytesRead);
            if (read == 0)
            {
                break;
            }

            bytesRead += read;
        }

        var isTruncated = bytesRead > MaxTextPreviewBytes;
        var contentLength = Math.Min(bytesRead, MaxTextPreviewBytes);
        var content = buffer.AsSpan(0, contentLength);
        var preamble = Encoding.UTF8.GetPreamble();
        if (content.StartsWith(preamble))
        {
            content = content[preamble.Length..];
        }

        return new FilePreview(
            FilePreviewKind.Text,
            Text: Encoding.UTF8.GetString(content),
            IsTruncated: isTruncated);
    }

    private static FilePreview ReadImagePreview(string path, CancellationToken cancellationToken)
    {
        if (new FileInfo(path).Length > MaxImagePreviewBytes)
        {
            return new FilePreview(
                FilePreviewKind.Unsupported,
                Message: "图片超过 10 MB，暂不加载预览。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new FilePreview(FilePreviewKind.Image, ImageBytes: File.ReadAllBytes(path));
    }

    private void Move(string relativeFilePath, string relativeDestinationDirectory)
    {
        var sourcePath = ResolveExistingFile(relativeFilePath);
        var destinationDirectory = ResolvePath(relativeDestinationDirectory, allowRoot: true);
        EnsureDirectoryExists(destinationDirectory);
        EnsureNoReparsePoints(destinationDirectory);

        var sourceDirectory = Path.GetDirectoryName(sourcePath)!;
        if (string.Equals(sourceDirectory, destinationDirectory, _pathComparison))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "文件已经位于目标文件夹中。");
        }

        var destinationPath = Path.Combine(destinationDirectory, Path.GetFileName(sourcePath));
        if (Path.Exists(destinationPath))
        {
            throw new FileOperationException(
                FileOperationErrorKind.NameConflict,
                "目标文件夹中已经存在同名文件。");
        }

        File.Move(sourcePath, destinationPath, overwrite: false);
    }

    private void Delete(string relativeFilePath)
    {
        File.Delete(ResolveExistingFile(relativeFilePath));
    }

    private string ResolveExistingFile(string relativeFilePath)
    {
        var path = ResolvePath(relativeFilePath, allowRoot: false);
        if (Directory.Exists(path))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "此操作只能用于文件，不能用于文件夹。");
        }

        if (!File.Exists(path))
        {
            throw new FileOperationException(FileOperationErrorKind.NotFound, "文件不存在。");
        }

        EnsureNoReparsePoints(path);
        return path;
    }

    private string ResolvePath(string? relativePath, bool allowRoot)
    {
        if (relativePath is null)
        {
            if (allowRoot)
            {
                return _rootDirectory;
            }

            throw InvalidPath();
        }

        var normalized = relativePath.Replace('\\', '/');
        if (normalized.Length == 0)
        {
            if (allowRoot)
            {
                return _rootDirectory;
            }

            throw InvalidPath();
        }

        if (Path.IsPathRooted(relativePath) ||
            Path.IsPathRooted(normalized) ||
            normalized.StartsWith('/'))
        {
            throw InvalidPath();
        }

        var segments = normalized.Split('/');
        if (segments.Any(segment =>
                segment.Length == 0 ||
                segment is "." or ".." ||
                segment.Contains('\0')))
        {
            throw InvalidPath();
        }

        var combined = Path.Combine([_rootDirectory, .. segments]);
        var fullPath = Path.GetFullPath(combined);
        if (!IsInsideRoot(fullPath))
        {
            throw InvalidPath();
        }

        return fullPath;
    }

    private void EnsureDirectoryExists(string path)
    {
        if (!Directory.Exists(path))
        {
            throw new FileOperationException(
                FileOperationErrorKind.NotFound,
                "文件夹不存在。");
        }
    }

    private void EnsureNoReparsePoints(string path)
    {
        var relative = Path.GetRelativePath(_rootDirectory, path);
        if (relative == ".")
        {
            relative = string.Empty;
        }

        var current = _rootDirectory;
        foreach (var segment in relative.Split(
                     [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                     StringSplitOptions.RemoveEmptyEntries))
        {
            current = Path.Combine(current, segment);
            if (!Path.Exists(current))
            {
                break;
            }

            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
            {
                throw InvalidPath();
            }
        }
    }

    private bool IsInsideRoot(string fullPath)
    {
        return fullPath.Equals(_rootDirectory, _pathComparison) ||
               fullPath.StartsWith(_rootPrefix, _pathComparison);
    }

    private string ToRelativePath(string fullPath)
    {
        return Path.GetRelativePath(_rootDirectory, fullPath).Replace('\\', '/');
    }

    private static FileOperationException InvalidPath()
    {
        return new FileOperationException(
            FileOperationErrorKind.InvalidPath,
            "路径无效或超出了文件管理工作目录。");
    }

    private static Task<T> RunAsync<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        return Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    return operation();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (FileOperationException)
                {
                    throw;
                }
                catch (FileNotFoundException exception)
                {
                    throw NotFound(exception);
                }
                catch (DirectoryNotFoundException exception)
                {
                    throw NotFound(exception);
                }
                catch (UnauthorizedAccessException exception)
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.AccessDenied,
                        "没有访问该文件的权限。",
                        exception);
                }
                catch (SecurityException exception)
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.AccessDenied,
                        "没有访问该文件的权限。",
                        exception);
                }
                catch (Exception exception) when (
                    exception is IOException or NotSupportedException or ArgumentException)
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.FileSystemError,
                        "文件操作失败，请稍后重试。",
                        exception);
                }
            },
            cancellationToken);
    }

    private static FileOperationException NotFound(Exception exception)
    {
        return new FileOperationException(
            FileOperationErrorKind.NotFound,
            "文件或文件夹不存在。",
            exception);
    }
}
