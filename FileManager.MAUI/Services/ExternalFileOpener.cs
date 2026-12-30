#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Android.Widget;
using AndroidFileProvider = AndroidX.Core.Content.FileProvider;
using JavaFile = Java.IO.File;
#endif

namespace FileManager.Maui.Services;

public sealed class ExternalFileOpener : IExternalFileOpener
{
    private const string OpenChooserTitle = "用其他应用打开";
    private const string ShareChooserTitle = "发送到其他应用";

    public Task OpenAsync(
        string filePath,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        cancellationToken.ThrowIfCancellationRequested();

#if ANDROID
        return MainThread.InvokeOnMainThreadAsync(
            () => OpenOnAndroid(filePath, displayName));
#elif WINDOWS
        return OpenOnWindowsAsync(filePath, cancellationToken);
#else
        throw new ExternalFileOpenException(
            "当前平台暂不支持选择其他应用打开文件。");
#endif
    }

    public Task ShareAsync(
        string filePath,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        cancellationToken.ThrowIfCancellationRequested();

#if ANDROID
        return MainThread.InvokeOnMainThreadAsync(
            () => ShareOnAndroid(filePath, displayName));
#else
        return ShareWithSystemAsync(
            filePath,
            displayName,
            cancellationToken);
#endif
    }

    public Task<IReadOnlyList<PreviewAppOption>> GetOpenOptionsAsync(
        string filePath,
        string mimeType,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        cancellationToken.ThrowIfCancellationRequested();

#if ANDROID
        return MainThread.InvokeOnMainThreadAsync(
            () => FindOpenOptions(filePath, mimeType));
#else
        return Task.FromResult<IReadOnlyList<PreviewAppOption>>([]);
#endif
    }

    public Task OpenWithAsync(
        string filePath,
        string displayName,
        string mimeType,
        PreviewAppOption? application = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentException.ThrowIfNullOrWhiteSpace(mimeType);
        cancellationToken.ThrowIfCancellationRequested();

#if ANDROID
        return MainThread.InvokeOnMainThreadAsync(() =>
            OpenWithOnAndroid(filePath, displayName, mimeType, application));
#else
        return OpenAsync(filePath, displayName, cancellationToken);
#endif
    }

    public Task InstallAndroidPackageAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

#if ANDROID
        return Task.Run(
            () => InstallPackageOnAndroid(filePath, cancellationToken),
            cancellationToken);
#else
        throw new ExternalFileOpenException("只有 Android 设备可以安装 APK 文件。");
#endif
    }

