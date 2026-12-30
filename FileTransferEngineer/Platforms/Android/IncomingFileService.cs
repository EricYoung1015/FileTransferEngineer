using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.OS;
using Android.Provider;
using FileManager.Maui.Services;
using FileManager.Service;

#pragma warning disable CA1416, CA1422 // Branches below support API 21 through the current SDK.

namespace FileTransferEngineer
{
    [Service(
        Exported = false,
        ForegroundServiceType = ForegroundService.TypeDataSync)]
    public sealed class IncomingFileService : Service
    {
        public const string ExtraUris = "FileTransferEngineer.Incoming.Uris";
        public const string ExtraBatchId = "FileTransferEngineer.Incoming.Batch";
        public const string ExtraOpenInbox = "FileTransferEngineer.OpenInbox";

        private const string NotificationChannelId = "incoming_files";
        private const int ProgressNotificationId = 2101;
        private const int ResultNotificationId = 2102;

        private readonly object _queueLock = new();
        private readonly Queue<PendingImport> _queue = [];
        private readonly Dictionary<string, BatchState> _batches = [];
        private IncomingFileImportService? _importer;
        private NotificationManager? _notificationManager;
        private bool _processing;
        private int _savedCount;
        private int _failedCount;
        private string? _firstFailure;

        public override void OnCreate()
        {
            base.OnCreate();
            _notificationManager =
                GetSystemService(NotificationService) as NotificationManager;
            CreateNotificationChannel();

            var appData = FilesDir?.AbsolutePath ??
                          Android.App.Application.Context.FilesDir?.AbsolutePath ??
                          throw new InvalidOperationException("应用存储不可用。");
            _importer = new IncomingFileImportService(
                Path.Combine(appData, "FileManager"),
                Path.Combine(appData, "FileManagerImport"));
            _importer.CleanupTemporaryFiles();
        }

        public override StartCommandResult OnStartCommand(
            Intent? intent,
            StartCommandFlags flags,
            int startId)
        {
            var uris = intent?.GetStringArrayListExtra(ExtraUris);
            if (uris is null || uris.Count == 0)
            {
                StopSelfResult(startId);
                return StartCommandResult.NotSticky;
            }

            var batchId = intent?.GetStringExtra(ExtraBatchId) ??
                          Guid.NewGuid().ToString("N");
            StartForegroundImport(uris.Count);

            lock (_queueLock)
            {
                if (!_batches.TryGetValue(batchId, out var batch))
                {
                    batch = new BatchState();
                    _batches.Add(batchId, batch);
                }

                foreach (var value in uris)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        _queue.Enqueue(new PendingImport(batchId, value));
                        batch.Total++;
                    }
                }

                if (!_processing)
                {
                    _processing = true;
                    _ = Task.Run(ProcessQueueAsync);
                }
            }

