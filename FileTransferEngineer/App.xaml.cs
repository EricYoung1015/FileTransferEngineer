using Microsoft.Extensions.DependencyInjection;

using FileManager.Service;

namespace FileTransferEngineer
{
    public partial class App : Application
    {
        private readonly LocalFileService _fileService;

        public App(LocalFileService fileService)
        {
            InitializeComponent();
            _fileService = fileService;
        }

        protected override Window CreateWindow(IActivationState? activationState)
        {
            return new Window(new AppShell(_fileService));
        }
    }
}
