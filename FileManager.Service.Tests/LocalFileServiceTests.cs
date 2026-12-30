using System.Text;
using FileManager.Service;
using Xunit;

namespace FileManager.Service.Tests;

public sealed class LocalFileServiceTests : IDisposable
{
    private readonly string _root;
    private readonly LocalFileService _service;

    public LocalFileServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "FileManagerTests", Guid.NewGuid().ToString("N"));
        _service = new LocalFileService(_root);
    }

    [Fact]
    public async Task GetEntriesAsync_SortsDirectoriesFirstThenNamesIgnoringCase()
    {
        Directory.CreateDirectory(Path.Combine(_root, "zeta"));
        Directory.CreateDirectory(Path.Combine(_root, "Alpha"));
        await File.WriteAllTextAsync(Path.Combine(_root, "beta.txt"), "beta");
        await File.WriteAllTextAsync(Path.Combine(_root, "Alpha.txt"), "alpha");

        var entries = await _service.GetEntriesAsync();

        Assert.Collection(
            entries,
            entry => Assert.Equal(("Alpha", FileEntryKind.Directory), (entry.Name, entry.Kind)),
            entry => Assert.Equal(("zeta", FileEntryKind.Directory), (entry.Name, entry.Kind)),
            entry => Assert.Equal(("Alpha.txt", FileEntryKind.File), (entry.Name, entry.Kind)),
            entry => Assert.Equal(("beta.txt", FileEntryKind.File), (entry.Name, entry.Kind)));
    }

    [Fact]
    public async Task GetEntriesAsync_ReturnsItemsInRequestedDirectoryWithRelativePaths()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "documents")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "notes.txt"), "hello");

        var entries = await _service.GetEntriesAsync("documents");

        var entry = Assert.Single(entries);
        Assert.Equal("documents/notes.txt", entry.RelativePath);
        Assert.Equal("notes.txt", entry.Name);
        Assert.Equal(5, entry.Size);
        Assert.True(entry.ModifiedAt > DateTimeOffset.MinValue);
    }

    [Fact]
    public async Task GetPreviewAsync_ReadsUtf8Text()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "readme.md"), "你好, file manager", Encoding.UTF8);

        var preview = await _service.GetPreviewAsync("readme.md");

        Assert.Equal(FilePreviewKind.Text, preview.Kind);
        Assert.Equal("你好, file manager", preview.Text);
        Assert.False(preview.IsTruncated);
    }

    [Fact]
    public async Task GetPreviewAsync_TruncatesLargeText()
    {
        await File.WriteAllBytesAsync(
            Path.Combine(_root, "large.txt"),
            Enumerable.Repeat((byte)'a', LocalFileService.MaxTextPreviewBytes + 100).ToArray());

        var preview = await _service.GetPreviewAsync("large.txt");

        Assert.Equal(FilePreviewKind.Text, preview.Kind);
        Assert.True(preview.IsTruncated);
        Assert.Equal(LocalFileService.MaxTextPreviewBytes, preview.Text!.Length);
    }

    [Fact]
    public async Task GetPreviewAsync_ReturnsImageBytes()
    {
        byte[] content = [1, 2, 3, 4];
        await File.WriteAllBytesAsync(Path.Combine(_root, "photo.webp"), content);

        var preview = await _service.GetPreviewAsync("photo.webp");

        Assert.Equal(FilePreviewKind.Image, preview.Kind);
        Assert.Equal(content, preview.ImageBytes);
        Assert.False(preview.IsTruncated);
    }

    [Fact]
    public async Task GetPreviewAsync_ReportsUnsupportedAndOversizedImages()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "archive.bin"), "not previewable");
        await File.WriteAllBytesAsync(
            Path.Combine(_root, "huge.png"),
            new byte[LocalFileService.MaxImagePreviewBytes + 1]);

        var unsupported = await _service.GetPreviewAsync("archive.bin");
        var oversized = await _service.GetPreviewAsync("huge.png");

        Assert.Equal(FilePreviewKind.Unsupported, unsupported.Kind);
        Assert.Equal(FilePreviewKind.Unsupported, oversized.Kind);
        Assert.NotNull(unsupported.Message);
        Assert.NotNull(oversized.Message);
    }

    [Fact]
    public async Task MoveAsync_MovesFileWithoutChangingItsContents()
    {
        var sourceDirectory = Directory.CreateDirectory(Path.Combine(_root, "inbox")).FullName;
        var destinationDirectory = Directory.CreateDirectory(Path.Combine(_root, "archive")).FullName;
        var source = Path.Combine(sourceDirectory, "report.txt");
        await File.WriteAllTextAsync(source, "important");

        await _service.MoveAsync("inbox/report.txt", "archive");

        Assert.False(File.Exists(source));
        Assert.Equal("important", await File.ReadAllTextAsync(Path.Combine(destinationDirectory, "report.txt")));
    }

    [Fact]
    public async Task MoveAsync_RefusesConflictAndKeepsSource()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox"));
        Directory.CreateDirectory(Path.Combine(_root, "archive"));
        var source = Path.Combine(_root, "inbox", "report.txt");
        var destination = Path.Combine(_root, "archive", "report.txt");
        await File.WriteAllTextAsync(source, "new");
        await File.WriteAllTextAsync(destination, "existing");

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("inbox/report.txt", "archive"));

        Assert.Equal(FileOperationErrorKind.NameConflict, exception.ErrorKind);
        Assert.Equal("new", await File.ReadAllTextAsync(source));
        Assert.Equal("existing", await File.ReadAllTextAsync(destination));
    }

    [Fact]
    public async Task MoveAsync_RejectsCurrentDirectory()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox"));
        var source = Path.Combine(_root, "inbox", "report.txt");
        await File.WriteAllTextAsync(source, "important");

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("inbox/report.txt", "inbox"));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, exception.ErrorKind);
        Assert.True(File.Exists(source));
    }

    [Fact]
    public async Task MoveAsync_RejectsMissingSource()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox"));
        var source = Path.Combine(_root, "inbox", "missing.txt");

        var missingSource = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("inbox/missing.txt", "inbox"));

        Assert.Equal(FileOperationErrorKind.NotFound, missingSource.ErrorKind);
        Assert.False(File.Exists(source));
    }

    [Fact]
    public async Task MoveAsync_RejectsFolderAndMissingDestination()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder"));
        await File.WriteAllTextAsync(Path.Combine(_root, "report.txt"), "important");

        var folderSource = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("folder", "folder"));
        var missingDestination = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("report.txt", "missing"));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, folderSource.ErrorKind);
        Assert.Equal(FileOperationErrorKind.NotFound, missingDestination.ErrorKind);
        Assert.True(File.Exists(Path.Combine(_root, "report.txt")));
    }

    [Fact]
    public async Task DeleteAsync_DeletesFileAndReportsRepeatAsNotFound()
    {
        var path = Path.Combine(_root, "obsolete.txt");
        await File.WriteAllTextAsync(path, "remove me");

        await _service.DeleteAsync("obsolete.txt");
        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.DeleteAsync("obsolete.txt"));

        Assert.False(File.Exists(path));
        Assert.Equal(FileOperationErrorKind.NotFound, exception.ErrorKind);
    }

    [Fact]
    public async Task Operations_RejectTraversalAndAbsolutePaths()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_root)!);
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(_root)!, "outside.txt"), "secret");

        var traversal = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetPreviewAsync("../outside.txt"));
        var absolute = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetPreviewAsync(Path.Combine(_root, "readme.txt")));

        Assert.Equal(FileOperationErrorKind.InvalidPath, traversal.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidPath, absolute.ErrorKind);
    }

    [Fact]
    public async Task Operations_RejectFoldersWhenFileIsRequired()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder"));

        var preview = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetPreviewAsync("folder"));
        var delete = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.DeleteAsync("folder"));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, preview.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidOperation, delete.ErrorKind);
        Assert.True(Directory.Exists(Path.Combine(_root, "folder")));
    }

    [Fact]
    public async Task Operations_HonorCancellationBeforeStarting()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _service.GetEntriesAsync(cancellationToken: cancellation.Token));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
