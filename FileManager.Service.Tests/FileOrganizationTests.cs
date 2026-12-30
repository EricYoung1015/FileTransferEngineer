using System.IO.Compression;
using FileManager.Service;
using SharpCompress.Common;
using SharpCompress.Writers;
using SharpCompress.Writers.SevenZip;
using Xunit;

namespace FileManager.Service.Tests;

public sealed class FileOrganizationTests : IDisposable
{
    private readonly string _testDirectory;
    private readonly string _root;
    private readonly LocalFileService _service;

    public FileOrganizationTests()
    {
        _testDirectory = Path.Combine(Path.GetTempPath(), "FileManagerTests", Guid.NewGuid().ToString("N"));
        _root = Path.Combine(_testDirectory, "root");
        _service = new LocalFileService(_root);
    }

    [Fact]
    public async Task CompressAsync_CreatesZipForSelectedSiblingsAndAvoidsNameConflict()
    {
        Directory.CreateDirectory(Path.Combine(_root, "photos", "empty"));
        await File.WriteAllTextAsync(Path.Combine(_root, "photos", "note.txt"), "hello");
        await File.WriteAllTextAsync(Path.Combine(_root, "readme.md"), "read me");
        Directory.CreateDirectory(Path.Combine(_root, "压缩文件.zip"));

        var result = await _service.CompressAsync(["photos", "readme.md"]);

        Assert.Equal("压缩文件 (2).zip", result.Name);
        using var archive = ZipFile.OpenRead(Path.Combine(_root, result.Name));
        Assert.Contains(archive.Entries, entry => entry.FullName == "photos/empty/");
        Assert.Contains(archive.Entries, entry => entry.FullName == "photos/note.txt");
        Assert.Contains(archive.Entries, entry => entry.FullName == "readme.md");
        Assert.Equal(4, archive.Entries.Count);
    }

    [Fact]
    public async Task ExtractAsync_ExtractsToNewDirectoryAndAvoidsExistingFolder()
    {
        var source = Path.Combine(_root, "source");
        Directory.CreateDirectory(Path.Combine(source, "nested"));
        await File.WriteAllTextAsync(Path.Combine(source, "nested", "a.txt"), "content");
        await _service.CompressAsync(["source"]);
        Directory.CreateDirectory(Path.Combine(_root, "source"));

        var result = await _service.ExtractAsync("source.zip");

        Assert.Equal("source (2)", result.Name);
        Assert.Equal(
            "content",
            await File.ReadAllTextAsync(
                Path.Combine(_root, "source (2)", "source", "nested", "a.txt")));
    }

    [Fact]
    public async Task ExtractAsync_ReadsSevenZipArchives()
    {
        var archivePath = Path.Combine(_root, "sample.7z");
        using (var writer = WriterFactory.OpenWriter(
                   archivePath,
                   ArchiveType.SevenZip,
                   new SevenZipWriterOptions(CompressionType.LZMA)))
        {
            using var content = new MemoryStream("seven zip content"u8.ToArray());
            writer.Write("nested/data.txt", content);
        }

        var result = await _service.ExtractAsync("sample.7z");

        Assert.Equal("sample", result.Name);
        Assert.Equal(
            "seven zip content",
            await File.ReadAllTextAsync(
                Path.Combine(_root, "sample", "nested", "data.txt")));
    }

    [Fact]
    public async Task ExtractAsync_RejectsTraversalAndLeavesNoDestinationOrStagingDirectory()
    {
        var archivePath = Path.Combine(_root, "unsafe.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("../outside.txt");
            await using var writer = new StreamWriter(entry.Open());
            await writer.WriteAsync("unsafe");
        }

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.ExtractAsync("unsafe.zip"));

