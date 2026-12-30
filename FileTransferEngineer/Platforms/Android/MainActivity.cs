using Android.App;
using Android.Content.PM;
using Android.Content;
using Android.OS;
using FileManager.Maui.Services;

namespace FileTransferEngineer
{
    [Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
    public class MainActivity : MauiAppCompatActivity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);
            if (savedInstanceState is null)
            {
                HandleOpenInboxIntent(Intent);
            }
        }

        protected override void OnNewIntent(Intent? intent)
        {
            base.OnNewIntent(intent);
            HandleOpenInboxIntent(intent);
        }

        private static void HandleOpenInboxIntent(Intent? intent)
        {
            if (intent?.GetBooleanExtra(IncomingFileService.ExtraOpenInbox, false) != true)
            {
                return;
            }

            intent.RemoveExtra(IncomingFileService.ExtraOpenInbox);
            IncomingImportTracker.Current?.RequestOpenInbox();
        }
    }
}
