namespace FileTransferEngineer
{
    public partial class AppShell : Shell
    {
        public AppShell(FileManager.Service.LocalFileService fileService)
        {
            InitializeComponent();
            Routing.RegisterRoute(
                "settings",
                typeof(FileManager.Maui.Views.SettingsPage));
            MainContent.Content = new MainPage(fileService);
        }
    }
}
