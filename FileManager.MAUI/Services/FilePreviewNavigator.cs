using FileManager.Maui.Views;
using FileManager.Service;

namespace FileManager.Maui.Services;

public interface IFilePreviewNavigator
{
    Task OpenAsync(PreviewSourceFile source, CancellationToken cancellationToken = default);
}

public sealed class FilePreviewNavigator : IFilePreviewNavigator
{
    private readonly PreviewContentService _contentService;
    private readonly OfficePreviewBuilder _officeBuilder;
    private readonly PreviewStagingArea _stagingArea;
    private readonly IExternalFileOpener _externalOpener;

    public FilePreviewNavigator(
        PreviewContentService contentService,
        OfficePreviewBuilder officeBuilder,
        PreviewStagingArea stagingArea,
        IExternalFileOpener externalOpener)
    {
        _contentService = contentService;
        _officeBuilder = officeBuilder;
        _stagingArea = stagingArea;
        _externalOpener = externalOpener;
    }

    public Task OpenAsync(
        PreviewSourceFile source,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var navigation = Shell.Current?.Navigation
                ?? throw new InvalidOperationException("预览页面当前不可用。");
            var page = new PreviewPage(
                source,
                _contentService,
                _officeBuilder,
                _stagingArea,
                _externalOpener);
            await navigation.PushAsync(page);
        });
    }
}
