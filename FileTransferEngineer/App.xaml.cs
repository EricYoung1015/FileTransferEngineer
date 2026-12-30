using Microsoft.Extensions.DependencyInjection;

using FileManager.Service;
using FileManager.Maui.Services;

namespace FileTransferEngineer
{
    public partial class App : Application
    {
        private readonly LocalFileService _fileService;
        private readonly PhoneWebDavService _webDav;

        public App(LocalFileService fileService, PhoneWebDavService webDav)
        {
            InitializeComponent();
            _fileService = fileService;
            _webDav = webDav;
            AppThemeService.Initialize();
            _ = _webDav.RestoreAsync();
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell(_fileService));
        }
    }
}
