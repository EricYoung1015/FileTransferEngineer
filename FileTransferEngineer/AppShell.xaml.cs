namespace FileTransferEngineer
{
    public partial class AppShell : Shell
    {
        public AppShell(FileManager.Service.LocalFileService fileService)
        {
            InitializeComponent();
            MainContent.Content = new MainPage(fileService);
        }
    }
}
