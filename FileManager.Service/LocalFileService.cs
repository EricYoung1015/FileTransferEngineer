using System.Security;
using System.Text;

namespace FileManager.Service;

public sealed partial class LocalFileService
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

    public Task<string> GetFilePathAsync(
        string relativeFilePath,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(
            () => ResolveExistingFile(relativeFilePath),
            cancellationToken);
    }

    public Task MoveAsync(
        string relativeSourcePath,
        string relativeDestinationDirectory,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            Move(relativeSourcePath, relativeDestinationDirectory);
            return true;
        }, cancellationToken);
    }

    public Task CopyAsync(
        string relativeSourcePath,
        string relativeDestinationDirectory,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            Copy(relativeSourcePath, relativeDestinationDirectory, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task DeleteAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            Delete(relativePath, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task CreateDirectoryAsync(
        string relativeParentDirectory,
        string name,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() =>
        {
            CreateDirectory(relativeParentDirectory, name, cancellationToken);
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

    private void Move(string relativeSourcePath, string relativeDestinationDirectory)
    {
        if (string.Equals(
                relativeSourcePath.Trim('/'),
                IncomingFileImportService.InboxDirectoryName,
                _pathComparison))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "收件箱固定显示，不能移动。");
        }

        var source = ResolveExistingEntry(relativeSourcePath);
        var destinationDirectory = ResolvePath(relativeDestinationDirectory, allowRoot: true);
        EnsureDirectoryExists(destinationDirectory);
        EnsureNoReparsePoints(destinationDirectory);

        EnsureValidDestination(source, destinationDirectory, "移动");

        var destinationPath = Path.Combine(destinationDirectory, Path.GetFileName(source.Path));
        if (Path.Exists(destinationPath))
        {
            throw new FileOperationException(
                FileOperationErrorKind.NameConflict,
                "目标文件夹中已经存在同名项目。");
        }

        if (source.Kind == FileEntryKind.Directory)
        {
            EnsureTreeHasNoReparsePoints(source.Path);
            Directory.Move(source.Path, destinationPath);
            return;
        }

        File.Move(source.Path, destinationPath, overwrite: false);
    }

    private void Copy(
        string relativeSourcePath,
        string relativeDestinationDirectory,
        CancellationToken cancellationToken)
    {
        var source = ResolveExistingEntry(relativeSourcePath);
        var destinationDirectory = ResolvePath(relativeDestinationDirectory, allowRoot: true);
        EnsureDirectoryExists(destinationDirectory);
        EnsureNoReparsePoints(destinationDirectory);
        EnsureValidDestination(source, destinationDirectory, "复制");

        var destinationPath = Path.Combine(destinationDirectory, Path.GetFileName(source.Path));
        if (Path.Exists(destinationPath))
        {
            throw new FileOperationException(
                FileOperationErrorKind.NameConflict,
                "目标文件夹中已经存在同名项目。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (source.Kind == FileEntryKind.Directory)
        {
            CopyDirectoryAtomically(source.Path, destinationPath, cancellationToken);
            return;
        }

        CopyFileAtomically(source.Path, destinationPath, cancellationToken);
    }

    private void CopyDirectoryAtomically(
        string sourceDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        EnsureTreeHasNoReparsePoints(sourceDirectory);
        var stagingDirectory = CreateStagingPath(
            Path.GetDirectoryName(destinationDirectory)!,
            Path.GetFileName(destinationDirectory),
            isDirectory: true);

        try
        {
            CopyDirectoryContents(
                sourceDirectory,
                stagingDirectory,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (Path.Exists(destinationDirectory))
            {
                throw new FileOperationException(
                    FileOperationErrorKind.NameConflict,
                    "目标文件夹中已经存在同名项目。");
            }

            Directory.Move(stagingDirectory, destinationDirectory);
        }
        catch
        {
            TryDeleteDirectory(stagingDirectory);
            throw;
        }
    }

    private void CopyDirectoryContents(
        string sourceDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sourceInfo = new DirectoryInfo(sourceDirectory);
        EnsureNoReparsePoint(sourceInfo);

        Directory.CreateDirectory(destinationDirectory);
        foreach (var entry in sourceInfo.EnumerateFileSystemInfos())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entryInfo = entry;
            EnsureNoReparsePoint(entryInfo);

            var destinationPath = Path.Combine(destinationDirectory, entry.Name);
            if (entry is DirectoryInfo)
            {
                CopyDirectoryContents(entry.FullName, destinationPath, cancellationToken);
            }
            else
            {
                CopyFileContents(
                    entry.FullName,
                    destinationPath,
                    cancellationToken);
            }
        }

        Directory.SetLastWriteTimeUtc(destinationDirectory, sourceInfo.LastWriteTimeUtc);
    }

    private void CopyFileAtomically(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        var stagingPath = CreateStagingPath(
            Path.GetDirectoryName(destinationPath)!,
            Path.GetFileName(destinationPath),
            isDirectory: false);

        try
        {
            CopyFileContents(sourcePath, stagingPath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (Path.Exists(destinationPath))
            {
                throw new FileOperationException(
                    FileOperationErrorKind.NameConflict,
                    "目标文件夹中已经存在同名项目。");
            }

            File.Move(stagingPath, destinationPath, overwrite: false);
        }
        catch
        {
            TryDeleteFile(stagingPath);
            throw;
        }
    }

    private static void CopyFileContents(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        const int bufferSize = 81920;
        using var source = new FileStream(
            sourcePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize,
            FileOptions.SequentialScan);
        using var destination = new FileStream(
            destinationPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            bufferSize,
            FileOptions.SequentialScan);

        var buffer = new byte[bufferSize];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytesRead = source.Read(buffer, 0, buffer.Length);
            if (bytesRead == 0)
            {
                break;
            }

            destination.Write(buffer, 0, bytesRead);
        }

        destination.Flush(flushToDisk: true);
        File.SetLastWriteTimeUtc(destinationPath, File.GetLastWriteTimeUtc(sourcePath));
    }

    private void Delete(
        string relativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.Equals(
                relativePath.Trim('/'),
                IncomingFileImportService.InboxDirectoryName,
                _pathComparison))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "收件箱固定显示，不能删除。");
        }

        var entry = ResolveExistingEntry(relativePath);
        if (entry.Kind == FileEntryKind.File)
        {
            File.Delete(entry.Path);
            return;
        }

        EnsureTreeHasNoReparsePoints(entry.Path);
        Directory.Delete(entry.Path, recursive: true);
    }

    private void CreateDirectory(
        string relativeParentDirectory,
        string name,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parentDirectory = ResolvePath(relativeParentDirectory, allowRoot: true);
        EnsureDirectoryExists(parentDirectory);
        EnsureNoReparsePoints(parentDirectory);

        var normalizedName = ValidateDirectoryName(name);
        var directoryPath = Path.Combine(parentDirectory, normalizedName);
        if (!IsInsideRoot(directoryPath))
        {
            throw InvalidPath();
        }

        if (Path.Exists(directoryPath))
        {
            throw new FileOperationException(
                FileOperationErrorKind.NameConflict,
                "当前文件夹中已经存在同名项目。");
        }

        Directory.CreateDirectory(directoryPath);
    }

    private void EnsureValidDestination(
        ResolvedEntry source,
        string destinationDirectory,
        string operation)
    {
        var sourceDirectory = Path.GetDirectoryName(source.Path)!;
        if (string.Equals(sourceDirectory, destinationDirectory, _pathComparison))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                $"项目已经位于目标文件夹中，无法{operation}。");
        }

        if (source.Kind == FileEntryKind.Directory &&
            IsSameOrDescendant(destinationDirectory, source.Path))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                $"不能将文件夹{operation}到自身或其子文件夹中。");
        }
    }

    private bool IsSameOrDescendant(string candidate, string directory)
    {
        if (string.Equals(candidate, directory, _pathComparison))
        {
            return true;
        }

        var prefix = Path.EndsInDirectorySeparator(directory)
            ? directory
            : directory + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, _pathComparison);
    }

    private string CreateStagingPath(
        string parentDirectory,
        string itemName,
        bool isDirectory)
    {
        while (true)
        {
            var suffix = isDirectory ? ".filemanager-copy" : ".filemanager-copy.tmp";
            var stagingPath = Path.Combine(
                parentDirectory,
                $".{itemName}.{Guid.NewGuid():N}{suffix}");
            if (!Path.Exists(stagingPath))
            {
                return stagingPath;
            }
        }
    }

    private static string ValidateDirectoryName(string name)
    {
        var normalizedName = name?.Trim() ?? string.Empty;
        if (normalizedName.Length == 0 ||
            normalizedName is "." or ".." ||
            normalizedName.Contains('/') ||
            normalizedName.Contains('\\') ||
            normalizedName.Contains('\0') ||
            normalizedName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            normalizedName.EndsWith(' ') ||
            normalizedName.EndsWith('.'))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "文件夹名称无效，请使用不包含路径分隔符的名称。");
        }

        return normalizedName;
    }

    private ResolvedEntry ResolveExistingEntry(string relativePath)
    {
        var path = ResolvePath(relativePath, allowRoot: false);
        if (Directory.Exists(path))
        {
            EnsureNoReparsePoints(path);
            return new ResolvedEntry(path, FileEntryKind.Directory);
        }

        if (File.Exists(path))
        {
            EnsureNoReparsePoints(path);
            return new ResolvedEntry(path, FileEntryKind.File);
        }

        throw new FileOperationException(
            FileOperationErrorKind.NotFound,
            "文件或文件夹不存在。");
    }

    private string ResolveExistingFile(string relativeFilePath)
    {
        var entry = ResolveExistingEntry(relativeFilePath);
        if (entry.Kind == FileEntryKind.Directory)
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "此操作只能用于文件，不能用于文件夹。");
        }

        return entry.Path;
    }

    private void EnsureTreeHasNoReparsePoints(string directoryPath)
    {
        var pending = new Stack<string>();
        pending.Push(directoryPath);

        while (pending.Count > 0)
        {
            var current = pending.Pop();
            var currentInfo = new DirectoryInfo(current);
            EnsureNoReparsePoint(currentInfo);

            foreach (var entry in currentInfo.EnumerateFileSystemInfos())
            {
                EnsureNoReparsePoint(entry);
                if (entry is DirectoryInfo)
                {
                    pending.Push(entry.FullName);
                }
            }
        }
    }

    private static void EnsureNoReparsePoint(FileSystemInfo entry)
    {
        if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw InvalidPath();
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
        }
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
                catch (IOException exception) when (IsDiskFull(exception))
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.InsufficientSpace,
                        "可用存储空间不足，无法完成操作。",
                        exception);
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

    private static bool IsDiskFull(IOException exception)
    {
        var code = exception.HResult & 0xFFFF;
        return code is 28 or 39 or 112 or 122;
    }

    private sealed record ResolvedEntry(
        string Path,
        FileEntryKind Kind);
}
