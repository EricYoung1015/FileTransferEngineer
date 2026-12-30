using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using FileManager.Service;
using Xunit;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace FileManager.Service.Tests;

public sealed class OfficePreviewBuilderTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "FileTransferEngineer.OfficeTests",
        Guid.NewGuid().ToString("N"));

    public OfficePreviewBuilderTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task WordPreviewEncodesContentAndKeepsParagraphsAndTables()
    {
        var path = Path.Combine(_directory, "sample.docx");
        using (var document = WordprocessingDocument.Create(
                   path,
                   WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new W.Document(
                new W.Body(
                    new W.Paragraph(
                        new W.Run(
                            new W.RunProperties { Bold = new W.Bold() },
                            new W.Text("<script>alert('x')</script> 中文内容 & 说明"))),
                    new W.Table(
                        new W.TableRow(
                            new W.TableCell(
                                new W.Paragraph(new W.Run(new W.Text("表格单元格"))))))));
            main.Document.Save();
        }

        var fileTimeUtc = File.GetLastWriteTimeUtc(path);
        var builder = new OfficePreviewBuilder();
        var result = await builder.BuildAsync(path, PreviewCategory.Word);

        Assert.Contains("中文内容 &amp; 说明", result.Html);
        Assert.DoesNotContain("<script>alert", result.Html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;", result.Html);
        Assert.Contains("word-table", result.Html);
        Assert.Contains("表格单元格", result.Html);
        Assert.Contains("Content-Security-Policy", result.Html);
        Assert.NotEmpty(result.Notices);

        var cached = await builder.BuildAsync(path, PreviewCategory.Word);
        Assert.Same(result, cached);
        File.SetLastWriteTimeUtc(path, fileTimeUtc.AddMinutes(1));
        var refreshed = await builder.BuildAsync(path, PreviewCategory.Word);
        Assert.NotSame(result, refreshed);
    }

    [Fact]
    public async Task SpreadsheetPreviewShowsSheetNameMergedCellsAndCachedValues()
    {
        var path = Path.Combine(_directory, "sample.xlsx");
        using (var document = SpreadsheetDocument.Create(
                   path,
                   SpreadsheetDocumentType.Workbook))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var sharedStringsPart = workbookPart.AddNewPart<SharedStringTablePart>();
            sharedStringsPart.SharedStringTable = new SharedStringTable(
                new SharedStringItem(new Text("报表 <标题>")));
            sharedStringsPart.SharedStringTable.Save();
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            worksheetPart.Worksheet = new Worksheet(
                new SheetData(
                    new Row(
                        new Cell
                        {
                            CellReference = "A1",
                            DataType = CellValues.SharedString,
                            CellValue = new CellValue("0")
                        },
                        new Cell
                        {
                            CellReference = "B1",
                            CellValue = new CellValue("42")
                        }) { RowIndex = 1 },
                    new Row(
                        new Cell
                        {
                            CellReference = "A3",
                            CellValue = new CellValue("3")
                        },
                        new Cell
                        {
                            CellReference = "B3",
                            CellFormula = new CellFormula("A3*14"),
                            CellValue = new CellValue("42")
                        }) { RowIndex = 3 }),
                new MergeCells(new MergeCell { Reference = "A1:B1" }));
            var secondWorksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            secondWorksheetPart.Worksheet = new Worksheet(
                new SheetData(
                    new Row(
                        new Cell
                        {
                            CellReference = "A1",
                            DataType = CellValues.InlineString,
                            InlineString = new InlineString(
                                new Text("第二张工作表"))
                        }) { RowIndex = 1 }));
            secondWorksheetPart.Worksheet.Save();
            workbookPart.Workbook.AppendChild(new Sheets(
                new Sheet
                {
                    Id = workbookPart.GetIdOfPart(worksheetPart),
                    SheetId = 1,
                    Name = "销售数据"
                },
                new Sheet
                {
                    Id = workbookPart.GetIdOfPart(secondWorksheetPart),
                    SheetId = 2,
                    Name = "补充数据"
                }));
            workbookPart.Workbook.Save();
            worksheetPart.Worksheet.Save();
        }

        var builder = new OfficePreviewBuilder();
        var initial = await builder.BuildInitialAsync(
            path,
            PreviewCategory.Spreadsheet);
        Assert.True(initial.IsPartial);
        Assert.Equal(1, initial.RenderedSections);
        Assert.Contains("销售数据", initial.Html);
        Assert.DoesNotContain("第二张工作表", initial.Html);
        Assert.Contains("快速可读内容", string.Join(' ', initial.Notices));
        Assert.Contains("报表", initial.PlainText);

        var result = await builder.BuildAsync(
            path,
            PreviewCategory.Spreadsheet);

        Assert.Contains("销售数据", result.Html);
        Assert.Contains("第二张工作表", result.Html);
        Assert.Equal(2, result.RenderedSections);
        Assert.False(result.IsPartial);
        Assert.True(result.Html.Contains("报表", StringComparison.Ordinal), result.Html);
        Assert.True(
            result.Html.Contains("&lt;标题&gt;", StringComparison.Ordinal) ||
            result.Html.Contains("&lt;script&gt;", StringComparison.Ordinal),
            result.Html);
        Assert.Contains("colspan=\"2\"", result.Html);
        Assert.Contains(">42</td>", result.Html);
        Assert.Contains("最近一次计算结果", string.Join(' ', result.Notices));
    }

    [Fact]
    public async Task WordInitialPreviewReturnsItsFirstBlocksBeforeTheRest()
    {
        var path = Path.Combine(_directory, "long.docx");
        using (var document = WordprocessingDocument.Create(
                   path,
                   WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var paragraphs = Enumerable.Range(0, 30)
                .Select(index => new W.Paragraph(
                    new W.Run(new W.Text($"第 {index} 段"))))
                .Cast<OpenXmlElement>()
                .ToArray();
            main.Document = new W.Document(new W.Body(paragraphs));
            main.Document.Save();
        }

        var builder = new OfficePreviewBuilder();
        var initial = await builder.BuildInitialAsync(path, PreviewCategory.Word);
        var complete = await builder.BuildAsync(path, PreviewCategory.Word);

        Assert.True(initial.IsPartial);
        Assert.Equal(24, initial.RenderedSections);
        Assert.Contains("快速可读内容", string.Join(' ', initial.Notices));
        Assert.Contains("第 23 段", initial.PlainText);
        Assert.Contains("第 23 段", initial.Html);
        Assert.DoesNotContain("第 29 段", initial.Html);
        Assert.False(complete.IsPartial);
        Assert.Equal(30, complete.RenderedSections);
        Assert.Contains("第 29 段", complete.Html);
    }

    [Fact]
    public async Task PresentationPreviewDrawsTextShapesUsingRelativePositions()
    {
        var path = Path.Combine(_directory, "sample.pptx");
        using (var document = PresentationDocument.Create(
                   path,
                   PresentationDocumentType.Presentation))
        {
            var presentationPart = document.AddPresentationPart();
            presentationPart.Presentation = new P.Presentation(
                new P.SlideSize { Cx = 12_192_000, Cy = 6_858_000 });
            var slidePart = presentationPart.AddNewPart<SlidePart>();
            var shape = new P.Shape(
                new P.NonVisualShapeProperties(
                    new P.NonVisualDrawingProperties { Id = 2, Name = "Title" },
                    new P.NonVisualShapeDrawingProperties(),
                    new P.ApplicationNonVisualDrawingProperties()),
                new P.ShapeProperties(
                    new A.Transform2D(
                        new A.Offset { X = 609_600, Y = 304_800 },
                        new A.Extents { Cx = 6_000_000, Cy = 1_500_000 }),
                    new A.PresetGeometry(new A.AdjustValueList())
                    {
                        Preset = A.ShapeTypeValues.RoundRectangle
                    },
                    new A.SolidFill(
                        new A.RgbColorModelHex { Val = "234F8F" })),
                new P.TextBody(
                    new A.BodyProperties(),
                    new A.ListStyle(),
                    new A.Paragraph(
                        new A.Run(
                            new A.RunProperties(
                                new A.SolidFill(
                                    new A.RgbColorModelHex { Val = "FFFFFF" }))
                            {
                                Bold = true,
                                FontSize = 2800
                            },
                            new A.Text("季度汇报 & 计划")))));
            slidePart.Slide = new P.Slide(
                new P.CommonSlideData(
                    new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1, Name = "Root" },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(
                            new A.TransformGroup(
                                new A.Offset { X = 0, Y = 0 },
                                new A.Extents { Cx = 12_192_000, Cy = 6_858_000 },
                                new A.ChildOffset { X = 0, Y = 0 },
                                new A.ChildExtents { Cx = 12_192_000, Cy = 6_858_000 })),
                        shape)),
                new P.ColorMapOverride(new A.MasterColorMapping()));
            slidePart.Slide.Save();
            var secondSlidePart = presentationPart.AddNewPart<SlidePart>();
            secondSlidePart.Slide = new P.Slide(
                new P.CommonSlideData(
                    new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(
                            new P.NonVisualDrawingProperties { Id = 1, Name = "Root" },
                            new P.NonVisualGroupShapeDrawingProperties(),
                            new P.ApplicationNonVisualDrawingProperties()))),
                new P.ColorMapOverride(new A.MasterColorMapping()));
            secondSlidePart.Slide.Save();
            presentationPart.Presentation.SlideIdList = new P.SlideIdList(
                new P.SlideId
                {
                    Id = 256,
                    RelationshipId = presentationPart.GetIdOfPart(slidePart)
                },
                new P.SlideId
                {
                    Id = 257,
                    RelationshipId = presentationPart.GetIdOfPart(secondSlidePart)
                });
            presentationPart.Presentation.Save();
        }

        var builder = new OfficePreviewBuilder();
        var initial = await builder.BuildInitialAsync(
            path,
            PreviewCategory.Presentation);
        Assert.True(initial.IsPartial);
        Assert.Equal(1, initial.RenderedSections);
        Assert.Contains("快速可读内容", string.Join(' ', initial.Notices));
        Assert.Contains("季度汇报", initial.PlainText);
        Assert.Contains("季度汇报", initial.Html);

        var result = await builder.BuildAsync(
            path,
            PreviewCategory.Presentation);

        Assert.False(result.IsPartial);
        Assert.Equal(2, result.RenderedSections);
        Assert.Contains("季度汇报 &amp; 计划", result.Html);
        Assert.Contains("aspect-ratio:12192000/6858000", result.Html);
        Assert.Contains("background:#234f8f", result.Html);
        Assert.Contains("left:5%;", result.Html);
        Assert.DoesNotContain("http://", result.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", result.Html, StringComparison.OrdinalIgnoreCase);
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
}
