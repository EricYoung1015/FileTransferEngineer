using FileManager.Service;

namespace FileManager.Maui.Services;

public sealed class PreviewStagingArea
{
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);
    private const long MaximumBytes = 250L * 1024 * 1024;
    private readonly string _rootDirectory;
    private readonly string _rootPrefix;

    public PreviewStagingArea(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        _rootDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootDirectory));
        _rootPrefix = _rootDirectory + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(_rootDirectory);
    }

    public string RootDirectory => _rootDirectory;

    public void CleanupExpired()
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(_rootDirectory))
            {
                var fullPath = Path.GetFullPath(directory);
                if (!IsOwnedPath(fullPath))
                {
                    continue;
                }

                try
                {
                    if (Directory.GetLastWriteTimeUtc(fullPath) < DateTime.UtcNow - Retention)
                    {
                        Directory.Delete(fullPath, recursive: true);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }

            EnforceCapacity();
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public async Task<string> StageArchiveEntryAsync(
        string archivePath,
        int entryIndex,
        string displayName,
        PreviewContentService contentService,
        CancellationToken cancellationToken = default)
    {
        var directory = CreateOperationDirectory();
        var fileName = SanitizeFileName(displayName);
        var destination = Path.Combine(directory, fileName);
        try
        {
            await contentService.ExtractArchiveEntryAsync(
                archivePath,
                entryIndex,
                destination,
                cancellationToken);
            return destination;
        }
        catch
        {
            TryDeleteDirectory(directory);
            throw;
        }
    }

    public string CreateLeaseDirectory()
    {
        return CreateOperationDirectory();
    }

    private string CreateOperationDirectory()
    {
        Directory.CreateDirectory(_rootDirectory);
        while (true)
        {
            var directory = Path.Combine(_rootDirectory, Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(directory);
                return directory;
            }
            catch (IOException)
            {
                if (!Directory.Exists(directory))
                {
                    throw;
                }
            }
        }
    }

    private static string SanitizeFileName(string displayName)
    {
        var name = Path.GetFileName(displayName)
            .Replace('\0', '_')
            .Trim();
        var invalid = Path.GetInvalidFileNameChars().ToHashSet();
        var sanitized = new string(name
            .Select(character => invalid.Contains(character) || char.IsControl(character)
                ? '_'
                : character)
            .ToArray())
            .TrimEnd('.', ' ');
        if (string.IsNullOrWhiteSpace(sanitized))
        {
            return "file.bin";
        }

        return sanitized.Length <= 160
            ? sanitized
            : sanitized[..100] + sanitized[^50..];
    }

    private void EnforceCapacity()
    {
        var files = new DirectoryInfo(_rootDirectory)
            .EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(file => IsOwnedPath(Path.GetFullPath(file.FullName)))
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToArray();
        long total = 0;
        foreach (var file in files)
        {
            total += file.Length;
            if (total <= MaximumBytes)
            {
                continue;
            }

            var directory = file.Directory;
            if (directory is not null && IsOwnedPath(Path.GetFullPath(directory.FullName)))
            {
                TryDeleteDirectory(directory.FullName);
            }
        }
    }

    private bool IsOwnedPath(string path) =>
        path.StartsWith(_rootPrefix, StringComparison.OrdinalIgnoreCase);

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

