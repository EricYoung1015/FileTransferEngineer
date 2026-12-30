using System.Globalization;
using System.Text;

namespace FileManager.Service;

/// <summary>Describes a file supplied by another application or device share.</summary>
public sealed record IncomingFileInfo(
    string? SuggestedName,
    string? MediaType = null,
    long? ReportedLength = null);

/// <summary>A file that has been completely written to the managed inbox.</summary>
public sealed record ImportedFile(
    string Name,
    string RelativePath,
    long Length);

/// <summary>
/// Imports untrusted streams into an application-managed inbox. Files are staged
/// completely before publication and existing entries are never overwritten.
/// </summary>
public sealed class IncomingFileImportService
{
    public const string InboxDirectoryName = "收件箱";

    private const int BufferSize = 128 * 1024;
    private const int MaximumNameBytes = 220;
    private const int MaximumExtensionBytes = 24;

    private static readonly Dictionary<string, string> ExtensionsByMediaType =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["application/pdf"] = ".pdf",
            ["application/zip"] = ".zip",
            ["application/x-zip-compressed"] = ".zip",
            ["application/vnd.android.package-archive"] = ".apk",
            ["application/msword"] = ".doc",
            ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = ".docx",
            ["application/vnd.ms-excel"] = ".xls",
            ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = ".xlsx",
            ["application/vnd.ms-powerpoint"] = ".ppt",
            ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = ".pptx",
            ["text/plain"] = ".txt",
            ["text/csv"] = ".csv",
            ["image/jpeg"] = ".jpg",
            ["image/png"] = ".png",
            ["image/gif"] = ".gif",
            ["image/webp"] = ".webp",
            ["video/mp4"] = ".mp4",
            ["audio/mpeg"] = ".mp3"
        };

    private static readonly HashSet<string> ReservedWindowsNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

    private readonly string _inboxDirectory;
    private readonly string _temporaryDirectory;
    private readonly SemaphoreSlim _importGate = new(1, 1);

    public IncomingFileImportService(string rootDirectory, string temporaryDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(temporaryDirectory);

        _inboxDirectory = Path.Combine(
            Path.GetFullPath(rootDirectory),
            InboxDirectoryName);
        _temporaryDirectory = Path.GetFullPath(temporaryDirectory);
        Directory.CreateDirectory(_inboxDirectory);
        Directory.CreateDirectory(_temporaryDirectory);
    }

    public string InboxRelativePath => InboxDirectoryName;

    public async Task<ImportedFile> ImportAsync(
        Stream source,
        IncomingFileInfo info,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(info);

        var stagedPath = Path.Combine(
            _temporaryDirectory,
            $"{Guid.NewGuid():N}.import");

        try
        {
            var length = await StageAsync(
                source,
                stagedPath,
                info.ReportedLength,
                progress,
                cancellationToken).ConfigureAwait(false);

            await _importGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                return Publish(stagedPath, info, length);
            }
            finally
            {
                _importGate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(stagedPath);
            throw;
        }
        catch (FileOperationException)
        {
            TryDelete(stagedPath);
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            TryDelete(stagedPath);
            throw new FileOperationException(
                exception is UnauthorizedAccessException
                    ? FileOperationErrorKind.AccessDenied
                    : FileOperationErrorKind.FileSystemError,
                exception is UnauthorizedAccessException
                    ? "没有权限读取或保存这个文件。"
                    : "保存文件时发生错误，文件可能不完整或存储空间不足。",
                exception);
        }
    }

    /// <summary>Removes partial files left by an interrupted application process.</summary>
    public void CleanupTemporaryFiles()
    {
        if (!Directory.Exists(_temporaryDirectory))
        {
            Directory.CreateDirectory(_temporaryDirectory);
            return;
        }

        foreach (var path in Directory.EnumerateFiles(_temporaryDirectory, "*.import"))
        {
            TryDelete(path);
        }
    }

    private static async Task<long> StageAsync(
        Stream source,
        string stagedPath,
        long? reportedLength,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[BufferSize];
        long total = 0;
        var lastReportedPercent = -1;

        await using var destination = new FileStream(
            stagedPath,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            BufferSize,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        while (true)
        {
            var read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            await destination.WriteAsync(
                buffer.AsMemory(0, read),
                cancellationToken).ConfigureAwait(false);
            total += read;

            if (reportedLength is > 0 && progress is not null)
            {
                var percent = (int)Math.Clamp(
                    total * 100d / reportedLength.Value,
                    0,
                    100);
                if (percent != lastReportedPercent)
                {
                    lastReportedPercent = percent;
                    progress.Report(percent);
                }
            }
        }

        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        progress?.Report(100);
        return total;
    }

    private ImportedFile Publish(
        string stagedPath,
        IncomingFileInfo info,
        long length)
    {
        Directory.CreateDirectory(_inboxDirectory);
        var baseName = NormalizeName(info);

        for (var suffix = 0; ; suffix++)
        {
            var candidate = AppendSuffix(baseName, suffix);
            var destination = Path.Combine(_inboxDirectory, candidate);
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                continue;
            }

            try
            {
                File.Move(stagedPath, destination, overwrite: false);
                return new ImportedFile(
                    candidate,
                    $"{InboxDirectoryName}/{candidate}",
                    length);
            }
            catch (IOException) when (
                File.Exists(destination) || Directory.Exists(destination))
            {
                // A WebDAV request or another file operation claimed this name.
            }
        }
    }

    private static string NormalizeName(IncomingFileInfo info)
    {
        var sourceName = info.SuggestedName;
        if (string.IsNullOrWhiteSpace(sourceName))
        {
            sourceName = $"接收文件-{DateTime.Now:yyyyMMdd-HHmmss}";
            if (!string.IsNullOrWhiteSpace(info.MediaType) &&
                ExtensionsByMediaType.TryGetValue(info.MediaType, out var extension))
            {
                sourceName += extension;
            }
        }

        // Senders control this value, so retain only the final path component.
        sourceName = sourceName.Split('/', '\\')[^1];
        var name = new string(
            sourceName
                .Where(character =>
                    !char.IsControl(character) &&
                    character is not '/' and not '\\' and not '<' and not '>' and
                        not ':' and not '"' and not '|' and not '?' and not '*')
                .ToArray())
            .Trim()
            .TrimEnd('.', ' ');

        if (name is "" or "." or "..")
        {
            name = $"接收文件-{DateTime.Now:yyyyMMdd-HHmmss}";
        }

        var stem = Path.GetFileNameWithoutExtension(name);
        if (ReservedWindowsNames.Contains(stem))
        {
            name = $"_{name}";
        }

        return LimitName(name);
    }

    private static string LimitName(string name)
    {
        if (Encoding.UTF8.GetByteCount(name) <= MaximumNameBytes)
        {
            return name;
        }

        var extension = Path.GetExtension(name);
        if (Encoding.UTF8.GetByteCount(extension) > MaximumExtensionBytes)
        {
            extension = string.Empty;
        }

        var stem = extension.Length == 0 ? name : name[..^extension.Length];
        var byteBudget = MaximumNameBytes - Encoding.UTF8.GetByteCount(extension);
        var builder = new StringBuilder();
        var used = 0;
        foreach (var rune in stem.EnumerateRunes())
        {
            var bytes = rune.Utf8SequenceLength;
            if (used + bytes > byteBudget)
            {
                break;
            }

            builder.Append(rune.ToString());
            used += bytes;
        }

        var shortenedStem = builder.ToString().TrimEnd(' ', '.');
        return string.IsNullOrEmpty(shortenedStem) ? "接收文件" + extension : shortenedStem + extension;
    }

    private static string AppendSuffix(string name, int suffix)
    {
        if (suffix == 0)
        {
            return name;
        }

        var extension = Path.GetExtension(name);
        var hasExtension = extension.Length > 0 && extension.Length < name.Length;
        var stem = hasExtension ? name[..^extension.Length] : name;
        var suffixText = string.Create(CultureInfo.InvariantCulture, $" ({suffix})");
        var extensionText = hasExtension ? extension : string.Empty;
        var byteBudget = MaximumNameBytes -
                         Encoding.UTF8.GetByteCount(suffixText) -
                         Encoding.UTF8.GetByteCount(extensionText);

        var builder = new StringBuilder();
        var used = 0;
        foreach (var rune in stem.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > Math.Max(1, byteBudget))
            {
                break;
            }

            builder.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }

        var shortenedStem = builder.ToString().TrimEnd(' ', '.');
        if (string.IsNullOrEmpty(shortenedStem))
        {
            shortenedStem = "文件";
        }

        return shortenedStem + suffixText + extensionText;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch
        {
            // Cleanup must not hide the original import error.
        }
    }
}
