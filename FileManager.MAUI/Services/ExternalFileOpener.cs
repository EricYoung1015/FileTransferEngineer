#if ANDROID
using Android.Content;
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
            ActivityFlags.GrantReadUriPermission |
            ActivityFlags.GrantWriteUriPermission);

        var chooser = Intent.CreateChooser(viewIntent, OpenChooserTitle);
        chooser?.AddFlags(
            ActivityFlags.NewTask |
            ActivityFlags.GrantReadUriPermission |
            ActivityFlags.GrantWriteUriPermission);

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
