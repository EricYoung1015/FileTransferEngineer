namespace FileManager.Maui.Services;

public interface IExternalFileOpener
{
    Task OpenAsync(
        string filePath,
        string displayName,
        CancellationToken cancellationToken = default);

    Task ShareAsync(
        string filePath,
        string displayName,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PreviewAppOption>> GetOpenOptionsAsync(
        string filePath,
        string mimeType,
        CancellationToken cancellationToken = default);

    Task OpenWithAsync(
        string filePath,
        string displayName,
        string mimeType,
        PreviewAppOption? application = null,
        CancellationToken cancellationToken = default);

    Task InstallAndroidPackageAsync(
        string filePath,
        CancellationToken cancellationToken = default);
}

public sealed record PreviewAppOption(
    string Label,
    string PackageName,
    string ActivityName,
    bool IsRecommended);

public sealed class ExternalFileOpenException : Exception
{
    public ExternalFileOpenException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
