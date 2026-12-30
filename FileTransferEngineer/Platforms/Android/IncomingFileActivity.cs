using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Widget;
using Uri = Android.Net.Uri;

#pragma warning disable CA1416, CA1422 // Branches below support API 21 through the current SDK.

namespace FileTransferEngineer
{
    /// <summary>
    /// A small, invisible save destination. It accepts a system share request
    /// and immediately transfers the granted file addresses to a foreground
    /// import service before returning to the source application.
    /// </summary>
    [Activity(
        Exported = true,
        NoHistory = true,
        ExcludeFromRecents = true,
        Theme = "@android:style/Theme.Translucent.NoTitleBar",
        Label = "@string/save_to_app")]
    [IntentFilter(
        new[] { Intent.ActionSend },
        Categories = new[] { Intent.CategoryDefault },
        DataMimeType = "*/*")]
    [IntentFilter(
        new[] { Intent.ActionSendMultiple },
        Categories = new[] { Intent.CategoryDefault },
        DataMimeType = "*/*")]
    public sealed class IncomingFileActivity : Activity
    {
        protected override void OnCreate(Bundle? savedInstanceState)
        {
            base.OnCreate(savedInstanceState);

            var uris = GetFileUris(Intent);
            if (uris.Count == 0)
            {
                Toast.MakeText(
                    this,
                    "这里只能保存文件，不能保存纯文字或网页。",
                    ToastLength.Long)?.Show();
                Finish();
                return;
            }

            var serviceIntent = new Intent(this, typeof(IncomingFileService));
            serviceIntent.PutStringArrayListExtra(
                IncomingFileService.ExtraUris,
                uris.Select(uri => uri.ToString() ?? string.Empty).ToList());
            serviceIntent.PutExtra(
                IncomingFileService.ExtraBatchId,
                Guid.NewGuid().ToString("N"));

            if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            {
                StartForegroundService(serviceIntent);
            }
            else
            {
                StartService(serviceIntent);
            }

            var message = uris.Count == 1
                ? "正在保存到收件箱…"
                : $"正在保存 {uris.Count} 个文件到收件箱…";
            Toast.MakeText(this, message, ToastLength.Short)?.Show();
            Finish();
        }

        private static IReadOnlyList<Uri> GetFileUris(Intent? intent)
        {
            if (intent is null)
            {
                return [];
            }

            var candidates = new List<Uri>();
            if (intent.Action is not (Intent.ActionSend or Intent.ActionSendMultiple))
            {
                return [];
            }

            var clipData = intent.ClipData;
            if (clipData is not null)
            {
                for (var index = 0; index < clipData.ItemCount; index++)
                {
                    AddCandidate(candidates, clipData.GetItemAt(index)?.Uri);
                }
            }

            var single = intent.GetParcelableExtra(Intent.ExtraStream);
            if (single is Uri singleUri)
            {
                AddCandidate(candidates, singleUri);
            }

            var multiple = intent.GetParcelableArrayListExtra(Intent.ExtraStream);
            if (multiple is not null)
            {
                foreach (var item in multiple)
                {
                    if (item is Uri uri)
                    {
                        AddCandidate(candidates, uri);
                    }
                }
            }

            return candidates
                .GroupBy(uri => uri.ToString(), StringComparer.Ordinal)
                .Select(group => group.First())
                .ToArray();
        }

        private static void AddCandidate(ICollection<Uri> candidates, Uri? uri)
        {
            if (uri is null)
            {
                return;
            }

            var scheme = uri.Scheme;
            if (string.Equals(scheme, ContentResolver.SchemeContent, StringComparison.Ordinal) ||
                string.Equals(scheme, ContentResolver.SchemeFile, StringComparison.Ordinal))
            {
                candidates.Add(uri);
            }
        }
    }
}

#pragma warning restore CA1416, CA1422
