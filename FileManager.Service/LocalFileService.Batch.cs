namespace FileManager.Service;

public sealed partial class LocalFileService
{
    public async Task MoveManyAsync(
        IReadOnlyList<string> relativeSourcePaths,
        string relativeDestinationDirectory,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await RunAsync(
            () =>
            {
                MoveMany(
                    relativeSourcePaths,
                    relativeDestinationDirectory,
                    progress,
                    cancellationToken);
                return true;
            },
            cancellationToken);
    }

    public async Task CopyManyAsync(
        IReadOnlyList<string> relativeSourcePaths,
        string relativeDestinationDirectory,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await RunAsync(
            () =>
            {
                CopyMany(
                    relativeSourcePaths,
                    relativeDestinationDirectory,
                    progress,
                    cancellationToken);
                return true;
            },
            cancellationToken);
    }

    public async Task DeleteManyAsync(
        IReadOnlyList<string> relativePaths,
        IProgress<FileOperationProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await RunAsync(
            () =>
            {
                DeleteMany(relativePaths, progress, cancellationToken);
                return true;
            },
            cancellationToken);
    }

    private void MoveMany(
        IReadOnlyList<string> relativeSourcePaths,
        string relativeDestinationDirectory,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sources = ResolveBatchSources(relativeSourcePaths);
        var destinationDirectory = ResolvePath(relativeDestinationDirectory, allowRoot: true);
        EnsureDirectoryExists(destinationDirectory);
        EnsureNoReparsePoints(destinationDirectory);
        var destinations = sources
            .Select(source => Path.Combine(destinationDirectory, Path.GetFileName(source.Path)))
            .ToArray();
        ValidateBatchDestination(sources, destinationDirectory, destinations, "移动");

        var moved = new List<(ResolvedEntry Source, string Destination)>();
        try
        {
            for (var index = 0; index < sources.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = sources[index];
                var destination = destinations[index];
                progress?.Report(new FileOperationProgress(
                    $"正在移动 {Path.GetFileName(source.Path)}",
                    GetPercentage(index, sources.Length)));
                MoveEntry(source, destination);
                moved.Add((source, destination));
            }

            progress?.Report(new FileOperationProgress("移动完成", 100));
        }
        catch
        {
            foreach (var (source, destination) in moved.AsEnumerable().Reverse())
            {
                try
                {
                    if (Path.Exists(destination) && !Path.Exists(source.Path))
                    {
                        MoveEntry(
                            new ResolvedEntry(destination, source.Kind),
                            source.Path);
                    }
                }
                catch
                {
                    // Preserve the original failure; rollback is best effort.
                }
            }

            throw;
        }
    }

    private void CopyMany(
        IReadOnlyList<string> relativeSourcePaths,
        string relativeDestinationDirectory,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sources = ResolveBatchSources(relativeSourcePaths);
        var destinationDirectory = ResolvePath(relativeDestinationDirectory, allowRoot: true);
        EnsureDirectoryExists(destinationDirectory);
        EnsureNoReparsePoints(destinationDirectory);
        var destinations = sources
            .Select(source => Path.Combine(destinationDirectory, Path.GetFileName(source.Path)))
            .ToArray();
        ValidateBatchDestination(sources, destinationDirectory, destinations, "复制");

        var copied = new List<(string Destination, FileEntryKind Kind)>();
        try
        {
            for (var index = 0; index < sources.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var source = sources[index];
                var destination = destinations[index];
                progress?.Report(new FileOperationProgress(
                    $"正在复制 {Path.GetFileName(source.Path)}",
                    GetPercentage(index, sources.Length)));
                if (source.Kind == FileEntryKind.Directory)
                {
                    CopyDirectoryAtomically(source.Path, destination, cancellationToken);
                }
                else
                {
                    CopyFileAtomically(source.Path, destination, cancellationToken);
                }

                copied.Add((destination, source.Kind));
            }

            progress?.Report(new FileOperationProgress("复制完成", 100));
        }
        catch
        {
            foreach (var (destination, kind) in copied.AsEnumerable().Reverse())
            {
                if (kind == FileEntryKind.Directory)
                {
                    TryDeleteDirectory(destination);
                }
                else
                {
                    TryDeleteFile(destination);
                }
            }

            throw;
        }
    }

    private void DeleteMany(
        IReadOnlyList<string> relativePaths,
        IProgress<FileOperationProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sources = ResolveBatchSources(relativePaths);
        foreach (var source in sources)
        {
            EnsureNoReparsePoint(
                source.Kind == FileEntryKind.Directory
                    ? new DirectoryInfo(source.Path)
                    : new FileInfo(source.Path));
            if (source.Kind == FileEntryKind.Directory)
            {
                EnsureTreeHasNoReparsePoints(source.Path);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        for (var index = 0; index < sources.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = sources[index];
            progress?.Report(new FileOperationProgress(
                $"正在删除 {Path.GetFileName(source.Path)}",
                GetPercentage(index, sources.Length)));
            if (source.Kind == FileEntryKind.Directory)
            {
                Directory.Delete(source.Path, recursive: true);
            }
            else
            {
                File.Delete(source.Path);
            }
        }

        progress?.Report(new FileOperationProgress("删除完成", 100));
    }

    private ResolvedEntry[] ResolveBatchSources(IReadOnlyList<string> relativePaths)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);
        if (relativePaths.Count == 0)
        {
            throw new FileOperationException(
                FileOperationErrorKind.InvalidOperation,
                "请选择至少一个项目。");
        }

        var sources = relativePaths
            .Distinct(StringComparer.Ordinal)
            .Select(ResolveExistingEntry)
            .ToArray();
        foreach (var source in sources)
        {
            RejectPinned(source.Path);
        }

        return sources;
    }

    private void ValidateBatchDestination(
        ResolvedEntry[] sources,
        string destinationDirectory,
        string[] destinations,
        string operation)
    {
        if (destinations.Distinct(_pathComparison == StringComparison.OrdinalIgnoreCase
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal).Count() != destinations.Length)
        {
            throw new FileOperationException(
                FileOperationErrorKind.NameConflict,
                "目标文件夹中存在同名项目，请先处理后再试。");
        }

        for (var index = 0; index < sources.Length; index++)
        {
            var source = sources[index];
            EnsureValidDestination(source, destinationDirectory, operation);
            if (Path.Exists(destinations[index]))
            {
                throw new FileOperationException(
                    FileOperationErrorKind.NameConflict,
                    "目标文件夹中存在同名项目，请先处理后再试。");
            }
        }
    }

    private static int GetPercentage(int completed, int total) =>
        total == 0 ? 0 : (int)Math.Round(completed * 100d / total);
}