#if ANDROID
    private static void OpenOnAndroid(string filePath, string displayName)
    {
        var context = Android.App.Application.Context;
        var contentUri = CreateContentUri(context, filePath);
        var mimeType = ResolveMimeType(filePath);
        var viewIntent = new Intent(Intent.ActionView);
        viewIntent.SetDataAndType(contentUri, mimeType);
        viewIntent.ClipData = ClipData.NewRawUri(displayName, contentUri);
        viewIntent.AddFlags(
            ActivityFlags.GrantReadUriPermission);

        var chooser = Intent.CreateChooser(viewIntent, OpenChooserTitle);
        chooser?.AddFlags(
            ActivityFlags.NewTask |
            ActivityFlags.GrantReadUriPermission);

        try
        {
            context.StartActivity(chooser);
        }
        catch (ActivityNotFoundException exception)
        {
            throw new ExternalFileOpenException(
                "没有可用于打开此文件的应用。",
                exception);
        }
        catch (Java.Lang.Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法打开应用选择器，请稍后重试。",
                exception);
        }
    }

    private static IReadOnlyList<PreviewAppOption> FindOpenOptions(
        string filePath,
        string mimeType)
    {
        var context = Android.App.Application.Context;
        var packageManager = context.PackageManager!;
        var probeUri = Android.Net.Uri.Parse("content://preview.local/file");
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(probeUri, mimeType);
        var activities = packageManager.QueryIntentActivities(
            intent,
            PackageInfoFlags.MatchDefaultOnly) ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var options = new List<PreviewAppOption>();

        foreach (var item in activities)
        {
            var activity = item.ActivityInfo;
            if (activity is null ||
                string.IsNullOrWhiteSpace(activity.PackageName) ||
                string.Equals(activity.PackageName, context.PackageName, StringComparison.Ordinal))
            {
                continue;
            }

            var activityName = activity.Name ?? string.Empty;
            if (!seen.Add(activity.PackageName + "/" + activityName))
            {
                continue;
            }

            var label = activity.ApplicationInfo is null
                ? activity.PackageName
                : packageManager.GetApplicationLabel(activity.ApplicationInfo)?.ToString()
                    ?? activity.PackageName;
            options.Add(new PreviewAppOption(
                label,
                activity.PackageName,
                activityName,
                IsRecommendedHandler(activity.PackageName, label, mimeType, filePath)));
        }

        return options
            .OrderByDescending(option => option.IsRecommended)
            .ThenBy(option => option.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private static bool IsRecommendedHandler(
        string packageName,
        string label,
        string mimeType,
        string filePath)
    {
        var identity = (packageName + " " + label).ToLowerInvariant();
        if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return identity.Contains("gallery") ||
                   identity.Contains("photos") ||
                   identity.Contains("相册") ||
                   identity.Contains("图库");
        }

        if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) ||
            mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
        {
            return identity.Contains("vlc") ||
                   identity.Contains("mxtech") ||
                   identity.Contains("player") ||
                   identity.Contains("播放");
        }

        if (mimeType.Contains("zip", StringComparison.OrdinalIgnoreCase) ||
            mimeType.Contains("rar", StringComparison.OrdinalIgnoreCase) ||
            mimeType.Contains("7z", StringComparison.OrdinalIgnoreCase) ||
            Path.GetExtension(filePath) is ".rar" or ".7z")
        {
            return identity.Contains("zarchiver") ||
                   identity.Contains("rar") ||
                   identity.Contains("7zip") ||
                   identity.Contains("winzip") ||
                   identity.Contains("解压");
        }

        if (mimeType == "application/pdf")
        {
            return identity.Contains("adobe") ||
                   identity.Contains("acrobat") ||
                   identity.Contains("pdf") ||
                   identity.Contains("wps") ||
                   identity.Contains("office");
        }

        return identity.Contains("word") ||
               identity.Contains("excel") ||
               identity.Contains("powerpoint") ||
               identity.Contains("office") ||
               identity.Contains("wps") ||
               identity.Contains("一路") ||
               identity.Contains("collabora") ||
               identity.Contains("文本编辑") ||
               identity.Contains("text editor");
    }

    private static void OpenWithOnAndroid(
        string filePath,
        string displayName,
        string mimeType,
        PreviewAppOption? application)
    {
        var context = Android.App.Application.Context;
        var contentUri = CreateContentUri(context, filePath);
        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(contentUri, mimeType);
        intent.ClipData = ClipData.NewRawUri(displayName, contentUri);
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        if (application is not null)
        {
            intent.SetComponent(new ComponentName(
                application.PackageName,
                application.ActivityName));
        }

        var launchIntent = application is null
            ? Intent.CreateChooser(intent, OpenChooserTitle)
            : intent;
        launchIntent?.AddFlags(
            ActivityFlags.NewTask | ActivityFlags.GrantReadUriPermission);
        try
        {
            context.StartActivity(launchIntent);
        }
        catch (ActivityNotFoundException exception)
        {
            throw new ExternalFileOpenException(
                "没有可用于打开此文件的应用。",
                exception);
        }
        catch (Java.Lang.Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法打开这个应用，请重新选择。",
                exception);
        }
    }

    private static void InstallPackageOnAndroid(
        string filePath,
        CancellationToken cancellationToken)
    {
        var context = Android.App.Application.Context;
        if (OperatingSystem.IsAndroidVersionAtLeast(26) &&
            !context.PackageManager!.CanRequestPackageInstalls())
        {
            try
            {
                var settings = new Intent(
                    Settings.ActionManageUnknownAppSources,
                    Android.Net.Uri.Parse("package:" + context.PackageName));
                settings.AddFlags(ActivityFlags.NewTask);
                context.StartActivity(settings);
                return;
            }
            catch (ActivityNotFoundException exception)
            {
                throw new ExternalFileOpenException(
                    "无法打开安装未知应用的设置，请手动允许后重试。",
                    exception);
            }
        }

        PackageInstaller.Session? session = null;
        var installer = context.PackageManager!.PackageInstaller
            ?? throw new ExternalFileOpenException("系统安装器不可用。");
        try
        {
            var parameters = new PackageInstaller.SessionParams(
                PackageInstallMode.FullInstall);
            parameters.SetSize(new JavaFile(filePath).Length());
            var sessionId = installer.CreateSession(parameters);
            session = installer.OpenSession(sessionId);
            using (var input = new FileStream(
                       filePath,
                       FileMode.Open,
                       FileAccess.Read,
                       FileShare.Read))
            using (var output = session.OpenWrite("package.apk", 0, input.Length))
            {
                var buffer = new byte[81_920];
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var read = input.Read(buffer, 0, buffer.Length);
                    if (read == 0)
                    {
                        break;
                    }

                    output.Write(buffer, 0, read);
                }

                session.Fsync(output);
            }

            var action = context.PackageName + ".PREVIEW_PACKAGE_INSTALLED." +
                         Guid.NewGuid().ToString("N");
            var receiver = new PackageInstallReceiver();
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
            {
                context.RegisterReceiver(
                    receiver,
                    new IntentFilter(action),
                    ReceiverFlags.NotExported);
            }
            else
            {
                context.RegisterReceiver(receiver, new IntentFilter(action));
            }

            var callbackFlags = PendingIntentFlags.UpdateCurrent;
            if (OperatingSystem.IsAndroidVersionAtLeast(23))
            {
                callbackFlags |= PendingIntentFlags.Immutable;
            }

            var callback = PendingIntent.GetBroadcast(
                context,
                0,
                new Intent(action).SetPackage(context.PackageName),
                callbackFlags);
            session.Commit(callback?.IntentSender
                ?? throw new ExternalFileOpenException("无法启动系统安装确认。"));
        }
        catch (ExternalFileOpenException)
        {
            throw;
        }
        catch (Java.Lang.Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法把安装包交给系统安装器。",
                exception);
        }
        finally
        {
            session?.Close();
        }
    }

    private sealed class PackageInstallReceiver : BroadcastReceiver
    {
        public override void OnReceive(Context? context, Intent? intent)
        {
            var status = intent?.GetIntExtra(
                PackageInstaller.ExtraStatus,
                (int)PackageInstallStatus.Failure) ??
                (int)PackageInstallStatus.Failure;
            if (status == (int)PackageInstallStatus.PendingUserAction)
            {
                Intent? confirmation;
                if (OperatingSystem.IsAndroidVersionAtLeast(33))
                {
                    confirmation = intent?.GetParcelableExtra(
                        Intent.ExtraIntent,
                        Java.Lang.Class.FromType(typeof(Intent))) as Intent;
                }
                else
                {
#pragma warning disable CA1422
                    confirmation = intent?.GetParcelableExtra(Intent.ExtraIntent) as Intent;
#pragma warning restore CA1422
                }

                confirmation?.AddFlags(ActivityFlags.NewTask);
                context?.StartActivity(confirmation);
            }
            else if (status == (int)PackageInstallStatus.Failure)
            {
                Toast.MakeText(
                    Android.App.Application.Context,
                    "安装没有完成，请检查安装包或系统提示。",
                    ToastLength.Short)?.Show();
            }

            try
            {
                context?.UnregisterReceiver(this);
            }
            catch (Java.Lang.IllegalArgumentException)
            {
            }
        }
    }

    private static void ShareOnAndroid(string filePath, string displayName)
    {
        var context = Android.App.Application.Context;
        var contentUri = CreateContentUri(context, filePath);
        var shareIntent = new Intent(Intent.ActionSend);
        // WeChat and several document-sharing apps only register a generic
        // ACTION_SEND receiver, so keep the intent MIME broad for sharing.
        shareIntent.SetType("*/*");
        shareIntent.PutExtra(Intent.ExtraStream, contentUri);
        shareIntent.PutExtra(Intent.ExtraTitle, displayName);
        shareIntent.ClipData = ClipData.NewRawUri(displayName, contentUri);
        shareIntent.AddFlags(ActivityFlags.GrantReadUriPermission);

        var chooser = Intent.CreateChooser(shareIntent, ShareChooserTitle);
        chooser?.AddFlags(
            ActivityFlags.NewTask |
            ActivityFlags.GrantReadUriPermission);

        try
        {
            context.StartActivity(chooser);
        }
        catch (ActivityNotFoundException exception)
        {
            throw new ExternalFileOpenException(
                "没有可用于发送此文件的应用。",
                exception);
        }
        catch (Java.Lang.Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法打开系统分享面板，请稍后重试。",
                exception);
        }
    }

    private static Android.Net.Uri CreateContentUri(
        Android.Content.Context context,
        string filePath)
    {
        Android.Net.Uri? resolvedUri;
        try
        {
            resolvedUri = AndroidFileProvider.GetUriForFile(
                context,
                $"{context.PackageName}.fileprovider",
                new JavaFile(filePath));
        }
        catch (Java.Lang.Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法准备要交给其他应用的文件。",
                exception);
        }

        return resolvedUri ?? throw new ExternalFileOpenException(
            "无法准备要交给其他应用的文件。");
    }

    private static string ResolveMimeType(string filePath)
    {
        var extension = Path.GetExtension(filePath).TrimStart('.');
        if (extension.Length == 0)
        {
            return "application/octet-stream";
        }

        return extension.ToLowerInvariant() switch
        {
            "jpg" or "jpeg" => "image/jpeg",
            "png" => "image/png",
            "gif" => "image/gif",
            "bmp" => "image/bmp",
            "webp" => "image/webp",
            "heic" or "heif" => "image/heic",
            "tif" or "tiff" => "image/tiff",
            "svg" => "image/svg+xml",
            "txt" or "log" or "ini" or "cfg" or "conf" => "text/plain",
            "md" or "markdown" => "text/markdown",
            "html" or "htm" => "text/html",
            "css" => "text/css",
            "csv" => "text/csv",
            "xml" => "application/xml",
            "json" => "application/json",
            "yaml" or "yml" => "application/yaml",
            "js" or "mjs" => "text/javascript",
            "ts" => "text/plain",
            "pdf" => "application/pdf",
            "rtf" => "application/rtf",
            "doc" => "application/msword",
            "docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            "xls" => "application/vnd.ms-excel",
            "xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "ppt" => "application/vnd.ms-powerpoint",
            "pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            "odt" => "application/vnd.oasis.opendocument.text",
            "ods" => "application/vnd.oasis.opendocument.spreadsheet",
            "epub" => "application/epub+zip",
            "mp3" => "audio/mpeg",
            "wav" => "audio/wav",
            "flac" => "audio/flac",
            "aac" => "audio/aac",
            "m4a" => "audio/mp4",
            "ogg" => "audio/ogg",
            "amr" => "audio/amr",
            "mp4" or "m4v" => "video/mp4",
            "mov" => "video/quicktime",
            "avi" => "video/x-msvideo",
            "mkv" => "video/x-matroska",
            "webm" => "video/webm",
            "3gp" => "video/3gpp",
            "zip" => "application/zip",
            "rar" => "application/vnd.rar",
            "7z" => "application/x-7z-compressed",
            "tar" => "application/x-tar",
            "gz" => "application/gzip",
            "apk" => "application/vnd.android.package-archive",
            _ => "application/octet-stream"
        };
    }
#elif WINDOWS
    private static async Task OpenOnWindowsAsync(
        string filePath,
        CancellationToken cancellationToken)
    {
        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(
                    Environment.SystemDirectory,
                    "rundll32.exe"),
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.ArgumentList.Add("shell32.dll,OpenAs_RunDLL");
            startInfo.ArgumentList.Add(filePath);

            using var process = System.Diagnostics.Process.Start(startInfo);
            if (process is null)
            {
                throw new ExternalFileOpenException(
                    "无法打开“用其他应用打开”窗口。");
            }

            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ExternalFileOpenException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法打开“用其他应用打开”窗口。",
                exception);
        }
    }
#endif

#if !ANDROID
    private static async Task ShareWithSystemAsync(
        string filePath,
        string displayName,
        CancellationToken cancellationToken)
    {
        try
        {
            var request = new ShareFileRequest
            {
                Title = ShareChooserTitle,
                File = new ShareFile(filePath, displayName)
            };
            await MainThread.InvokeOnMainThreadAsync(
                () => Share.Default.RequestAsync(request));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ExternalFileOpenException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new ExternalFileOpenException(
                "无法打开系统分享面板，请稍后重试。",
                exception);
        }
    }
#endif
}
