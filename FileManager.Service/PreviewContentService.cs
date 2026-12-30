using System.Text;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace FileManager.Service;

public sealed class PreviewContentService
{
    public const int MaxTextBytes = 2 * 1024 * 1024;
    public const int MaxCsvBytes = 5 * 1024 * 1024;
    public const int MaxArchiveEntries = 10_000;
    public const long MaxArchiveEntryBytes = 100L * 1024 * 1024;
    public const int MaxCsvRows = 5_000;
    public const int MaxCsvColumns = 256;
    public const int MaxCsvCells = 50_000;

    static PreviewContentService()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public Task<PreviewText> ReadTextAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => ReadText(path, MaxTextBytes, cancellationToken),
            cancellationToken);
    }

    public Task<CsvPreview> ReadCsvAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ReadCsv(path, cancellationToken), cancellationToken);
    }

    public Task<PreviewArchiveListing> ReadArchiveAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ReadArchive(path, cancellationToken), cancellationToken);
    }

    public Task ExtractArchiveEntryAsync(
        string archivePath,
        int entryIndex,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => ExtractArchiveEntry(
                archivePath,
                entryIndex,
                destinationPath,
                cancellationToken),
            cancellationToken);
    }

    private static PreviewText ReadText(
        string path,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        var bytes = ReadBoundedBytes(path, maximumBytes, cancellationToken);
        var (content, encoding, isTruncated) = DecodeText(bytes, maximumBytes);
        return new PreviewText(content, isTruncated, encoding.WebName);
    }

    private static CsvPreview ReadCsv(string path, CancellationToken cancellationToken)
    {
        var bytes = ReadBoundedBytes(path, MaxCsvBytes, cancellationToken);
        var (text, _, isTruncated) = DecodeText(bytes, MaxCsvBytes);
        var rows = new List<IReadOnlyList<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var columnCount = 0;
        var cellCount = 0;

        for (var index = 0; index < text.Length; index++)
        {
            if ((index & 0x3FFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var character = text[index];
            if (inQuotes)
            {
                if (character == '"')
                {
                    if (index + 1 < text.Length && text[index + 1] == '"')
                    {
                        field.Append('"');
                        index++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(character);
                }

                continue;
            }

            switch (character)
            {
                case '"' when field.Length == 0:
                    inQuotes = true;
                    break;
                case ',':
                    row.Add(field.ToString());
                    field.Clear();
                    if (row.Count >= MaxCsvColumns)
                    {
                        return new CsvPreview(
                            [.. rows, row.ToArray()],
                            MaxCsvColumns,
                            true,
                            $"表格超过 {MaxCsvColumns} 列，仅显示前面的内容。");
                    }

                    break;
                case '\r':
                    if (index + 1 < text.Length && text[index + 1] == '\n')
                    {
                        index++;
                    }

                    AddCsvRow();
                    break;
                case '\n':
                    AddCsvRow();
                    break;
                default:
                    field.Append(character);
                    break;
            }

            if (rows.Count >= MaxCsvRows || cellCount >= MaxCsvCells)
            {
                return new CsvPreview(
                    rows,
                    Math.Max(columnCount, row.Count + (field.Length > 0 ? 1 : 0)),
                    true,
                    rows.Count >= MaxCsvRows
                        ? $"表格超过 {MaxCsvRows} 行，仅显示前面的内容。"
                        : $"表格超过 {MaxCsvCells} 个单元格，仅显示前面的内容。");
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            AddCsvRow();
        }

        return new CsvPreview(
            rows,
            columnCount,
            isTruncated,
            isTruncated ? "文件较大，仅读取前面的表格内容。" : string.Empty);

        void AddCsvRow()
        {
            row.Add(field.ToString());
            field.Clear();
            rows.Add(row.ToArray());
            columnCount = Math.Max(columnCount, row.Count);
            cellCount += row.Count;
            row = [];
        }
    }

    private static PreviewArchiveListing ReadArchive(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            using var archive = ArchiveFactory.OpenArchive(path, new ReaderOptions());
            var entries = new List<PreviewArchiveEntry>();
            long uncompressedSize = 0;
            var truncated = false;

            foreach (var entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var key = (entry.Key ?? string.Empty).Replace('\\', '/').TrimStart('/');
                if (key.Length == 0 || key.EndsWith('/'))
                {
                    continue;
                }

                if (entries.Count >= MaxArchiveEntries)
                {
                    truncated = true;
                    break;
                }

                var parent = key.LastIndexOf('/') is var separator and >= 0
                    ? key[..separator]
                    : string.Empty;
                var name = key[(key.LastIndexOf('/') + 1)..];
                var size = Math.Max(0, entry.Size);
                uncompressedSize += size;
                entries.Add(new PreviewArchiveEntry(
                    entries.Count,
                    key,
                    name,
                    parent,
                    entry.IsDirectory,
                    size,
                    Math.Max(0, entry.CompressedSize),
                    entry.LastModifiedTime is { } modified
                        ? new DateTimeOffset(DateTime.SpecifyKind(
                            modified,
                            DateTimeKind.Utc))
                        : null,
                    entry.IsEncrypted,
                    !string.IsNullOrEmpty(entry.LinkTarget)));
            }

            var message = truncated
                ? $"压缩包超过 {MaxArchiveEntries} 个文件，仅显示部分目录。"
                : archive.IsComplete
                    ? string.Empty
                    : "这个压缩包不完整或使用了分卷，可能无法读取全部文件。";
            return new PreviewArchiveListing(
                entries,
                uncompressedSize,
                archive.IsComplete,
                truncated,
                message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is InvalidFormatException or InvalidOperationException or
                FormatException or CryptographicException or IOException)
        {
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "压缩包已损坏、格式不受支持，或使用了不支持的加密方式。",
                exception);
        }
    }

    private static void ExtractArchiveEntry(
        string archivePath,
        int entryIndex,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        try
        {
            using var archive = ArchiveFactory.OpenArchive(archivePath, new ReaderOptions());
            var entry = archive.Entries
                .Where(item => !item.IsDirectory && !string.IsNullOrWhiteSpace(item.Key))
                .ElementAtOrDefault(entryIndex);
            if (entry is null)
            {
                throw new FileOperationException(
                    FileOperationErrorKind.NotFound,
                    "压缩包中找不到要打开的文件。");
            }

            if (entry.IsEncrypted)
            {
                throw new FileOperationException(
                    FileOperationErrorKind.ArchiveProtected,
                    "加密的压缩文件不能在应用内打开。");
            }

            if (!string.IsNullOrEmpty(entry.LinkTarget))
            {
                throw new FileOperationException(
                    FileOperationErrorKind.ArchiveUnsupported,
                    "压缩包中的链接不能作为普通文件打开。");
            }

            if (entry.Size > MaxArchiveEntryBytes)
            {
                throw new FileOperationException(
                    FileOperationErrorKind.Unsupported,
                    "这个文件超过 100 MB，请交给压缩文件程序处理。");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
            using var input = entry.OpenEntryStream();
            using var output = new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81_920,
                FileOptions.SequentialScan);
            CopyBounded(input, output, MaxArchiveEntryBytes, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TryDeleteFile(destinationPath);
            throw;
        }
        catch (FileOperationException)
        {
            TryDeleteFile(destinationPath);
            throw;
        }
        catch (Exception exception) when (
            exception is InvalidFormatException or InvalidOperationException or
                FormatException or CryptographicException or IOException)
        {
            TryDeleteFile(destinationPath);
            throw new FileOperationException(
                FileOperationErrorKind.ArchiveCorrupt,
                "无法读取压缩包中的这个文件。",
                exception);
        }
    }

    private static byte[] ReadBoundedBytes(
        string path,
        int maximumBytes,
        CancellationToken cancellationToken)
    {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81_920,
            FileOptions.SequentialScan);
        using var memory = new MemoryStream();
        var buffer = new byte[81_920];
        var remaining = maximumBytes + 1;
        while (remaining > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = stream.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (read == 0)
            {
                break;
            }

            memory.Write(buffer, 0, read);
            remaining -= read;
        }

        return memory.ToArray();
    }

    private static (string Content, Encoding Encoding, bool IsTruncated) DecodeText(
        byte[] bytes,
        int maximumBytes)
    {
        var isTruncated = bytes.Length > maximumBytes;
        var length = Math.Min(bytes.Length, maximumBytes);
        var content = bytes.AsSpan(0, length);

        if (content.StartsWith(Encoding.UTF8.GetPreamble()))
        {
            return (Encoding.UTF8.GetString(content[3..]), Encoding.UTF8, isTruncated);
        }

        if (content.StartsWith(Encoding.Unicode.GetPreamble()))
        {
            return (Encoding.Unicode.GetString(content[2..]), Encoding.Unicode, isTruncated);
        }

        if (content.StartsWith(Encoding.BigEndianUnicode.GetPreamble()))
        {
            return (Encoding.BigEndianUnicode.GetString(content[2..]),
                Encoding.BigEndianUnicode, isTruncated);
        }

        try
        {
            var strictUtf8 = new UTF8Encoding(false, true);
            return (strictUtf8.GetString(content), Encoding.UTF8, isTruncated);
        }
        catch (DecoderFallbackException exception)
        {
            if (isTruncated &&
                exception.Index >= Math.Max(0, content.Length - 3) &&
                exception.Index > 0)
            {
                return (Encoding.UTF8.GetString(content[..exception.Index]),
                    Encoding.UTF8, true);
            }

            var gb18030 = Encoding.GetEncoding("GB18030");
            return (gb18030.GetString(content), gb18030, isTruncated);
        }
    }

    private static void CopyBounded(
        Stream input,
        Stream output,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81_920];
        long total = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = input.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                return;
            }

            total += read;
            if (total > maximumBytes)
            {
                throw new FileOperationException(
                    FileOperationErrorKind.Unsupported,
                    "解压后的文件超过预览大小限制。");
            }

            output.Write(buffer, 0, read);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

