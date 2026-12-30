using Microsoft.Extensions.Logging;

using CommunityToolkit.Maui;
using FileManager.Service;
using FileManager.Maui.Services;
using FileManager.Maui.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace FileTransferEngineer
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {
            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseMauiCommunityToolkit();

            builder.Services.AddSingleton(_ => new LocalFileService(
                Path.Combine(FileSystem.AppDataDirectory, "FileManager")));
            builder.Services.AddSingleton(_ => new IncomingFileImportService(
                Path.Combine(FileSystem.AppDataDirectory, "FileManager"),
                Path.Combine(FileSystem.AppDataDirectory, "FileManagerImport")));
            builder.Services.AddSingleton<IncomingImportTracker>();
            builder.Services.AddSingleton<FileChangeNotifier>();
            builder.Services.AddSingleton<IExternalFileOpener, ExternalFileOpener>();
            builder.Services.AddSingleton<PhoneWebDavService>();
            builder.Services.AddTransient<SettingsViewModel>();
            builder.Services.AddTransient<FileManager.Maui.Views.SettingsPage>();

#if ANDROID
            Microsoft.Maui.Handlers.EntryHandler.Mapper.AppendToMapping(
                "BorderlessEntry",
                (handler, _) =>
                {
                    handler.PlatformView.BackgroundTintList =
                        Android.Content.Res.ColorStateList.ValueOf(
                            Android.Graphics.Color.Transparent);
                });
#endif

#if DEBUG
    		builder.Logging.AddDebug();
#endif

            return builder.Build();
        }
    }
}
