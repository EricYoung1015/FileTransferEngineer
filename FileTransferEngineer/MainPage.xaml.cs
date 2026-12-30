namespace FileTransferEngineer
{
    public partial class MainPage : ContentPage
    {
        private readonly FileManager.Maui.Views.FileManagerView _fileManager;

        public MainPage(FileManager.Service.LocalFileService fileService)
        {
            InitializeComponent();
            _fileManager = new FileManager.Maui.Views.FileManagerView(fileService);
            PageRoot.Children.Add(_fileManager);
        }

        protected override async void OnAppearing()
        {
            base.OnAppearing();
            await _fileManager.ViewModel.ActivateAsync();
        }
    }
}
