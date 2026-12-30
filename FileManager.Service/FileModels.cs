namespace FileManager.Service;

public enum FileEntryKind
{
    File,
    Directory
}

public sealed record FileEntry(
    string RelativePath,
    string Name,
    FileEntryKind Kind,
    long? Size,
    DateTimeOffset ModifiedAt);

public enum FilePreviewKind
{
    Text,
    Image,
    Unsupported
}

public sealed record FilePreview(
    FilePreviewKind Kind,
    string? Text = null,
    byte[]? ImageBytes = null,
    bool IsTruncated = false,
    string? Message = null);

public sealed record FileOperationProgress(
    string Message,
    int? Percentage = null);

public sealed record FileInfoSnapshot(
    string RelativePath,
    string Name,
    FileEntryKind Kind,
    long Size,
    DateTimeOffset CreatedAt,
    DateTimeOffset ModifiedAt,
    int FileCount = 0,
    int FolderCount = 0,
    bool IsPartial = false);

public enum FileOperationErrorKind
{
    InvalidPath,
    InvalidName,
    InvalidOperation,
    NotFound,
    NameConflict,
    AccessDenied,
    AuthenticationRequired,
    NetworkError,
    ProtocolError,
    Unsupported,
    ArchiveUnsupported,
    ArchiveProtected,
    ArchiveCorrupt,
    InsufficientSpace,
    FileSystemError
}

public sealed class FileOperationException : Exception
{
    public FileOperationException(
        FileOperationErrorKind errorKind,
        string message,
        Exception? innerException = null)
        : base(message, innerException)
    {
        ErrorKind = errorKind;
    }

    public FileOperationErrorKind ErrorKind { get; }
}
