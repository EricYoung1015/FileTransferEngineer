using System.IO.Compression;
using System.Text;
using FileManager.Service;
using Xunit;

namespace FileManager.Service.Tests;

public sealed class PreviewFeatureTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "FileTransferEngineer.PreviewTests",
        Guid.NewGuid().ToString("N"));

    public PreviewFeatureTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void Inspect_UsesFileContentBeforeTheExtension()
    {
        var pdf = Write("not-really-an-extension.bin", Encoding.ASCII.GetBytes("%PDF-1.7\n"));
        var png = Write(
            "notes.txt",
            [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 0]);
        var misleadingText = Write("fake.pdf", Encoding.UTF8.GetBytes("ordinary text"));

        Assert.Equal(PreviewCategory.Pdf, PreviewFileInspector.Inspect(pdf).Category);
        Assert.Equal("application/pdf", PreviewFileInspector.Inspect(pdf).MimeType);
        Assert.Equal(PreviewCategory.Image, PreviewFileInspector.Inspect(png).Category);
        Assert.Equal("image/png", PreviewFileInspector.Inspect(png).MimeType);
        Assert.NotEqual(PreviewCategory.Pdf, PreviewFileInspector.Inspect(misleadingText).Category);
    }

    [Theory]
    [InlineData("word/document.xml", PreviewCategory.Word)]
    [InlineData("xl/workbook.xml", PreviewCategory.Spreadsheet)]
    [InlineData("ppt/presentation.xml", PreviewCategory.Presentation)]
    public void Inspect_RecognizesOpenXmlPackagesByTheirDirectoryStructure(
        string partName,
        PreviewCategory expected)
    {
        var path = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "[Content_Types].xml", "<Types />");
            WriteZipEntry(archive, partName, "<document />");
        }

        var result = PreviewFileInspector.Inspect(path);

        Assert.Equal(expected, result.Category);
        Assert.Equal(PreviewAvailability.BuiltIn, result.Availability);
    }

    [Fact]
    public void Inspect_RecognizesAnApkFromItsPackageEntries()
    {
        var path = Path.Combine(_directory, "renamed.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "AndroidManifest.xml", "binary");
            WriteZipEntry(archive, "classes.dex", "binary");
        }

        var result = PreviewFileInspector.Inspect(path);

        Assert.Equal(PreviewCategory.Package, result.Category);
        Assert.Equal(PreviewAvailability.ExternalOnly, result.Availability);
        Assert.Equal("application/vnd.android.package-archive", result.MimeType);
    }

    [Fact]
    public void Inspect_DoesNotTreatAnExecutableRenamedAsTextAsText()
    {
        var path = Write(
            "renamed.txt",
            [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00]);

        var result = PreviewFileInspector.Inspect(path);

        Assert.Equal(PreviewAvailability.ExternalOnly, result.Availability);
        Assert.Equal(PreviewCategory.Other, result.Category);
        Assert.Equal("application/octet-stream", result.MimeType);
    }

    [Fact]
    public void Inspect_RecognizesUtf16TextDespiteNullBytes()
    {
        var path = Write(
            "notes.txt",
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("文本内容")]);

        var result = PreviewFileInspector.Inspect(path);

        Assert.Equal(PreviewCategory.Text, result.Category);
        Assert.Equal(PreviewAvailability.BuiltIn, result.Availability);
    }

    [Fact]
    public async Task ReadText_HandlesUtf8BomGb18030AndTheReadLimit()
    {
        _ = new PreviewContentService();
        var service = new PreviewContentService();
        var utf8 = Write(
            "utf8.txt",
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes("第一行\r\n第二行")]);
        var gb = Write(
            "gb.txt",
            Encoding.GetEncoding("GB18030").GetBytes("中文内容"));
        var large = Write(
            "large.log",
            Enumerable.Repeat((byte)'x', PreviewContentService.MaxTextBytes + 100).ToArray());

        var utf8Result = await service.ReadTextAsync(utf8);
        var gbResult = await service.ReadTextAsync(gb);
        var largeResult = await service.ReadTextAsync(large);

        Assert.Equal("第一行\r\n第二行", utf8Result.Content);
        Assert.Equal("utf-8", utf8Result.EncodingName);
        Assert.Equal("中文内容", gbResult.Content);
        Assert.Equal("gb18030", gbResult.EncodingName);
        Assert.True(largeResult.IsTruncated);
        Assert.Equal(PreviewContentService.MaxTextBytes, largeResult.Content.Length);
    }

    [Fact]
    public async Task ReadCsv_PreservesQuotedCommasQuotesAndNewlines()
    {
        var service = new PreviewContentService();
        var path = Write(
            "table.csv",
            Encoding.UTF8.GetBytes("name,note\r\n\"Zhang, San\",\"said \"\"hello\"\"\nnext\"\r\nLi,ok\r\n"));

        var result = await service.ReadCsvAsync(path);

        Assert.Equal(3, result.Rows.Count);
        Assert.Equal(2, result.ColumnCount);
        Assert.Equal("Zhang, San", result.Rows[1][0]);
        Assert.Equal("said \"hello\"\nnext", result.Rows[1][1]);
        Assert.Equal("Li", result.Rows[2][0]);
        Assert.False(result.IsTruncated);
    }

    [Fact]
    public void CsvHtmlAlwaysEncodesCellValues()
    {
        var html = PreviewHtmlFactory.BuildCsv(new CsvPreview(
            [["<script>alert('x')</script>", "A & B"]],
            2,
            false,
            string.Empty));

        Assert.DoesNotContain("<script>alert", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("A &amp; B", html);
        Assert.Contains("Content-Security-Policy", html);
    }

    [Fact]
    public async Task ArchiveListingAndExtractionNeverUseAnEntryNameAsTheDestination()
    {
        var archivePath = Path.Combine(_directory, "sample.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "folder/", string.Empty);
            WriteZipEntry(archive, "../../outside.txt", "do not escape");
            WriteZipEntry(archive, "folder/report.txt", "报告内容");
        }

        var service = new PreviewContentService();
        var listing = await service.ReadArchiveAsync(archivePath);
        var report = listing.Entries.Single(entry => entry.Name == "report.txt");
        var destination = Path.Combine(_directory, "controlled", "safe.txt");
        await service.ExtractArchiveEntryAsync(archivePath, report.Index, destination);

        Assert.Equal(2, listing.Entries.Count);
        Assert.Contains(listing.Entries, entry => entry.FullPath == "../../outside.txt");
        Assert.Equal("报告内容", await File.ReadAllTextAsync(destination));
        Assert.False(File.Exists(Path.Combine(_directory, "outside.txt")));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string Write(string name, byte[] bytes)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static void WriteZipEntry(
        ZipArchive archive,
        string name,
        string content)
    {
        var entry = archive.CreateEntry(name);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