        Assert.Equal(FileOperationErrorKind.ArchiveCorrupt, exception.ErrorKind);
        Assert.False(Directory.Exists(Path.Combine(_root, "unsafe")));
        Assert.DoesNotContain(
            Directory.EnumerateFileSystemEntries(_root),
            path => Path.GetFileName(path).Contains(".filemanager-extract"));
        Assert.False(File.Exists(Path.Combine(_testDirectory, "outside.txt")));
    }

    [Fact]
    public async Task RenameAsync_HandlesCaseOnlyNamesAndRejectsConflicts()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "report.txt"), "one");
        await File.WriteAllTextAsync(Path.Combine(_root, "other.txt"), "two");

        var renamed = await _service.RenameAsync("report.txt", "Report.txt");

        Assert.Equal("Report.txt", renamed.Name);
        var conflict = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.RenameAsync("Report.txt", "other.txt"));
        Assert.Equal(FileOperationErrorKind.NameConflict, conflict.ErrorKind);
        Assert.Equal("two", await File.ReadAllTextAsync(Path.Combine(_root, "other.txt")));
    }

    [Fact]
    public async Task RenameAsync_RejectsInvalidNames()
    {
        await File.WriteAllTextAsync(Path.Combine(_root, "report.txt"), "one");

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.RenameAsync("report.txt", "../escape.txt"));

        Assert.Equal(FileOperationErrorKind.InvalidName, exception.ErrorKind);
        Assert.True(File.Exists(Path.Combine(_root, "report.txt")));
    }

    [Fact]
    public async Task GetInfoAsync_RecursivelyCountsFolderContents()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder", "empty"));
        await File.WriteAllTextAsync(Path.Combine(_root, "folder", "a.txt"), "1234");
        await File.WriteAllTextAsync(Path.Combine(_root, "folder", "b.txt"), "12");

        var info = await _service.GetInfoAsync("folder");

        Assert.Equal(FileEntryKind.Directory, info.Kind);
        Assert.Equal(6, info.Size);
        Assert.Equal(2, info.FileCount);
        Assert.Equal(1, info.FolderCount);
        Assert.False(info.IsPartial);
    }

    [Fact]
    public async Task MoveManyAsync_MovesAllSelectedItemsAfterSuccessfulPreflight()
    {
        Directory.CreateDirectory(Path.Combine(_root, "destination"));
        await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(_root, "b.txt"), "b");

        await _service.MoveManyAsync(["a.txt", "b.txt"], "destination");

        Assert.False(File.Exists(Path.Combine(_root, "a.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "b.txt")));
        Assert.Equal("a", await File.ReadAllTextAsync(Path.Combine(_root, "destination", "a.txt")));
        Assert.Equal("b", await File.ReadAllTextAsync(Path.Combine(_root, "destination", "b.txt")));
    }

    [Fact]
    public async Task MoveManyAsync_NameConflictLeavesEverySourceInPlace()
    {
        Directory.CreateDirectory(Path.Combine(_root, "destination"));
        await File.WriteAllTextAsync(Path.Combine(_root, "a.txt"), "source a");
        await File.WriteAllTextAsync(Path.Combine(_root, "b.txt"), "source b");
        await File.WriteAllTextAsync(Path.Combine(_root, "destination", "b.txt"), "existing b");

        var exception = await Assert.ThrowsAsync<FileOperationException>(
            () => _service.MoveManyAsync(["a.txt", "b.txt"], "destination"));

        Assert.Equal(FileOperationErrorKind.NameConflict, exception.ErrorKind);
        Assert.Equal("source a", await File.ReadAllTextAsync(Path.Combine(_root, "a.txt")));
        Assert.Equal("source b", await File.ReadAllTextAsync(Path.Combine(_root, "b.txt")));
        Assert.Equal(
            "existing b",
            await File.ReadAllTextAsync(Path.Combine(_root, "destination", "b.txt")));
    }

    [Fact]
    public async Task CopyManyAsync_CopiesFilesAndFoldersAndDeleteManyRemovesThem()
    {
        Directory.CreateDirectory(Path.Combine(_root, "folder"));
        await File.WriteAllTextAsync(Path.Combine(_root, "folder", "inside.txt"), "inside");
        await File.WriteAllTextAsync(Path.Combine(_root, "note.txt"), "note");
        Directory.CreateDirectory(Path.Combine(_root, "destination"));

        await _service.CopyManyAsync(["folder", "note.txt"], "destination");
        Assert.Equal(
            "inside",
            await File.ReadAllTextAsync(
                Path.Combine(_root, "destination", "folder", "inside.txt")));
        Assert.Equal(
            "note",
            await File.ReadAllTextAsync(Path.Combine(_root, "destination", "note.txt")));

        await _service.DeleteManyAsync(["destination/folder", "destination/note.txt"]);

        Assert.False(Directory.Exists(Path.Combine(_root, "destination", "folder")));
        Assert.False(File.Exists(Path.Combine(_root, "destination", "note.txt")));
        Assert.True(File.Exists(Path.Combine(_root, "note.txt")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }
}