            return StartCommandResult.NotSticky;
        }

        public override IBinder? OnBind(Intent? intent) => null;

        public override void OnDestroy()
        {
            _notificationManager?.Cancel(ProgressNotificationId);
            base.OnDestroy();
        }

        private async Task ProcessQueueAsync()
        {
            while (TryDequeue(out var pending))
            {
                await ImportOneAsync(pending).ConfigureAwait(false);
            }

            lock (_queueLock)
            {
                if (_queue.Count == 0)
                {
                    _processing = false;
                }
                else
                {
                    // A new request arrived just as the previous queue ended.
                    _ = Task.Run(ProcessQueueAsync);
                    return;
                }
            }

            ShowResultNotification();
            new Handler(Looper.MainLooper!).Post(() =>
            {
                lock (_queueLock)
                {
                    if (_queue.Count > 0 || _processing)
                    {
                        return;
                    }
                }

                StopForegroundService();
            });
        }

        private bool TryDequeue(out PendingImport pending)
        {
            lock (_queueLock)
            {
                if (_queue.TryDequeue(out pending!))
                {
                    return true;
                }
            }

            pending = null!;
            return false;
        }

        private async Task ImportOneAsync(PendingImport pending)
        {
            if (_importer is null)
            {
                RecordFailure(pending.BatchId, "应用存储不可用。");
                return;
            }

            var uri = Android.Net.Uri.Parse(pending.Uri);
            if (uri is null)
            {
                RecordFailure(pending.BatchId, "来源应用提供了无效的文件地址。");
                return;
            }

            var info = ReadFileInfo(uri);
            UpdateProgressNotification(
                string.IsNullOrWhiteSpace(info.SuggestedName)
                    ? "正在保存文件…"
                    : $"正在保存“{info.SuggestedName}”",
                null,
                info.ReportedLength is null or <= 0);

            try
            {
                var resolver = ContentResolver ??
                               throw new FileOperationException(
                                   FileOperationErrorKind.AccessDenied,
                                   "应用无法访问来源文件。");
                var sourceStream = resolver.OpenInputStream(uri);
                if (sourceStream is null)
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.AccessDenied,
                        "来源应用没有提供可读取的文件。");
                }

                await using var source = sourceStream;
                var progress = new InlineProgress(percent =>
                    UpdateProgressNotification(
                        string.IsNullOrWhiteSpace(info.SuggestedName)
                            ? "正在保存文件…"
                            : $"正在保存“{info.SuggestedName}”",
                        percent,
                        indeterminate: false));
                var imported = await _importer.ImportAsync(source, info, progress)
                    .ConfigureAwait(false);
                RecordSuccess(pending.BatchId, imported.Name);
            }
            catch (FileOperationException exception)
            {
                RecordFailure(pending.BatchId, exception.Message);
            }
            catch (System.OperationCanceledException)
            {
                RecordFailure(pending.BatchId, "保存已取消。");
            }
            catch (Exception)
            {
                RecordFailure(pending.BatchId, "来源应用的文件无法读取，或保存过程中断。");
            }
        }

        private IncomingFileInfo ReadFileInfo(Android.Net.Uri uri)
        {
            string? name = null;
            long? length = null;
            var resolver = ContentResolver;
            if (resolver is null)
            {
                return new IncomingFileInfo(name, null, length);
            }

            try
            {
                using var cursor = resolver.Query(
                    uri,
                    [IOpenableColumns.DisplayName, IOpenableColumns.Size],
                    null,
                    null,
                    null);
                if (cursor is not null && cursor.MoveToFirst())
                {
                    var nameColumn = cursor.GetColumnIndex(IOpenableColumns.DisplayName);
                    if (nameColumn >= 0 && !cursor.IsNull(nameColumn))
                    {
                        name = cursor.GetString(nameColumn);
                    }

                    var sizeColumn = cursor.GetColumnIndex(IOpenableColumns.Size);
                    if (sizeColumn >= 0 && !cursor.IsNull(sizeColumn))
                    {
                        var reportedSize = cursor.GetLong(sizeColumn);
                        if (reportedSize >= 0)
                        {
                            length = reportedSize;
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Display metadata is optional; the stream is still importable.
            }

            string? mediaType = null;
            try
            {
                mediaType = resolver.GetType(uri);
            }
            catch (Exception)
            {
            }

            return new IncomingFileInfo(name, mediaType, length);
        }

        private void RecordSuccess(string batchId, string savedName)
        {
            _savedCount++;
            CompleteBatchItem(batchId, success: true, failure: null);
        }

        private void RecordFailure(string batchId, string message)
        {
            _failedCount++;
            _firstFailure ??= message;
            CompleteBatchItem(batchId, success: false, failure: message);
        }

        private void CompleteBatchItem(
            string batchId,
            bool success,
            string? failure)
        {
            BatchState? batch;
            lock (_queueLock)
            {
                if (!_batches.TryGetValue(batchId, out batch))
                {
                    return;
                }

                batch.Completed++;
                if (success)
                {
                    batch.Saved++;
                }
                else
                {
                    batch.Failed++;
                    batch.FirstFailure ??= failure;
                }
            }

            if (batch.Completed != batch.Total)
            {
                return;
            }

            var message = BuildBatchMessage(batch);
            IncomingImportTracker.Current?.Publish(message, openInbox: true);
        }

        private static string BuildBatchMessage(BatchState batch)
        {
            if (batch.Failed == 0)
            {
                return batch.Saved == 1
                    ? "已将文件保存到“收件箱”。"
                    : $"已将 {batch.Saved} 个文件保存到“收件箱”。";
            }

            if (batch.Saved == 0)
            {
                return batch.FirstFailure is null
                    ? "文件未能保存。"
                    : $"文件未能保存：{batch.FirstFailure}";
            }

            return $"已保存 {batch.Saved} 个文件，另有 {batch.Failed} 个未能保存。";
        }

        private void StartForegroundImport(int count)
        {
            var notification = CreateBuilder(
                    count == 1 ? "正在保存到收件箱…" : $"正在保存 {count} 个文件…",
                    ongoing: true)
                .SetProgress(0, 0, true)
                .Build();

            if (Build.VERSION.SdkInt >= BuildVersionCodes.Q)
            {
                StartForeground(
                    ProgressNotificationId,
                    notification,
                    ForegroundService.TypeDataSync);
            }
            else
            {
                StartForeground(ProgressNotificationId, notification);
            }
        }

        private void UpdateProgressNotification(
            string title,
            int? percent,
            bool indeterminate)
        {
            if (_notificationManager is null)
            {
                return;
            }

            var builder = CreateBuilder(title, ongoing: true)
                .SetProgress(100, percent ?? 0, indeterminate);
            _notificationManager.Notify(ProgressNotificationId, builder.Build());
        }

        private void ShowResultNotification()
        {
            if (_notificationManager is null)
            {
                return;
            }

            string title;
            string message;
            if (_failedCount == 0)
            {
                title = "已保存到收件箱";
                message = _savedCount == 1
                    ? "文件已安全保存，点击打开收件箱。"
                    : $"{_savedCount} 个文件已安全保存，点击打开收件箱。";
            }
            else if (_savedCount == 0)
            {
                title = "文件未能保存";
                message = _firstFailure ?? "请返回来源应用重试。";
            }
            else
            {
                title = "部分文件已保存";
                message = $"已保存 {_savedCount} 个文件，{_failedCount} 个未能保存。点击查看收件箱。";
            }

            var notification = CreateBuilder(title, ongoing: false)
                .SetContentText(message)
                .SetStyle(new Notification.BigTextStyle().BigText(message))
                .SetAutoCancel(true)
                .Build();
            _notificationManager.Notify(ResultNotificationId, notification);
        }

        private void StopForegroundService()
        {
            if (Build.VERSION.SdkInt >= BuildVersionCodes.N)
            {
                StopForeground(StopForegroundFlags.Remove);
            }
            else
            {
                StopForeground(true);
            }

            StopSelf();
        }

        private Notification.Builder CreateBuilder(string title, bool ongoing)
        {
            var openInbox = new Intent(this, typeof(MainActivity));
            openInbox.PutExtra(ExtraOpenInbox, true);
            openInbox.AddFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
            var pendingIntent = PendingIntent.GetActivity(
                this,
                2102,
                openInbox,
                PendingIntentFlags.UpdateCurrent |
                PendingIntentFlags.Immutable);

            var builder = Build.VERSION.SdkInt >= BuildVersionCodes.O
                ? new Notification.Builder(this, NotificationChannelId)
                : new Notification.Builder(this);

            return builder
                .SetSmallIcon(Resource.Mipmap.appicon)
                .SetContentTitle(title)
                .SetContentIntent(pendingIntent)
                .SetOngoing(ongoing)
                .SetOnlyAlertOnce(ongoing)
                .SetCategory(Notification.CategoryProgress)
                .SetVisibility(NotificationVisibility.Public);
        }

        private void CreateNotificationChannel()
        {
            if (Build.VERSION.SdkInt < BuildVersionCodes.O ||
                _notificationManager is null)
            {
                return;
            }

            var channel = new NotificationChannel(
                NotificationChannelId,
                "文件保存",
                NotificationImportance.Low)
            {
                Description = "显示从其他应用保存文件的进度和结果"
            };
            _notificationManager.CreateNotificationChannel(channel);
        }

        private sealed record PendingImport(string BatchId, string Uri);

        private sealed class BatchState
        {
            public int Total { get; set; }
            public int Completed { get; set; }
            public int Saved { get; set; }
            public int Failed { get; set; }
            public string? FirstFailure { get; set; }
        }

        private sealed class InlineProgress(Action<int> report) : IProgress<double>
        {
            public void Report(double value) =>
                report((int)Math.Clamp(value, 0, 100));
        }
    }
}

#pragma warning restore CA1416, CA1422
