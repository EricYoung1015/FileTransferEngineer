using System.Text;
using FileManager.Service;
using Xunit;

namespace FileManager.Service.Tests;

public sealed class IncomingFileImportServiceTests : IDisposable
{
    private readonly string _workspace;
    private readonly string _root;
    private readonly string _temporary;
    private readonly IncomingFileImportService _service;

    public IncomingFileImportServiceTests()
    {
        _workspace = Path.Combine(
            Path.GetTempPath(),
            "IncomingFileTests",
            Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_workspace, "files");
        _temporary = Path.Combine(_workspace, "staging");
        _service = new IncomingFileImportService(_root, _temporary);
    }

    [Fact]
    public async Task ImportAsync_CopiesFileIntoInboxWithoutChangingSource()
    {
        await using var source = new MemoryStream("hello"u8.ToArray());

        var imported = await _service.ImportAsync(
            source,
            new IncomingFileInfo("微信文件.txt", "text/plain", 5));

        Assert.Equal("微信文件.txt", imported.Name);
        Assert.Equal("收件箱/微信文件.txt", imported.RelativePath);
        Assert.Equal(5, imported.Length);
        Assert.Equal("hello", await File.ReadAllTextAsync(Path.Combine(_root, imported.RelativePath)));
        Assert.Equal(5, source.Length);
        Assert.Empty(Directory.EnumerateFiles(_temporary));
    }

    [Theory]
    [InlineData("报告.pdf", 1, "报告 (1).pdf")]
    [InlineData("notes", 2, "notes (2)")]
    [InlineData(".settings", 1, ".settings (1)")]
    public async Task ImportAsync_DoesNotOverwriteAnExistingEntry(
        string originalName,
        int expectedSuffix,
        string expectedName)
    {
        var inbox = Directory.CreateDirectory(Path.Combine(_root, "收件箱")).FullName;
        if (expectedSuffix == 1)
        {
            if (originalName.StartsWith('.'))
            {
                await File.WriteAllTextAsync(Path.Combine(inbox, originalName), "old");
            }
            else
            {
                Directory.CreateDirectory(Path.Combine(inbox, originalName));
            }
        }
        else
        {
            await File.WriteAllTextAsync(Path.Combine(inbox, originalName), "old");
            await File.WriteAllTextAsync(
                Path.Combine(inbox, $"{originalName} (1)"),
                "old-1");
        }

        await using var source = new MemoryStream("new"u8.ToArray());
        var imported = await _service.ImportAsync(source, new IncomingFileInfo(originalName));

        Assert.Equal(expectedName, imported.Name);
        Assert.Equal("new", await File.ReadAllTextAsync(Path.Combine(_root, imported.RelativePath)));
    }

    [Fact]
    public async Task ImportAsync_RemovesUnsafePathAndControlCharacters()
    {
        await using var source = new MemoryStream("content"u8.ToArray());

        var imported = await _service.ImportAsync(
            source,
            new IncomingFileInfo("../../bad\r\nname?.txt"));

        Assert.Equal("badname.txt", imported.Name);
        Assert.StartsWith(
            Path.Combine(_root, "收件箱"),
            Path.GetFullPath(Path.Combine(_root, imported.RelativePath)));
    }

    [Fact]
    public async Task ImportAsync_GivesUnnamedFilesATypeBasedOrTimestampedName()
    {
        await using var pdf = new MemoryStream([1, 2, 3]);
        await using var unknown = new MemoryStream([1]);

        var typed = await _service.ImportAsync(
            pdf,
            new IncomingFileInfo(null, "application/pdf"));
        var timestamped = await _service.ImportAsync(
            unknown,
            new IncomingFileInfo(" "));

        Assert.StartsWith("接收文件-", typed.Name);
        Assert.EndsWith(".pdf", typed.Name);
        Assert.StartsWith("接收文件-", timestamped.Name);
    }

    [Fact]
    public async Task ImportAsync_LimitsLongNamesWithoutSplittingCharacters()
    {
        var name = new string('报', 100) + ".pdf";
        await using var source = new MemoryStream([1]);

        var imported = await _service.ImportAsync(source, new IncomingFileInfo(name));

        Assert.EndsWith(".pdf", imported.Name);
        Assert.True(Encoding.UTF8.GetByteCount(imported.Name) <= 220);
    }

    [Fact]
    public async Task ImportAsync_RemovesPartialFileAfterStreamFailure()
    {
        await using var source = new FailingStream();

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.ImportAsync(source, new IncomingFileInfo("large.bin")));

        Assert.Equal(FileOperationErrorKind.FileSystemError, exception.ErrorKind);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root, "收件箱")));
        Assert.Empty(Directory.EnumerateFiles(_temporary));
    }

    [Fact]
    public async Task ImportAsync_HonorsCancellationAndCleansStagingFile()
    {
        using var cancellation = new CancellationTokenSource();
        await using var source = new MemoryStream(new byte[1024 * 1024]);
        var progress = new InlineProgress(_ => cancellation.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.ImportAsync(
                source,
                new IncomingFileInfo("cancel.bin", null, 1024 * 1024),
                progress,
                cancellation.Token));

        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_root, "收件箱")));
        Assert.Empty(Directory.EnumerateFiles(_temporary));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_workspace, recursive: true);
        }
        catch
        {
        }
    }

    private sealed class InlineProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new IOException("source disconnected");

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default) =>
            ValueTask.FromException<int>(new IOException("source disconnected"));

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
