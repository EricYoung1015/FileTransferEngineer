namespace FileTransferEngineer
{
    public partial class AppShell : Shell
    {
        public AppShell(
            FileManager.Service.LocalFileService fileService,
            FileManager.Maui.Services.IncomingImportTracker incomingImports,
            FileManager.Maui.Services.FileChangeNotifier fileChanges,
            FileManager.Maui.Services.IExternalFileOpener externalFileOpener,
            FileManager.Maui.Services.IFilePreviewNavigator previewNavigator)
        {
            InitializeComponent();
            Routing.RegisterRoute(
                "settings",
                typeof(FileManager.Maui.Views.SettingsPage));
            MainContent.Content = new MainPage(
                fileService,
                incomingImports,
                fileChanges,
                externalFileOpener,
                previewNavigator);
        }
    }
}
