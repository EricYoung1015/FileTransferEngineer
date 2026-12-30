namespace FileManager.Service;

public enum PreviewCategory
{
    Pdf,
    Word,
    Spreadsheet,
    Presentation,
    Image,
    Text,
    Csv,
    Zip,
    Archive,
    Package,
    Audio,
    Video,
    Other
}

public enum PreviewAvailability
{
    BuiltIn,
    ExternalOnly
}

public sealed record PreviewFileType(
    PreviewCategory Category,
    PreviewAvailability Availability,
    string MimeType,
    string Description,
    string Extension);

public sealed record PreviewText(
    string Content,
    bool IsTruncated,
    string EncodingName);

public sealed record CsvPreview(
    IReadOnlyList<IReadOnlyList<string>> Rows,
    int ColumnCount,
    bool IsTruncated,
    string Message);

public sealed record PreviewArchiveEntry(
    int Index,
    string FullPath,
    string Name,
    string ParentPath,
    bool IsDirectory,
    long UncompressedSize,
    long CompressedSize,
    DateTimeOffset? ModifiedAt,
    bool IsEncrypted,
    bool IsLink);

public sealed record PreviewArchiveListing(
    IReadOnlyList<PreviewArchiveEntry> Entries,
    long UncompressedSize,
    bool IsComplete,
    bool IsTruncated,
    string Message);

public sealed record PreviewSourceFile(
    string Id,
    string FullPath,
    string DisplayName,
    long Size,
    DateTimeOffset ModifiedAt);

public sealed record OfficePreviewContent(
    string Html,
    string Description,
    IReadOnlyList<string> Notices,
    bool IsPartial = false,
    int RenderedSections = 0,
    string? PlainText = null);

