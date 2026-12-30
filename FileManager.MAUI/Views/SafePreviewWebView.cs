namespace FileManager.Maui.Views;

public sealed class SafePreviewWebView : WebView
{
    public SafePreviewWebView()
    {
        Navigating += OnNavigating;
    }

    private void OnNavigating(object? sender, WebNavigatingEventArgs eventArgs)
    {
        if (!string.IsNullOrWhiteSpace(eventArgs.Url) &&
            !eventArgs.Url.StartsWith("about:blank", StringComparison.OrdinalIgnoreCase) &&
            !eventArgs.Url.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase))
        {
            eventArgs.Cancel = true;
        }
    }
}
