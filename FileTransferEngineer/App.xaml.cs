using Microsoft.Extensions.DependencyInjection;

using FileManager.Service;
using FileManager.Maui.Services;

namespace FileTransferEngineer
{
    public partial class App : Application
    {
        private readonly LocalFileService _fileService;
        private readonly PhoneWebDavService _webDav;
        private readonly IncomingImportTracker _incomingImports;
        private readonly FileChangeNotifier _fileChanges;
        private readonly IExternalFileOpener _externalFileOpener;
        private readonly IFilePreviewNavigator _previewNavigator;

        public App(
            LocalFileService fileService,
            PhoneWebDavService webDav,
            IncomingImportTracker incomingImports,
            FileChangeNotifier fileChanges,
            IExternalFileOpener externalFileOpener,
            IFilePreviewNavigator previewNavigator)
        {
            InitializeComponent();
            _fileService = fileService;
            _webDav = webDav;
            _incomingImports = incomingImports;
            _fileChanges = fileChanges;
            _externalFileOpener = externalFileOpener;
            _previewNavigator = previewNavigator;
            AppThemeService.Initialize();
            _ = _webDav.RestoreAsync();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell(
                _fileService,
                _incomingImports,
                _fileChanges,
                _externalFileOpener,
                _previewNavigator));
        }
    }
}
