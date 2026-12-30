namespace FileManager.Maui.Services;

/// <summary>Signals that a background service changed the managed file tree.</summary>
public sealed class FileChangeNotifier
{
    public event EventHandler? Changed;

    public void Notify()
    {
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
