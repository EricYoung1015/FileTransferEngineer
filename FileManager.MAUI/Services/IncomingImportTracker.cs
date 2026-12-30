namespace FileManager.Maui.Services;

public sealed record IncomingImportNotice(
    long Id,
    string Message,
    bool OpenInbox);

/// <summary>
/// Connects background file imports with the visible file manager without
/// depending on Android types in the user interface.
/// </summary>
public sealed class IncomingImportTracker
{
    private readonly object _sync = new();
    private readonly List<IncomingImportNotice> _pending = [];
    private long _nextId;

    public static IncomingImportTracker? Current { get; private set; }

    public IncomingImportTracker()
    {
        Current = this;
    }

    public event EventHandler? Changed;

    public void Publish(string message, bool openInbox)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        lock (_sync)
        {
            _pending.Add(new IncomingImportNotice(
                Interlocked.Increment(ref _nextId),
                message,
                openInbox));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RequestOpenInbox()
    {
        Publish("文件已保存在收件箱。", openInbox: true);
    }

    public IReadOnlyList<IncomingImportNotice> TakePending()
    {
        lock (_sync)
        {
            if (_pending.Count == 0)
            {
                return [];
            }

            var notices = _pending.ToArray();
            _pending.Clear();
            return notices;
        }
    }
}
