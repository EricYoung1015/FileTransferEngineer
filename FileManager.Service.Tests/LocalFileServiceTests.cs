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
    public async Task GetFilePathAsync_ReturnsValidatedFileInsideRoot()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "documents")).FullName;
        var path = Path.Combine(folder, "report.pdf");
        await File.WriteAllTextAsync(path, "content");

        var resolvedPath = await _service.GetFilePathAsync("documents/report.pdf");

        Assert.Equal(Path.GetFullPath(path), resolvedPath);
    }

    [Fact]
    public async Task GetFilePathAsync_RejectsFoldersMissingFilesAndTraversal()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder"));

        var folder = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetFilePathAsync("folder"));
        var missing = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetFilePathAsync("missing.pdf"));
        var traversal = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetFilePathAsync("../outside.pdf"));
        var absolute = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetFilePathAsync(Path.Combine(_root, "report.pdf")));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, folder.ErrorKind);
        Assert.Equal(FileOperationErrorKind.NotFound, missing.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidPath, traversal.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidPath, absolute.ErrorKind);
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
    public async Task DeleteAsync_RefusesPinnedInboxAndKeepsItsFiles()
    {
        var inbox = Directory.CreateDirectory(
            Path.Combine(_root, IncomingFileImportService.InboxDirectoryName)).FullName;
        var saved = Path.Combine(inbox, "received.txt");
        await File.WriteAllTextAsync(saved, "keep me");

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.DeleteAsync(IncomingFileImportService.InboxDirectoryName));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, exception.ErrorKind);
        Assert.True(Directory.Exists(inbox));
        Assert.Equal("keep me", await File.ReadAllTextAsync(saved));
    }

    [Fact]
    public async Task MoveAsync_RefusesPinnedInbox()
    {
        Directory.CreateDirectory(Path.Combine(_root, IncomingFileImportService.InboxDirectoryName));
        Directory.CreateDirectory(Path.Combine(_root, "archive"));

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync(
                IncomingFileImportService.InboxDirectoryName,
                "archive"));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, exception.ErrorKind);
        Assert.True(Directory.Exists(
            Path.Combine(_root, IncomingFileImportService.InboxDirectoryName)));
    }

    [Fact]
    public async Task MoveAsync_MovesDirectoryTree()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox", "nested", "empty"));
        await File.WriteAllTextAsync(
            Path.Combine(_root, "inbox", "nested", "report.txt"),
            "important");
        Directory.CreateDirectory(Path.Combine(_root, "archive"));

        await _service.MoveAsync("inbox/nested", "archive");

        Assert.False(Directory.Exists(Path.Combine(_root, "inbox", "nested")));
        Assert.Equal(
            "important",
            await File.ReadAllTextAsync(
                Path.Combine(_root, "archive", "nested", "report.txt")));
        Assert.True(Directory.Exists(Path.Combine(_root, "archive", "nested", "empty")));
    }

    [Fact]
    public async Task MoveAsync_RejectsMissingDestinationAndDirectoryDescendant()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder", "child"));
        await File.WriteAllTextAsync(Path.Combine(_root, "report.txt"), "important");

        var missingDestination = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("report.txt", "missing"));
        var descendant = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveAsync("folder", "folder/child"));

        Assert.Equal(FileOperationErrorKind.NotFound, missingDestination.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidOperation, descendant.ErrorKind);
        Assert.True(File.Exists(Path.Combine(_root, "report.txt")));
        Assert.True(Directory.Exists(Path.Combine(_root, "folder", "child")));
    }

    [Fact]
    public async Task CopyAsync_CopiesFilesWithoutRemovingSource()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox"));
        Directory.CreateDirectory(Path.Combine(_root, "archive"));
        var source = Path.Combine(_root, "inbox", "report.txt");
        await File.WriteAllTextAsync(source, "important");

        await _service.CopyAsync("inbox/report.txt", "archive");

        Assert.Equal("important", await File.ReadAllTextAsync(source));
        Assert.Equal(
            "important",
            await File.ReadAllTextAsync(Path.Combine(_root, "archive", "report.txt")));
    }

    [Fact]
    public async Task CopyAsync_CopiesDirectoryTreeIncludingEmptyDirectories()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox", "folder", "empty"));
        await File.WriteAllTextAsync(
            Path.Combine(_root, "inbox", "folder", "notes.txt"),
            "notes");
        Directory.CreateDirectory(Path.Combine(_root, "archive"));

        await _service.CopyAsync("inbox/folder", "archive");

        Assert.True(Directory.Exists(Path.Combine(_root, "inbox", "folder")));
        Assert.Equal(
            "notes",
            await File.ReadAllTextAsync(
                Path.Combine(_root, "archive", "folder", "notes.txt")));
        Assert.True(Directory.Exists(Path.Combine(_root, "archive", "folder", "empty")));
    }

    [Fact]
    public async Task CopyAsync_RefusesConflictAndDescendantWithoutLeavingStagingItems()
    {
        Directory.CreateDirectory(Path.Combine(_root, "inbox", "folder", "child"));
        Directory.CreateDirectory(Path.Combine(_root, "archive", "folder"));
        await File.WriteAllTextAsync(
            Path.Combine(_root, "inbox", "folder", "notes.txt"),
            "new");
        await File.WriteAllTextAsync(
            Path.Combine(_root, "archive", "folder.txt"),
            "existing");

        var conflict = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.CopyAsync("inbox/folder", "archive"));
        var descendant = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.CopyAsync("inbox/folder", "inbox/folder/child"));

        Assert.Equal(FileOperationErrorKind.NameConflict, conflict.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidOperation, descendant.ErrorKind);
        Assert.Equal("existing", await File.ReadAllTextAsync(Path.Combine(_root, "archive", "folder.txt")));
        Assert.Equal(
            ["folder", "folder.txt"],
            Directory.EnumerateFileSystemEntries(Path.Combine(_root, "archive"))
                .Select(path => Path.GetFileName(path)!)
                .Order()
                .ToArray());
        Assert.Empty(Directory.EnumerateFileSystemEntries(
            Path.Combine(_root, "inbox", "folder", "child")));
    }

    [Fact]
    public async Task CreateDirectoryAsync_RejectsDuplicateAndInvalidNames()
    {
        Directory.CreateDirectory(Path.Combine(_root, "parent"));

        await _service.CreateDirectoryAsync("parent", " 新建文件夹 ");

        Assert.True(Directory.Exists(Path.Combine(_root, "parent", "新建文件夹")));

        var duplicate = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.CreateDirectoryAsync("parent", "新建文件夹"));
        var separator = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.CreateDirectoryAsync("parent", "../outside"));
        var dot = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.CreateDirectoryAsync("parent", ".."));

        Assert.Equal(FileOperationErrorKind.NameConflict, duplicate.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidOperation, separator.ErrorKind);
        Assert.Equal(FileOperationErrorKind.InvalidOperation, dot.ErrorKind);
    }

    [Fact]
    public async Task DeleteAsync_DeletesDirectoryTree()
    {
        var directory = Path.Combine(_root, "folder");
        Directory.CreateDirectory(Path.Combine(directory, "nested"));
        await File.WriteAllTextAsync(Path.Combine(directory, "nested", "file.txt"), "data");

        await _service.DeleteAsync("folder");

        Assert.False(Directory.Exists(directory));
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
    public async Task GetPreviewAsync_RejectsFolders()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder"));

        var preview = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.GetPreviewAsync("folder"));

        Assert.Equal(FileOperationErrorKind.InvalidOperation, preview.ErrorKind);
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
