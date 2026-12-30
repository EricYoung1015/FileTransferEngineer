using System.IO.Compression;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace FileManager.Service;

public sealed partial class LocalFileService
{
    private static readonly HashSet<string> ExtractableExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".zip", ".rar", ".7z" };

    public static bool CanExtractArchive(string name) =>
        ExtractableExtensions.Contains(Path.GetExtension(name));

    public Task<FileEntry> CompressAsync(
        IReadOnlyList<string> relativeSourcePaths,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(relativeSourcePaths);
        return RunAsync(
            () => Compress(relativeSourcePaths, progress, cancellationToken),
            cancellationToken);
    }

    public Task<FileEntry> ExtractAsync(
        string relativeArchivePath,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(
            () => Extract(relativeArchivePath, progress, cancellationToken),
            cancellationToken);
    }

    public Task<FileEntry> RenameAsync(
        string relativePath,
        string newName,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() => Rename(relativePath, newName), cancellationToken);
    }

    public Task<FileInfoSnapshot> GetInfoAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        return RunAsync(() => GetInfo(relativePath, cancellationToken), cancellationToken);
    }

    private FileEntry Compress(
        IReadOnlyList<string> relativeSourcePaths,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (relativeSourcePaths.Count == 0)
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "请选择至少一个要压缩的项目。");
        }

        var sources = relativeSourcePaths
            .Distinct(StringComparer.Ordinal)
            .Select(ResolveExistingEntry)
            .ToArray();
        var parentDirectory = Path.GetDirectoryName(sources[0].Path)!;
        if (sources.Any(source =>
                !string.Equals(
                    Path.GetDirectoryName(source.Path),
                    parentDirectory,
                    _pathComparison)))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "一次只能压缩同一文件夹中的项目。");
        }

        foreach (var source in sources)
        {
            RejectPinned(source.Path);
        }

        var baseName = sources.Length == 1
            ? GetArchiveBaseName(sources[0])
            : string.Equals(parentDirectory, _rootDirectory, _pathComparison)
                ? "压缩文件"
                : Path.GetFileName(parentDirectory);
        var stagingPath = CreateOperationStagingPath(
            parentDirectory,
            baseName + ".zip",
            isDirectory: false);

        try
        {
            progress?.Report(new FileOperationProgress("正在准备压缩…"));
            using (var fileStream = new FileStream(
                       stagingPath,
                       FileMode.CreateNew,
                       FileAccess.ReadWrite,
                       FileShare.None,
                       bufferSize: 81920,
                       FileOptions.SequentialScan))
            using (var archive = new ZipArchive(
                       fileStream,
                       ZipArchiveMode.Create,
                       leaveOpen: false,
                       entryNameEncoding: null))
            {
                foreach (var source in sources)
                {
                    AddArchiveSource(
                        archive,
                        source,
                        Path.GetFileName(source.Path),
                        progress,
                        cancellationToken);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var destinationPath = PublishGeneratedFile(
                parentDirectory,
                baseName,
                ".zip",
                stagingPath);
            progress?.Report(new FileOperationProgress("压缩完成", 100));
            return ToFileEntry(destinationPath);
        }
        catch
        {
            TryDeleteFile(stagingPath);
            throw;
        }
    }

    private void AddArchiveSource(
        ZipArchive archive,
        ResolvedEntry source,
        string archiveName,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var info = source.Kind == FileEntryKind.Directory
            ? (FileSystemInfo)new DirectoryInfo(source.Path)
            : new FileInfo(source.Path);
        EnsureNoReparsePoint(info);

        if (source.Kind == FileEntryKind.Directory)
        {
            archive.CreateEntry(archiveName.Replace('\\', '/') + "/");
            foreach (var child in new DirectoryInfo(source.Path).EnumerateFileSystemInfos())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                AddArchiveSource(
                    archive,
                    new ResolvedEntry(
                        child.FullName,
                        child is DirectoryInfo
                            ? FileEntryKind.Directory
                            : FileEntryKind.File),
                    archiveName + "/" + child.Name,
                    progress,
                    cancellationToken);
            }

            return;
        }

        progress?.Report(new FileOperationProgress($"正在压缩 {Path.GetFileName(source.Path)}"));
        var zipEntry = archive.CreateEntry(
            archiveName.Replace('\\', '/'),
            CompressionLevel.Optimal);
        zipEntry.LastWriteTime = ClampZipTimestamp(info.LastWriteTimeUtc);
        using var input = new FileStream(
            source.Path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.SequentialScan);
        using var output = zipEntry.Open();
        CopyWithCancellation(input, output, cancellationToken);
    }

    private FileEntry Extract(
        string relativeArchivePath,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var archivePath = ResolveExistingFile(relativeArchivePath);
        RejectPinned(archivePath);
        var extension = Path.GetExtension(archivePath);
        if (!ExtractableExtensions.Contains(extension))
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveUnsupported,
                "仅支持解压 ZIP、RAR 和 7Z 压缩包。");
        }

        var parentDirectory = Path.GetDirectoryName(archivePath)!;
        var baseName = Path.GetFileNameWithoutExtension(archivePath);
        var stagingDirectory = CreateOperationStagingPath(
            parentDirectory,
            baseName,
            isDirectory: true);
        try
        {
            Directory.CreateDirectory(stagingDirectory);
            progress?.Report(new FileOperationProgress("正在读取压缩包…"));
            using var archive = OpenArchive(archivePath);
            if (archive.IsEncrypted)
            {
                throw new FileOperationException(
                    FileOperationErrorKind.ArchiveProtected,
                    "暂不支持加密的压缩包。");
            }

            if (!archive.IsComplete)
            {
                throw new FileOperationException(
                    FileOperationErrorKind.ArchiveUnsupported,
                    "暂不支持分卷压缩包。");
            }

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsEncrypted)
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.ArchiveProtected,
                        "暂不支持加密的压缩包。");
                }

                if (!string.IsNullOrEmpty(entry.LinkTarget))
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.ArchiveCorrupt,
                        "压缩包包含链接，已停止解压。");
                }

                var entryName = entry.Key ?? string.Empty;
                if (string.IsNullOrWhiteSpace(entryName))
                {
                    continue;
                }

                var destinationPath = ResolveExtractionPath(stagingDirectory, entryName);
                if (entry.IsDirectory)
                {
                    Directory.CreateDirectory(destinationPath);
                    continue;
                }

                var entryParent = Path.GetDirectoryName(destinationPath);
                if (entryParent is not null)
                {
                    Directory.CreateDirectory(entryParent);
                }

                progress?.Report(new FileOperationProgress(
                    $"正在解压 {Path.GetFileName(entryName)}"));
                using var input = entry.OpenEntryStream();
                using var output = new FileStream(
                    destinationPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    FileOptions.SequentialScan);
                CopyWithCancellation(input, output, cancellationToken);
                output.Flush(flushToDisk: true);
                if (entry.LastModifiedTime is { } modified)
                {
                    try
                    {
                        File.SetLastWriteTimeUtc(destinationPath, modified);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var destinationDirectory = PublishGeneratedDirectory(
                parentDirectory,
                baseName,
                stagingDirectory);
            progress?.Report(new FileOperationProgress("解压完成", 100));
            return ToFileEntry(destinationDirectory);
        }
        catch (FileOperationException)
        {
            TryDeleteDirectory(stagingDirectory);
            throw;
        }
        catch (Exception exception) when (
            exception is SharpCompress.Common.CryptographicException or
                System.Security.Cryptography.CryptographicException)
        {
            TryDeleteDirectory(stagingDirectory);
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveProtected,
                "暂不支持加密的压缩包。",
                exception);
        }
        catch (Exception exception) when (
            exception is InvalidFormatException or InvalidOperationException or
                FormatException)
        {
            TryDeleteDirectory(stagingDirectory);
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "压缩包已损坏或内容格式不受支持。",
                exception);
        }
        catch
        {
            TryDeleteDirectory(stagingDirectory);
            throw;
        }
    }

    private static IArchive OpenArchive(string path)
    {
        try
        {
            return ArchiveFactory.OpenArchive(path, new ReaderOptions());
        }
        catch (System.Security.Cryptography.CryptographicException exception)
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveProtected,
                "暂不支持加密的压缩包。",
                exception);
        }
        catch (Exception exception) when (
            exception is InvalidFormatException or InvalidOperationException or
                System.Security.Cryptography.CryptographicException or FormatException)
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "压缩包已损坏或内容格式不受支持。",
                exception);
        }
    }

    private string ResolveExtractionPath(string stagingDirectory, string entryName)
    {
        var normalized = entryName.Replace('\\', '/');
        if (normalized.StartsWith('/') ||
            normalized.Length >= 2 && normalized[1] == ':' ||
            normalized.Split('/').Any(segment => segment == ".."))
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "压缩包包含不安全的路径，已停止解压。");
        }

        var segments = normalized.Split(
            '/',
            StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(IsUnsafeArchiveSegment))
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "压缩包包含不安全的路径，已停止解压。");
        }

        var combined = Path.Combine([stagingDirectory, .. segments]);
        var fullPath = Path.GetFullPath(combined);
        var prefix = Path.EndsInDirectorySeparator(stagingDirectory)
            ? stagingDirectory
            : stagingDirectory + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(prefix, _pathComparison))
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "压缩包包含不安全的路径，已停止解压。");
        }

        return fullPath;
    }

    private static bool IsUnsafeArchiveSegment(string segment) =>
        segment is "." or ".." ||
        segment.Contains('\0') ||
        segment.Contains(':') ||
        segment.EndsWith(' ') ||
        segment.EndsWith('.') ||
        segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
        IsReservedWindowsName(segment);

    private FileEntry Rename(string relativePath, string newName)
    {
        var source = ResolveExistingEntry(relativePath);
        RejectPinned(source.Path);
        var normalizedName = ValidateItemName(newName);
        var parentDirectory = Path.GetDirectoryName(source.Path)!;
        var destinationPath = Path.Combine(parentDirectory, normalizedName);
        if (!IsInsideRoot(destinationPath))
        {
            throw InvalidPath();
        }

        if (string.Equals(source.Path, destinationPath, StringComparison.Ordinal))
        {
            return ToFileEntry(source.Path);
        }

        var isCaseOnlyRename = string.Equals(
            source.Path,
            destinationPath,
            _pathComparison);
        if (!isCaseOnlyRename && Path.Exists(destinationPath))
        {
            throw new FileOperationException(
                FileOperationErrorKind.NameConflict,
                "当前文件夹中已经存在同名项目。");
        }

        if (isCaseOnlyRename)
        {
            var temporaryPath = Path.Combine(
                parentDirectory,
                $".{Guid.NewGuid():N}.filemanager-rename");
            MoveEntry(source, temporaryPath);
            try
            {
                MoveEntry(
                    new ResolvedEntry(temporaryPath, source.Kind),
                    destinationPath);
            }
            catch
            {
                try
                {
                    MoveEntry(
                        new ResolvedEntry(temporaryPath, source.Kind),
                        source.Path);
                }
                catch
                {
                }

                throw;
            }
        }
        else
        {
            MoveEntry(source, destinationPath);
        }

        return ToFileEntry(destinationPath);
    }

    private void MoveEntry(ResolvedEntry source, string destinationPath)
    {
        if (source.Kind == FileEntryKind.Directory)
        {
            Directory.Move(source.Path, destinationPath);
        }
        else
        {
            File.Move(source.Path, destinationPath, overwrite: false);
        }
    }

    private FileInfoSnapshot GetInfo(
        string relativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entry = ResolveExistingEntry(relativePath);
        FileSystemInfo info = entry.Kind == FileEntryKind.Directory
            ? new DirectoryInfo(entry.Path)
            : new FileInfo(entry.Path);
        var relative = ToRelativePath(entry.Path);
        var modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
        var created = new DateTimeOffset(info.CreationTimeUtc, TimeSpan.Zero);
        if (entry.Kind == FileEntryKind.File)
        {
            return new FileInfoSnapshot(
                relative,
                info.Name,
                entry.Kind,
                ((FileInfo)info).Length,
                created,
                modified);
        }

        long totalSize = 0;
        var fileCount = 0;
        var folderCount = 0;
        var isPartial = false;
        var pending = new Stack<DirectoryInfo>();
        pending.Push((DirectoryInfo)info);
        while (pending.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            try
            {
                foreach (var child in folder.EnumerateFileSystemInfos())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if ((child.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        continue;
                    }

                    if (child is DirectoryInfo directory)
                    {
                        folderCount++;
                        pending.Push(directory);
                    }
                    else
                    {
                        var file = (FileInfo)child;
                        fileCount++;
                        totalSize = checked(totalSize + file.Length);
                    }
                }
            }
            catch (Exception exception) when (
                exception is UnauthorizedAccessException or IOException)
            {
                isPartial = true;
            }
        }

        return new FileInfoSnapshot(
            relative,
            info.Name,
            entry.Kind,
            totalSize,
            created,
            modified,
            fileCount,
            folderCount,
            isPartial);
    }

    private FileEntry ToFileEntry(string path)
    {
        FileSystemInfo info = Directory.Exists(path)
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        var isDirectory = info is DirectoryInfo;
        return new FileEntry(
            ToRelativePath(path),
            info.Name,
            isDirectory ? FileEntryKind.Directory : FileEntryKind.File,
            isDirectory ? null : ((FileInfo)info).Length,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
    }

    private string PublishGeneratedFile(
        string parentDirectory,
        string baseName,
        string extension,
        string stagingPath)
    {
        for (var suffix = 1; ; suffix++)
        {
            var candidate = AvailableNamePath(parentDirectory, baseName, extension, suffix);
            if (Path.Exists(candidate))
            {
                continue;
            }

            try
            {
                File.Move(stagingPath, candidate, overwrite: false);
                return candidate;
            }
            catch (IOException) when (Path.Exists(candidate))
            {
            }
        }
    }

    private string PublishGeneratedDirectory(
        string parentDirectory,
        string baseName,
        string stagingDirectory)
    {
        for (var suffix = 1; ; suffix++)
        {
            var candidate = AvailableNamePath(parentDirectory, baseName, string.Empty, suffix);
            if (Path.Exists(candidate))
            {
                continue;
            }

            try
            {
                Directory.Move(stagingDirectory, candidate);
                return candidate;
            }
            catch (IOException) when (Path.Exists(candidate))
            {
            }
        }
    }

    private static string AvailableNamePath(
        string parentDirectory,
        string baseName,
        string extension,
        int suffix)
    {
        var name = suffix == 1 ? baseName : $"{baseName} ({suffix})";
        return Path.Combine(parentDirectory, name + extension);
    }

    private static string CreateOperationStagingPath(
        string parentDirectory,
        string itemName,
        bool isDirectory)
    {
        var suffix = isDirectory ? ".filemanager-extract" : ".filemanager-archive.tmp";
        while (true)
        {
            var path = Path.Combine(
                parentDirectory,
                $".{itemName}.{Guid.NewGuid():N}{suffix}");
            if (!Path.Exists(path))
            {
                return path;
            }
        }
    }

    private static string GetArchiveBaseName(ResolvedEntry source)
    {
        if (source.Kind == FileEntryKind.Directory)
        {
            return Path.GetFileName(source.Path);
        }

        var name = Path.GetFileName(source.Path);
        var withoutExtension = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrEmpty(withoutExtension) ? name : withoutExtension;
    }

    private void RejectPinned(string fullPath)
    {
        if (string.Equals(
                ToRelativePath(fullPath).Trim('/'),
                IncomingFileImportService.InboxDirectoryName,
                _pathComparison))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "收件箱固定显示，不能执行此操作。");
        }
    }

    private static string ValidateItemName(string name)
    {
        var normalized = name?.Trim() ?? string.Empty;
        if (normalized.Length == 0 ||
            normalized is "." or ".." ||
            normalized.Contains('/') ||
            normalized.Contains('\\') ||
            normalized.Contains('\0') ||
            normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            normalized.EndsWith(' ') ||
            normalized.EndsWith('.') ||
            IsReservedWindowsName(normalized))
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidName,
                "名称无效，请使用不包含路径分隔符的名称。");
        }

        return normalized;
    }

    private static bool IsReservedWindowsName(string name)
    {
        var stem = name.Split('.', 2)[0];
        return stem.ToUpperInvariant() is
            "CON" or "PRN" or "AUX" or "NUL" or
            "COM1" or "COM2" or "COM3" or "COM4" or "COM5" or
            "COM6" or "COM7" or "COM8" or "COM9" or
            "LPT1" or "LPT2" or "LPT3" or "LPT4" or "LPT5" or
            "LPT6" or "LPT7" or "LPT8" or "LPT9";
    }

    private static DateTimeOffset ClampZipTimestamp(DateTime value)
    {
        var utc = new DateTimeOffset(value, TimeSpan.Zero);
        if (utc.Year < 1980)
        {
            return new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        }

        return utc.Year > 2107
            ? new DateTimeOffset(2107, 12, 31, 23, 59, 58, TimeSpan.Zero)
            : utc;
    }

    private static void CopyWithCancellation(
        Stream input,
        Stream output,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            output.Write(buffer, 0, read);
        }
    }
}
