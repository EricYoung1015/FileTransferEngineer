namespace FileTransferEngineer
{
    public partial class MainPage : ContentPage
    {
        public MainPage(FileManager.Service.LocalFileService fileService)
        {
            InitializeComponent();
            PageRoot.Children.Add(new FileManager.Maui.Views.FileManagerView(fileService));
        }
    }
}
