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
}

public sealed class ExternalFileOpenException : Exception
{
    public ExternalFileOpenException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}
