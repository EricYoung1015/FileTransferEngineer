using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;
using WP = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace FileManager.Service;

public sealed partial class OfficePreviewBuilder
{
    public const long MaxOfficeFileBytes = 100L * 1024 * 1024;
    private const int MaximumOfficeRows = 300;
    private const int MaximumOfficeColumns = 64;
    private const int MaximumDisplayedSheets = 20;
    private const int MaximumDisplayedSlides = 100;
    private const int MaximumInitialSpreadsheetRows = 80;
    private const int MaximumImageBytes = 10 * 1024 * 1024;
    private const long MaximumEmbeddedImageBytes = 32L * 1024 * 1024;
    private const long MaximumExpandedOfficeBytes = 256L * 1024 * 1024;
    private const int MaximumOfficePackageEntries = 50_000;
    private const int MaximumCachedPreviews = 3;
    private const long MaximumCachedCharacters = 8_000_000;
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _plainTextByFile = new(StringComparer.Ordinal);
    private long _cacheClock;
    private long _cachedCharacters;
    private static readonly HashSet<string> AllowedImageTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "image/png", "image/jpeg", "image/gif", "image/bmp", "image/webp"
        };

    public Task<OfficePreviewContent> BuildAsync(
        string path,
        PreviewCategory category,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(
            () => BuildPreview(path, category, maximumSections: null, cancellationToken),
            cancellationToken);
    }

    public Task<OfficePreviewContent> BuildInitialAsync(
        string path,
        PreviewCategory category,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var cached = GetCached(path, category);
            if (cached is not null)
            {
                return cached;
            }

            try
            {
                return BuildFastInitial(path, category, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Unusual packages fall back to the layout-aware first pass.
            }

            var maximumSections = category == PreviewCategory.Word ? 24 : 1;
            return BuildPreview(path, category, maximumSections, cancellationToken);
        }, cancellationToken);
    }

    private OfficePreviewContent BuildPreview(
        string path,
        PreviewCategory category,
        int? maximumSections,
        CancellationToken cancellationToken)
    {
        var cacheKey = CreateCacheKey(path, category);
        if (maximumSections is null && TryGetCached(cacheKey, out var cached))
        {
            return cached;
        }

        var fileInfo = new FileInfo(path);
        if (fileInfo.Length > MaxOfficeFileBytes)
        {
            throw new FileOperationException(
                FileOperationErrorKind.Unsupported,
                "Office 文件超过 100 MB，应用内仅支持较小的文件。请用其他程序打开。");
        }

        ValidateExpandedSize(path);
        var notices = new List<string>();
        cancellationToken.ThrowIfCancellationRequested();
        string body;
        bool isPartial;
        int renderedSections;
        switch (category)
        {
            case PreviewCategory.Word:
                body = BuildWord(
                    path,
                    notices,
                    maximumSections,
                    cancellationToken,
                    out isPartial,
                    out renderedSections);
                break;
            case PreviewCategory.Spreadsheet:
                body = BuildSpreadsheet(
                    path,
                    notices,
                    maximumSections,
                    maximumSections is null ? null : MaximumInitialSpreadsheetRows,
                    cancellationToken,
                    out isPartial,
                    out renderedSections);
                break;
            case PreviewCategory.Presentation:
                body = BuildPresentation(
                    path,
                    notices,
                    maximumSections,
                    cancellationToken,
                    out isPartial,
                    out renderedSections);
                break;
            default:
                throw new FileOperationException(
                    FileOperationErrorKind.Unsupported,
                    "这不是受支持的 Office 文件。");
        }

        var description = category switch
        {
            PreviewCategory.Word => "Word 文档",
            PreviewCategory.Spreadsheet => "Excel 表格",
            PreviewCategory.Presentation => "PowerPoint 演示文稿",
            _ => "文档"
        };
        var result = new OfficePreviewContent(
            BuildHtml(description, body),
            description,
            notices,
            isPartial,
            renderedSections,
            GetPlainText(cacheKey));
        if (!isPartial)
        {
            Cache(cacheKey, result);
        }

        return result;
    }

    private OfficePreviewContent? GetCached(string path, PreviewCategory category)
    {
        var key = CreateCacheKey(path, category);
        return TryGetCached(key, out var content) ? content : null;
    }

    private string? GetPlainText(string key)
    {
        lock (_cacheGate)
        {
            return _plainTextByFile.TryGetValue(key, out var text) ? text : null;
        }
    }

    private void StorePlainText(string key, string text)
    {
        lock (_cacheGate)
        {
            _plainTextByFile.Remove(key);
            _plainTextByFile[key] = text;
            while (_plainTextByFile.Count > MaximumCachedPreviews)
            {
                var oldestKey = _plainTextByFile.Keys.First();
                _plainTextByFile.Remove(oldestKey);
            }
        }
    }

    private bool TryGetCached(string key, out OfficePreviewContent content)
    {
        lock (_cacheGate)
        {
            if (_cache.TryGetValue(key, out var entry))
            {
                entry.LastUsed = ++_cacheClock;
                content = entry.Content;
                return true;
            }
        }

        content = null!;
        return false;
    }

    private void Cache(string key, OfficePreviewContent content)
    {
        if (content.Html.Length > MaximumCachedCharacters)
        {
            return;
        }

        lock (_cacheGate)
        {
            if (_cache.Remove(key, out var replaced))
            {
                _cachedCharacters -= replaced.Content.Html.Length;
            }

            _cache[key] = new CacheEntry(content, ++_cacheClock);
            _cachedCharacters += content.Html.Length;
            while (_cache.Count > MaximumCachedPreviews ||
                   _cachedCharacters > MaximumCachedCharacters)
            {
                var oldest = _cache.MinBy(pair => pair.Value.LastUsed);
                if (oldest.Key is null)
                {
                    break;
                }

                _cachedCharacters -= oldest.Value.Content.Html.Length;
                _cache.Remove(oldest.Key);
            }
        }
    }

    private static string CreateCacheKey(string path, PreviewCategory category)
    {
        var info = new FileInfo(path);
        return string.Join(
            '|',
            Path.GetFullPath(path),
            category,
            info.Length.ToString(CultureInfo.InvariantCulture),
            info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
    }

    private sealed class CacheEntry(OfficePreviewContent content, long lastUsed)
    {
        public OfficePreviewContent Content { get; } = content;
        public long LastUsed { get; set; } = lastUsed;
    }

    private static void ValidateExpandedSize(string path)
    {
        try
        {
            using var archive = ZipFile.OpenRead(path);
            long expandedBytes = 0;
            var entries = 0;
            foreach (var entry in archive.Entries)
            {
                entries++;
                expandedBytes = checked(expandedBytes + entry.Length);
                if (entries > MaximumOfficePackageEntries ||
                    expandedBytes > MaximumExpandedOfficeBytes)
                {
                    throw new FileOperationException(
                        FileOperationErrorKind.Unsupported,
                        "Office 文件展开后内容过大，为避免占满内存，请用其他程序打开。");
                }
            }
        }
        catch (InvalidDataException)
        {
            // Encrypted or legacy Office files are not ZIP packages. The format
            // reader below reports them as unreadable and the page offers an
            // external app without executing any embedded objects.
        }
        catch (OverflowException exception)
        {
            throw new FileOperationException(
                FileOperationErrorKind.Unsupported,
                "Office 文件大小信息异常，请用其他程序打开。",
                exception);
        }
    }

    private static string BuildWord(
        string path,
        List<string> notices,
        int? maximumSections,
        CancellationToken cancellationToken,
        out bool isPartial,
        out int renderedSections)
    {
        using var document = WordprocessingDocument.Open(path, false);
        var main = document.MainDocumentPart
            ?? throw new InvalidDataException("文档缺少正文。");
        var body = main.Document?.Body
            ?? throw new InvalidDataException("文档正文无法读取。");
        var html = new StringBuilder();
        var skippedImages = 0;
        long embeddedBytes = 0;
        isPartial = false;
        renderedSections = 0;

        foreach (var element in body.ChildElements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (element is not (W.Paragraph or W.Table))
            {
                continue;
            }

            if (maximumSections is { } maximum && renderedSections >= maximum)
            {
                isPartial = true;
                break;
            }

            switch (element)
            {
                case W.Paragraph paragraph:
                    AppendWordParagraph(
                        html,
                        paragraph,
                        main,
                        ref skippedImages,
                        ref embeddedBytes);
                    break;
                case W.Table table:
                    AppendWordTable(
                        html,
                        table,
                        main,
                        ref skippedImages,
                        ref embeddedBytes);
                    break;
            }

            renderedSections++;
        }

        if (skippedImages > 0)
        {
            notices.Add($"有 {skippedImages} 张图片的格式不受支持，未在预览中显示。");
        }

        notices.Add("分页由预览器按当前屏幕宽度排版，可能与 Word 的打印分页略有不同。");
        notices.Add("批注、修订标记、域、嵌入对象和公式不参与预览；图表不会重新绘制。");

        html.Insert(0, "<article class=\"word-page\">");
        var header = main.HeaderParts.FirstOrDefault()?.Header?.InnerText;
        if (!string.IsNullOrWhiteSpace(header))
        {
            html.Insert(0, $"<div class=\"page-margin header\">{E(header)}</div>");
        }

        html.Append("</article>");
        return html.ToString();
    }

    private static void AppendWordParagraph(
        StringBuilder html,
        W.Paragraph paragraph,
        MainDocumentPart main,
        ref int skippedImages,
        ref long embeddedBytes)
    {
        var properties = paragraph.ParagraphProperties;
        var styleId = properties?.ParagraphStyleId?.Val?.Value ?? string.Empty;
        var isHeading = styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(styleId, "Title", StringComparison.OrdinalIgnoreCase);
        var tag = isHeading ? "h2" : "p";
        var styles = new List<string>();
        if (properties?.Justification?.Val?.Value is { } justification)
        {
            styles.Add("text-align:" + (justification == W.JustificationValues.Center
                ? "center"
                : justification == W.JustificationValues.Right
                    ? "right"
                    : justification == W.JustificationValues.Both
                        ? "justify"
                        : "left"));
        }

        if (properties?.Indentation?.Left?.Value is { } left &&
            double.TryParse(left, NumberStyles.Float, CultureInfo.InvariantCulture, out var leftTwips))
        {
            styles.Add($"margin-left:{Math.Min(leftTwips / 15d, 180):0.#}px");
        }

        if (properties?.Shading?.Fill?.Value is { } paragraphFill &&
            SanitizeColor(paragraphFill) is { } paragraphBackground)
        {
            styles.Add("background:" + paragraphBackground);
        }

        var content = new StringBuilder();
        foreach (var run in paragraph.Descendants<W.Run>())
        {
            var runStyle = BuildRunStyle(run.RunProperties);
            var runContent = new StringBuilder();
            foreach (var child in run.ChildElements)
            {
                switch (child)
                {
                    case W.Text text:
                        runContent.Append(E(text.Text));
                        break;
                    case W.TabChar:
                        runContent.Append("&emsp;");
                        break;
                    case W.Break:
                        runContent.Append("<br>");
                        break;
                    case W.Picture:
                        var image = CreateImageHtml(
                            child,
                            main,
                            MaximumImageBytes,
                            ref skippedImages,
                            ref embeddedBytes);
                        if (image is not null)
                        {
                            runContent.Append(image);
                        }

                        break;
                }
            }

            if (runContent.Length > 0)
            {
                content.Append(runStyle.Count > 0
                    ? $"<span style=\"{string.Join(';', runStyle)}\">{runContent}</span>"
                    : runContent);
            }
        }

        if (content.Length == 0)
        {
            html.Append("<p class=\"empty\"><br></p>");
            return;
        }

        if (paragraph.Descendants<W.Break>().Any(item => item.Type?.Value == W.BreakValues.Page))
        {
            html.Append("<hr class=\"word-page-break\">");
        }

        html.Append('<').Append(tag);
        if (styles.Count > 0)
        {
            html.Append(" style=\"").Append(string.Join(';', styles)).Append('"');
        }

        html.Append('>').Append(content).Append("</").Append(tag).Append('>');
    }

    private static List<string> BuildRunStyle(W.RunProperties? properties)
    {
        var styles = new List<string>();
        if (properties is null)
        {
            return styles;
        }

        if (properties.Bold is not null && properties.Bold.Val?.Value != false)
        {
            styles.Add("font-weight:700");
        }

        if (properties.Italic is not null && properties.Italic.Val?.Value != false)
        {
            styles.Add("font-style:italic");
        }

        if (properties.Underline is not null && properties.Underline.Val?.Value != W.UnderlineValues.None)
        {
            styles.Add("text-decoration:underline");
        }

        if (properties.Strike is not null && properties.Strike.Val?.Value != false)
        {
            styles.Add("text-decoration:line-through");
        }

        if (properties.Color?.Val?.Value is { } color &&
            SanitizeColor(color) is { } foreground)
        {
            styles.Add("color:" + foreground);
        }

        if (properties.FontSize?.Val?.Value is { } size &&
            int.TryParse(size, NumberStyles.Integer, CultureInfo.InvariantCulture, out var halfPoints))
        {
            styles.Add($"font-size:{Math.Clamp(halfPoints / 2d, 6, 96):0.#}pt");
        }

        return styles;
    }

    private static void AppendWordTable(
        StringBuilder html,
        W.Table table,
        MainDocumentPart main,
        ref int skippedImages,
        ref long embeddedBytes)
    {
        html.Append("<table class=\"word-table\"><tbody>");
        foreach (var row in table.Elements<W.TableRow>())
        {
            html.Append("<tr>");
            foreach (var cell in row.Elements<W.TableCell>())
            {
                var span = cell.TableCellProperties?.GridSpan?.Val?.Value;
                html.Append("<td");
                if (span > 1)
                {
                    html.Append(" colspan=\"").Append(span).Append('"');
                }

                if (cell.TableCellProperties?.Shading?.Fill?.Value is { } fill &&
                    SanitizeColor(fill) is { } background)
                {
                    html.Append(" style=\"background:").Append(background).Append('"');
                }

                html.Append('>');
                foreach (var paragraph in cell.Elements<W.Paragraph>())
                {
                    AppendWordParagraph(
                        html,
                        paragraph,
                        main,
                        ref skippedImages,
                        ref embeddedBytes);
                }

                html.Append("</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</tbody></table>");
    }

    private static string? CreateImageHtml(
        OpenXmlElement picture,
        OpenXmlPartContainer container,
        int maximumBytes,
        ref int skippedImages,
        ref long embeddedBytes)
    {
        var blip = picture.Descendants<A.Blip>().FirstOrDefault();
        var relationshipId = blip?.Embed?.Value;
        if (string.IsNullOrWhiteSpace(relationshipId))
        {
            skippedImages++;
            return null;
        }

        try
        {
            if (container.GetPartById(relationshipId) is not ImagePart imagePart ||
                !AllowedImageTypes.Contains(imagePart.ContentType) ||
                imagePart.GetStream(FileMode.Open, FileAccess.Read) is not { } stream)
            {
                skippedImages++;
                return null;
            }

            using (stream)
            {
                if (stream.Length > maximumBytes ||
                    embeddedBytes + stream.Length > MaximumEmbeddedImageBytes)
                {
                    skippedImages++;
                    return null;
                }

                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                embeddedBytes += memory.Length;
                var extent = picture.Descendants<WP.Extent>().FirstOrDefault();
                var width = extent?.Cx?.Value is { } cx
                    ? Math.Clamp(cx / 9525d, 24, 480)
                    : 320;
                var height = extent?.Cy?.Value is { } cy
                    ? Math.Clamp(cy / 9525d, 18, 640)
                    : 200;
                return $"<img class=\"embedded-image\" alt=\"文档图片\" width=\"{width:0.#}\" height=\"{height:0.#}\" src=\"data:{E(imagePart.ContentType)};base64,{Convert.ToBase64String(memory.ToArray())}\">";
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or IOException)
        {
            skippedImages++;
            return null;
        }
    }

    private static string BuildSpreadsheet(
        string path,
        List<string> notices,
        int? maximumSections,
        int? maximumRows,
        CancellationToken cancellationToken,
        out bool isPartial,
        out int renderedSections)
    {
        using var document = SpreadsheetDocument.Open(path, false);
        var workbookPart = document.WorkbookPart
            ?? throw new InvalidDataException("表格缺少工作簿内容。");
        var workbook = workbookPart.Workbook
            ?? throw new InvalidDataException("工作簿无法读取。");
        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable?
            .Elements<S.SharedStringItem>()
            .Select(item => item.InnerText)
            .ToArray() ?? [];
        var styles = workbookPart.WorkbookStylesPart?.Stylesheet;
        var html = new StringBuilder();
        var truncated = false;
        var displayedSheets = 0;
        isPartial = false;
        renderedSections = 0;

        foreach (var sheet in workbook.Sheets?.Elements<S.Sheet>() ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (maximumSections is { } maximum && displayedSheets >= maximum)
            {
                isPartial = true;
                break;
            }

            if (displayedSheets >= MaximumDisplayedSheets)
            {
                truncated = true;
                break;
            }

            displayedSheets++;
            renderedSections++;
            var relationshipId = sheet.Id?.Value;
            if (string.IsNullOrWhiteSpace(relationshipId) ||
                workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart ||
                worksheetPart.Worksheet is null)
            {
                continue;
            }

            var worksheet = worksheetPart.Worksheet;
            var rows = worksheet.GetFirstChild<S.SheetData>()?
                .Elements<S.Row>()
                .ToArray() ?? [];
            var indexedRows = rows
                .Select((row, index) => (
                    Row: row,
                    Number: checked((int)(row.RowIndex?.Value ?? (uint)(index + 1)))))
                .ToArray();
            var merges = BuildMergeMap(worksheet);
            var actualMaximumRow = indexedRows
                .Select(item => item.Number)
                .DefaultIfEmpty(0)
                .Max();
            var maximumRow = Math.Min(MaximumOfficeRows, actualMaximumRow);
            if (actualMaximumRow > MaximumOfficeRows)
            {
                truncated = true;
            }
            var renderedRowCount = maximumRow;
            if (maximumRows is { } rowLimit && maximumRow > rowLimit)
            {
                renderedRowCount = rowLimit;
                isPartial = true;
            }
            var maximumColumn = Math.Min(
                MaximumOfficeColumns,
                rows.SelectMany(row => row.Elements<S.Cell>())
                    .Select(cell => ColumnIndex(cell.CellReference?.Value))
                    .DefaultIfEmpty(0)
                    .Max());
            if (maximumRow == 0 || maximumColumn == 0)
            {
                html.Append("<section class=\"sheet\"><h2>")
                    .Append(E(sheet.Name?.Value ?? "工作表"))
                    .Append("</h2><p class=\"empty-sheet\">这个工作表是空的。</p></section>");
                continue;
            }

            if (rows.Length > MaximumOfficeRows ||
                rows.SelectMany(row => row.Elements<S.Cell>()).Any(cell =>
                    ColumnIndex(cell.CellReference?.Value) > MaximumOfficeColumns))
            {
                truncated = true;
            }

            html.Append("<section class=\"sheet\"><h2>")
                .Append(E(sheet.Name?.Value ?? "工作表"))
                .Append("</h2><div class=\"sheet-scroll\"><table class=\"excel-grid\"><colgroup>");
            var widths = BuildColumnWidths(worksheet, maximumColumn);
            for (var column = 1; column <= maximumColumn; column++)
            {
                html.Append("<col style=\"width:")
                    .Append(widths[column].ToString("0.#", CultureInfo.InvariantCulture))
                    .Append("px\">");
            }

            html.Append("</colgroup><tbody>");
            var rowMap = indexedRows
                .GroupBy(item => item.Number)
                .ToDictionary(group => group.Key, group => group.First().Row);
            for (var rowNumber = 1; rowNumber <= renderedRowCount; rowNumber++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                rowMap.TryGetValue(rowNumber, out var row);
                var cells = new Dictionary<string, S.Cell>(
                    StringComparer.OrdinalIgnoreCase);
                if (row is not null)
                {
                    var impliedColumn = 0;
                    foreach (var cell in row.Elements<S.Cell>())
                    {
                        var reference = cell.CellReference?.Value;
                        if (string.IsNullOrWhiteSpace(reference))
                        {
                            impliedColumn++;
                            reference = $"{ColumnName(impliedColumn)}{rowNumber}";
                        }
                        else
                        {
                            impliedColumn = ColumnIndex(reference);
                        }

                        cells.TryAdd(reference, cell);
                    }
                }
                html.Append("<tr>");
                for (var column = 1; column <= maximumColumn; column++)
                {
                    var reference = $"{ColumnName(column)}{rowNumber}";
                    if (merges.Covered.Contains(reference))
                    {
                        continue;
                    }

                    merges.Starts.TryGetValue(reference, out var merge);
                    cells.TryGetValue(reference, out var cell);
                    html.Append("<td");
                    if (merge is not null && merge.EndColumn > merge.StartColumn)
                    {
                        html.Append(" colspan=\"")
                            .Append(Math.Min(merge.EndColumn, maximumColumn) - merge.StartColumn + 1)
                            .Append('"');
                    }

                    if (merge is not null && merge.EndRow > merge.StartRow)
                    {
                        html.Append(" rowspan=\"")
                            .Append(Math.Min(merge.EndRow, maximumRow) - merge.StartRow + 1)
                            .Append('"');
                    }

                    var cellStyle = BuildCellStyle(cell, styles);
                    if (cellStyle.Length > 0)
                    {
                        html.Append(" style=\"").Append(cellStyle).Append('"');
                    }

                    html.Append('>')
                        .Append(E(ReadCellValue(cell, sharedStrings, styles)))
                        .Append("</td>");
                }

                html.Append("</tr>");
            }

            html.Append("</tbody></table></div></section>");
        }

        if (html.Length == 0)
        {
            html.Append("<p class=\"empty-sheet\">工作簿中没有可显示的工作表。</p>");
        }

        if (truncated)
        {
            notices.Add(
                $"较大的工作簿最多显示 {MaximumDisplayedSheets} 个工作表，每个工作表最多显示前 {MaximumOfficeRows} 行、{MaximumOfficeColumns} 列。");
        }

        notices.Add("数字使用文件中保存的最近一次计算结果；公式不会在手机上重新计算。");
        notices.Add("图表、图片、条件格式、数据透视表和嵌入对象不参与预览。");
        return html.ToString();
    }

    private static (Dictionary<string, MergeRange> Starts, HashSet<string> Covered) BuildMergeMap(
        S.Worksheet worksheet)
    {
        var starts = new Dictionary<string, MergeRange>(StringComparer.OrdinalIgnoreCase);
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mergeCell in worksheet.Descendants<S.MergeCell>())
        {
            var reference = mergeCell.Reference?.Value;
            if (string.IsNullOrWhiteSpace(reference) ||
                reference.Split(':') is not { Length: 2 } parts)
            {
                continue;
            }

            var startColumn = ColumnIndex(parts[0]);
            var startRow = RowIndex(parts[0]);
            var endColumn = ColumnIndex(parts[1]);
            var endRow = RowIndex(parts[1]);
            if (startColumn < 1 || startRow < 1 || endColumn < startColumn || endRow < startRow)
            {
                continue;
            }

            var startReference = $"{ColumnName(startColumn)}{startRow}";
            starts[startReference] = new MergeRange(
                startColumn, startRow, endColumn, endRow);
            for (var row = startRow; row <= Math.Min(endRow, MaximumOfficeRows); row++)
            {
                for (var column = startColumn;
                     column <= Math.Min(endColumn, MaximumOfficeColumns);
                     column++)
                {
                    if (row != startRow || column != startColumn)
                    {
                        covered.Add($"{ColumnName(column)}{row}");
                    }
                }
            }
        }

        return (starts, covered);
    }

    private static Dictionary<int, double> BuildColumnWidths(
        S.Worksheet worksheet,
        int maximumColumn)
    {
        var widths = Enumerable.Range(0, maximumColumn + 1)
            .ToDictionary(index => index, _ => 82d);
        foreach (var column in worksheet.Descendants<S.Column>())
        {
            if (column.Width?.Value is not { } width)
            {
                continue;
            }

            var pixels = Math.Clamp(width * 7.5 + 12, 48, 360);
            var minimum = checked((int)(column.Min?.Value ?? 1u));
            var maximum = Math.Min(
                checked((int)(column.Max?.Value ?? (uint)minimum)),
                maximumColumn);
            for (var index = Math.Max(1, minimum); index <= maximum; index++)
            {
                widths[index] = pixels;
            }
        }

        return widths;
    }

    private static string BuildCellStyle(S.Cell? cell, S.Stylesheet? styles)
    {
        if (cell?.StyleIndex?.Value is not { } styleIndex ||
            styles?.CellFormats?.Elements<S.CellFormat>().ElementAtOrDefault((int)styleIndex) is not
                { } format)
        {
            return string.Empty;
        }

        var css = new List<string>();
        if (format.FontId?.Value is { } fontId &&
            styles.Fonts?.Elements<S.Font>().ElementAtOrDefault((int)fontId) is { } font)
        {
            if (font.Bold is not null)
            {
                css.Add("font-weight:700");
            }

            if (font.Italic is not null)
            {
                css.Add("font-style:italic");
            }

            if (font.FontSize?.Val?.Value is { } size)
            {
                css.Add($"font-size:{Math.Clamp(size, 8, 36):0.#}px");
            }

            if (SanitizeColor(font.Color?.Rgb?.Value) is { } color)
            {
                css.Add("color:" + color);
            }
        }

        if (format.FillId?.Value is { } fillId &&
            styles.Fills?.Elements<S.Fill>().ElementAtOrDefault((int)fillId) is { } fill &&
            SanitizeColor(fill.PatternFill?.ForegroundColor?.Rgb?.Value) is { } fillColor)
        {
            css.Add("background:" + fillColor);
        }

        if (format.Alignment?.Horizontal?.Value is { } alignment)
        {
            css.Add("text-align:" + (alignment == S.HorizontalAlignmentValues.Center ||
                                     alignment == S.HorizontalAlignmentValues.CenterContinuous
                ? "center"
                : alignment == S.HorizontalAlignmentValues.Right
                    ? "right"
                    : "left"));
        }

        if (format.Alignment?.WrapText?.Value == true)
        {
            css.Add("white-space:pre-wrap");
        }

        return string.Join(';', css);
    }

    private static string ReadCellValue(
        S.Cell? cell,
        string[] sharedStrings,
        S.Stylesheet? styles)
    {
        if (cell is null)
        {
            return string.Empty;
        }

        var raw = cell.CellValue?.Text ?? cell.InlineString?.InnerText ?? string.Empty;
        if (cell.DataType?.Value == S.CellValues.SharedString &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) &&
            index >= 0 && index < sharedStrings.Length)
        {
            return sharedStrings[index];
        }

        if (cell.DataType?.Value == S.CellValues.Boolean)
        {
            return raw == "1" ? "TRUE" : "FALSE";
        }

        var dataType = cell.DataType?.Value;
        if ((dataType is null || dataType.Equals(S.CellValues.Number)) &&
            double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
            cell.StyleIndex?.Value is { } styleIndex &&
            styles?.CellFormats?.Elements<S.CellFormat>().ElementAtOrDefault((int)styleIndex) is
                { } format &&
            IsDateNumberFormat(format.NumberFormatId?.Value, styles))
        {
            try
            {
                return DateTime.FromOADate(number).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            catch (ArgumentException)
            {
            }
        }

        return raw.Replace("\r\n", "\n").Replace('\r', '\n');
    }

    private static bool IsDateNumberFormat(uint? id, S.Stylesheet styles)
    {
        if (id is >= 14 and <= 22 or >= 45 and <= 47)
        {
            return true;
        }

        if (id is null)
        {
            return false;
        }

        var format = styles.NumberingFormats?.Elements<S.NumberingFormat>()
            .FirstOrDefault(item => item.NumberFormatId?.Value == id);
        var code = format?.FormatCode?.Value ?? string.Empty;
        return code.Contains('d', StringComparison.OrdinalIgnoreCase) ||
               code.Contains('y', StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildPresentation(
        string path,
        List<string> notices,
        int? maximumSections,
        CancellationToken cancellationToken,
        out bool isPartial,
        out int renderedSections)
    {
        using var document = PresentationDocument.Open(path, false);
        var presentationPart = document.PresentationPart
            ?? throw new InvalidDataException("演示文稿缺少内容。");
        var presentation = presentationPart.Presentation
            ?? throw new InvalidDataException("演示文稿无法读取。");
        var slideWidth = presentation.SlideSize?.Cx?.Value ?? 12_192_000;
        var slideHeight = presentation.SlideSize?.Cy?.Value ?? 6_858_000;
        var html = new StringBuilder();
        var slideNumber = 0;
        var hasMoreSlides = false;
        var skippedElements = 0;
        long embeddedBytes = 0;
        isPartial = false;
        renderedSections = 0;

        var relationshipIds = presentation.SlideIdList?
            .Elements<P.SlideId>()
            .Select(item => item.RelationshipId?.Value)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToArray() ?? [];
        foreach (var relationshipId in relationshipIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (maximumSections is { } maximum && slideNumber >= maximum)
            {
                isPartial = true;
                break;
            }

            if (slideNumber >= MaximumDisplayedSlides)
            {
                hasMoreSlides = true;
                break;
            }

            if (presentationPart.GetPartById(relationshipId!) is not SlidePart slidePart ||
                slidePart.Slide is null)
            {
                continue;
            }

            slideNumber++;
            renderedSections = slideNumber;
            var slide = slidePart.Slide;
            var background = "#ffffff";
            var backgroundFill = GetSlideBackground(slide.CommonSlideData?.Background)
                ?? GetSlideBackground(
                    slidePart.SlideLayoutPart?.SlideLayout?
                        .CommonSlideData?.Background)
                ?? GetSlideBackground(
                    slidePart.SlideLayoutPart?.SlideMasterPart?.SlideMaster?
                        .CommonSlideData?.Background);
            if (SanitizeColor(backgroundFill) is { } slideBackground)
            {
                background = slideBackground;
            }

            html.Append("<section class=\"slide-section\"><div class=\"slide-label\">幻灯片 ")
                .Append(slideNumber)
                .Append("</div><div class=\"slide\" style=\"aspect-ratio:")
                .Append(slideWidth.ToString(CultureInfo.InvariantCulture))
                .Append('/')
                .Append(slideHeight.ToString(CultureInfo.InvariantCulture))
                .Append(";background:")
                .Append(background)
                .Append("\">");
            var shapeTree = slide.CommonSlideData?.ShapeTree;
            if (shapeTree is not null)
            {
                foreach (var shape in shapeTree.ChildElements)
                {
                    if (shape is P.GroupShape)
                    {
                        skippedElements++;
                        continue;
                    }

                    if (shape is not (P.Shape or P.Picture or P.GraphicFrame or P.ConnectionShape))
                    {
                        continue;
                    }

                    var transformElement = ResolveShapeTransform(shape, slidePart);
                    var offset = transformElement?.GetFirstChild<A.Offset>();
                    var extent = transformElement?.GetFirstChild<A.Extents>();
                    if (offset?.X?.Value is null || offset.Y?.Value is null ||
                        extent?.Cx?.Value is null || extent.Cy?.Value is null ||
                        extent.Cx.Value <= 0 || extent.Cy.Value <= 0)
                    {
                        skippedElements++;
                        continue;
                    }

                    var style = $"left:{Percent(offset.X.Value, slideWidth)}%;" +
                                $"top:{Percent(offset.Y.Value, slideHeight)}%;" +
                                $"width:{Percent(extent.Cx.Value, slideWidth)}%;" +
                                $"height:{Percent(extent.Cy.Value, slideHeight)}%;";
                    html.Append("<div class=\"slide-object\" style=\"").Append(style).Append("\">");
                    switch (shape)
                    {
                        case P.Shape textShape:
                            AppendPresentationShape(
                                html,
                                textShape,
                                slidePart,
                                ref skippedElements,
                                ref embeddedBytes,
                                cancellationToken);
                            break;
                        case P.Picture picture:
                            AppendPresentationPicture(
                                html,
                                picture,
                                slidePart,
                                ref skippedElements,
                                ref embeddedBytes);
                            break;
                        case P.GraphicFrame frame:
                            AppendPresentationFrame(
                                html,
                                frame,
                                slidePart,
                                ref skippedElements,
                                ref embeddedBytes);
                            break;
                        case P.ConnectionShape connector:
                            AppendPresentationConnector(html, connector);
                            break;
                    }

                    html.Append("</div>");
                }
            }

            html.Append("</div></section>");
        }

        if (slideNumber == 0)
        {
            html.Append("<p class=\"empty-sheet\">演示文稿中没有可显示的幻灯片。</p>");
        }

        if (skippedElements > 0)
        {
            notices.Add($"有 {skippedElements} 个组合形状、图片或对象无法准确绘制，已省略。");
        }

        if (hasMoreSlides)
        {
            notices.Add($"演示文稿较长，这里只显示前 {MaximumDisplayedSlides} 张幻灯片。");
        }

        notices.Add("预览使用幻灯片中的可见内容；母版继承、动画、切换效果和演讲者备注不显示。");
        return html.ToString();
    }

    private static string? GetSlideBackground(OpenXmlElement? background)
    {
        return background?
            .Descendants<A.SolidFill>()
            .Select(fill => fill.RgbColorModelHex?.Val?.Value)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }

    private static OpenXmlElement? ResolveShapeTransform(
        OpenXmlElement shape,
        SlidePart slidePart)
    {
        OpenXmlElement? explicitTransform = shape switch
        {
            P.Shape item => item.ShapeProperties?.Transform2D,
            P.Picture item => item.ShapeProperties?.Transform2D,
            P.GraphicFrame item => item.Transform,
            P.ConnectionShape item => item.ShapeProperties?.Transform2D,
            _ => null
        };
        if (explicitTransform is not null || shape is not P.Shape textShape)
        {
            return explicitTransform;
        }

        var placeholder = textShape.NonVisualShapeProperties?
            .ApplicationNonVisualDrawingProperties?
            .PlaceholderShape;
        if (placeholder is null)
        {
            return null;
        }

        var layoutTree = slidePart.SlideLayoutPart?.SlideLayout?
            .CommonSlideData?.ShapeTree;
        var inherited = FindPlaceholderTransform(layoutTree, placeholder);
        if (inherited is not null)
        {
            return inherited;
        }

        var masterTree = slidePart.SlideLayoutPart?.SlideMasterPart?.SlideMaster?
            .CommonSlideData?.ShapeTree;
        return FindPlaceholderTransform(masterTree, placeholder);
    }

    private static OpenXmlElement? FindPlaceholderTransform(
        OpenXmlElement? shapeTree,
        P.PlaceholderShape requested)
    {
        if (shapeTree is null)
        {
            return null;
        }

        var shapes = shapeTree.Descendants<P.Shape>()
            .Select(candidate => (
                Shape: candidate,
                Placeholder: candidate.NonVisualShapeProperties?
                    .ApplicationNonVisualDrawingProperties?
                    .PlaceholderShape))
            .Where(item => item.Placeholder is not null)
            .ToArray();
        var match = requested.Index?.Value is { } requestedIndex
            ? shapes.FirstOrDefault(item => item.Placeholder!.Index?.Value == requestedIndex)
            : default;
        if (match.Shape is null && requested.Type?.Value is { } requestedType)
        {
            match = shapes.FirstOrDefault(item =>
                item.Placeholder!.Type?.Value == requestedType);
        }

        if (match.Shape is null && requested.Type is null && requested.Index is null)
        {
            match = shapes.FirstOrDefault();
        }

        return match.Shape?.ShapeProperties?.Transform2D;
    }

    private static void AppendPresentationShape(
        StringBuilder html,
        P.Shape shape,
        SlidePart slidePart,
        ref int skippedElements,
        ref long embeddedBytes,
        CancellationToken cancellationToken)
    {
        var properties = shape.ShapeProperties;
        var geometry = properties?.GetFirstChild<A.PresetGeometry>()?.Preset?.Value;
        var fill = properties?.GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
        var outline = properties?.GetFirstChild<A.Outline>()?
            .GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
        var css = new List<string>();
        if (SanitizeColor(fill) is { } fillColor)
        {
            css.Add("background:" + fillColor);
        }

        if (SanitizeColor(outline) is { } outlineColor)
        {
            css.Add("border:1px solid " + outlineColor);
        }

        if (geometry == A.ShapeTypeValues.Ellipse)
        {
            css.Add("border-radius:50%");
        }
        else if (geometry == A.ShapeTypeValues.RoundRectangle)
        {
            css.Add("border-radius:8px");
        }

        html.Append("<div class=\"ppt-shape\" style=\"").Append(string.Join(';', css)).Append("\">");
        var picture = shape.Descendants<P.BlipFill>().FirstOrDefault();
        if (picture?.Blip?.Embed?.Value is { } imageId)
        {
            var relationshipId = imageId;
            if (embeddedBytes < MaximumEmbeddedImageBytes)
            {
                html.Append(CreatePresentationImage(
                    relationshipId,
                    slidePart,
                    ref skippedElements,
                    ref embeddedBytes) ?? string.Empty);
            }
            else
            {
                skippedElements++;
            }
        }

        var textBody = shape.TextBody;
        if (textBody is not null)
        {
            html.Append(BuildPresentationText(textBody, cancellationToken));
        }

        html.Append("</div>");
    }

    private static void AppendPresentationPicture(
        StringBuilder html,
        P.Picture picture,
        SlidePart slidePart,
        ref int skippedElements,
        ref long embeddedBytes)
    {
        var relationshipId = picture.BlipFill?.Blip?.Embed?.Value;
        if (relationshipId is null || embeddedBytes >= MaximumEmbeddedImageBytes)
        {
            skippedElements++;
            return;
        }

        html.Append(CreatePresentationImage(
            relationshipId,
            slidePart,
            ref skippedElements,
            ref embeddedBytes) ?? "图片无法显示");
    }

    private static void AppendPresentationFrame(
        StringBuilder html,
        P.GraphicFrame frame,
        SlidePart slidePart,
        ref int skippedElements,
        ref long embeddedBytes)
    {
        var table = frame.Graphic?.GraphicData?.GetFirstChild<A.Table>();
        if (table is null)
        {
            skippedElements++;
            html.Append("<div class=\"ppt-placeholder\">图表或嵌入对象未绘制</div>");
            return;
        }

        html.Append("<table class=\"ppt-table\"><tbody>");
        foreach (var row in table.Elements<A.TableRow>())
        {
            html.Append("<tr>");
            foreach (var cell in row.Elements<A.TableCell>())
            {
                html.Append("<td>");
                if (cell.TextBody is not null)
                {
                    html.Append(BuildPresentationText(cell.TextBody, CancellationToken.None));
                }

                html.Append("</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</tbody></table>");
    }

    private static void AppendPresentationConnector(StringBuilder html, P.ConnectionShape connector)
    {
        var color = connector.ShapeProperties?
            .GetFirstChild<A.Outline>()?
            .GetFirstChild<A.SolidFill>()?.RgbColorModelHex?.Val?.Value;
        html.Append("<div class=\"ppt-line\" style=\"background:")
            .Append(SanitizeColor(color) ?? "#606060")
            .Append("\"></div>");
    }

    private static string? CreatePresentationImage(
        string relationshipId,
        SlidePart slidePart,
        ref int skippedElements,
        ref long embeddedBytes)
    {
        try
        {
            if (slidePart.GetPartById(relationshipId) is not ImagePart imagePart ||
                !AllowedImageTypes.Contains(imagePart.ContentType) ||
                imagePart.GetStream(FileMode.Open, FileAccess.Read) is not { } stream)
            {
                skippedElements++;
                return null;
            }

            using (stream)
            {
                if (stream.Length > MaximumImageBytes ||
                    embeddedBytes + stream.Length > MaximumEmbeddedImageBytes)
                {
                    skippedElements++;
                    return null;
                }

                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                embeddedBytes += memory.Length;
                return $"<img alt=\"幻灯片图片\" src=\"data:{E(imagePart.ContentType)};base64,{Convert.ToBase64String(memory.ToArray())}\">";
            }
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or IOException)
        {
            skippedElements++;
            return null;
        }
    }

    private static string BuildPresentationText(
        OpenXmlElement textBody,
        CancellationToken cancellationToken)
    {
        var html = new StringBuilder("<div class=\"ppt-text\">");
        foreach (var paragraph in textBody.Elements<A.Paragraph>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var paragraphProperties = paragraph.ParagraphProperties;
            var css = new List<string>();
            if (paragraphProperties?.Alignment?.Value is { } alignment)
            {
                var alignmentName = alignment.ToString();
                css.Add("text-align:" + (alignmentName is "Center" or "Centered"
                    ? "center"
                    : alignmentName is "Right"
                        ? "right"
                        : alignmentName is "Justified" or "Distributed"
                            ? "justify"
                            : "left"));
            }

            html.Append("<p");
            if (css.Count > 0)
            {
                html.Append(" style=\"").Append(string.Join(';', css)).Append('"');
            }

            html.Append('>');
            if (paragraph.ParagraphProperties?.GetFirstChild<A.CharacterBullet>() is not null)
            {
                html.Append("• ");
            }

            foreach (var run in paragraph.Elements<A.Run>())
            {
                var properties = run.RunProperties;
                var runCss = new List<string>();
                if (properties?.Bold?.Value == true)
                {
                    runCss.Add("font-weight:700");
                }

                if (properties?.Italic?.Value == true)
                {
                    runCss.Add("font-style:italic");
                }

                if (properties?.Underline?.Value is { } underline && underline != A.TextUnderlineValues.None)
                {
                    runCss.Add("text-decoration:underline");
                }

                if (properties?.FontSize?.Value is { } hundredths)
                {
                    runCss.Add($"font-size:{Math.Clamp(hundredths / 100d, 7, 96):0.#}pt");
                }

                if (SanitizeColor(
                        properties?.GetFirstChild<A.SolidFill>()?
                            .RgbColorModelHex?.Val?.Value) is { } color)
                {
                    runCss.Add("color:" + color);
                }

                var text = E(run.Text?.Text ?? string.Empty).Replace("\n", "<br>");
                html.Append(runCss.Count > 0
                    ? $"<span style=\"{string.Join(';', runCss)}\">{text}</span>"
                    : text);
            }

            if (paragraph.LastChild is A.EndParagraphRunProperties &&
                !paragraph.Elements<A.Run>().Any())
            {
                html.Append("<br>");
            }

            html.Append("</p>");
        }

        html.Append("</div>");
        return html.ToString();
    }

    private static string BuildHtml(
        string title,
        string body)
    {
        return $$"""
            <!doctype html>
            <html lang="zh-CN">
            <head>
            <meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
            <title>{{E(title)}}</title>
            <style>
            :root { color-scheme: light; }
            * { box-sizing: border-box; }
            html, body { margin: 0; min-height: 100%; background: #eef0f3; color: #20242a; }
            body { padding: 16px; font: 15px/1.6 system-ui, sans-serif; overflow-wrap: anywhere; }
            .preview-notice { max-width: 900px; margin: 0 auto 14px; padding: 12px 14px; border: 1px solid #d9cda9; background: #fff9e8; border-radius: 10px; color: #5d4a17; font-size: 13px; }
            .preview-notice ul { margin: 4px 0 0; padding-left: 20px; }
            .word-page { width: min(100%, 820px); min-height: 420px; margin: auto; padding: clamp(24px, 7vw, 72px); background: white; box-shadow: 0 3px 18px #17202a24; border-radius: 2px; font-family: "Noto Serif CJK SC", "Songti SC", serif; font-size: 14pt; }
            .word-page p { margin: .65em 0; }
            .word-page h2 { font-size: 1.35em; line-height: 1.35; margin: 1.1em 0 .55em; }
            .word-page empty { min-height: 1em; }
            .embedded-image { max-width: 100%; height: auto; object-fit: contain; vertical-align: middle; }
            .word-table, .excel-grid, .ppt-table { border-collapse: collapse; }
            .word-table { width: 100%; margin: 1em 0; font-size: 11pt; table-layout: auto; }
            .word-table td { min-width: 48px; padding: 7px 9px; border: 1px solid #aab0b8; vertical-align: top; }
            .word-table p { margin: .15em 0; }
            .word-page-break { border: 0; border-top: 2px dashed #bec4cc; margin: 32px 0; }
            .sheet { margin: 0 auto 26px; max-width: 100%; }
            .sheet h2 { font-size: 17px; margin: 0 0 8px; }
            .sheet-scroll { overflow: auto; max-width: 100%; background: white; border: 1px solid #cbd0d7; }
            .excel-grid { table-layout: fixed; font-size: 13px; background: white; }
            .excel-grid td { height: 27px; max-width: 360px; padding: 4px 6px; border: 1px solid #d9dde3; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; vertical-align: middle; }
            .empty-sheet, .empty { color: #737b86; font-style: italic; }
            .slide-section { width: min(100%, 1100px); margin: 0 auto 20px; }
            .slide-label { margin: 0 0 5px 4px; color: #5f6670; font-size: 12px; }
            .slide { position: relative; width: 100%; overflow: hidden; box-shadow: 0 3px 18px #17202a30; }
            .slide-object { position: absolute; overflow: hidden; }
            .ppt-shape { position: relative; width: 100%; height: 100%; overflow: hidden; }
            .ppt-shape > img, .slide-object > img { display: block; width: 100%; height: 100%; object-fit: fill; }
            .ppt-text { width: 100%; height: 100%; padding: 3%; overflow: hidden; color: #202020; font: 20px/1.2 "Noto Sans CJK SC", sans-serif; overflow-wrap: anywhere; }
            .ppt-text p { margin: 0 0 .35em; }
            .ppt-table { width: 100%; height: 100%; background: #fff; table-layout: fixed; font-size: 14px; }
            .ppt-table td { padding: 4px; border: 1px solid #888; vertical-align: top; }
            .ppt-placeholder { display: grid; place-items: center; width: 100%; height: 100%; background: #e8ebef; color: #59616c; font-size: 13px; text-align: center; }
            .ppt-line { width: 100%; height: 2px; margin-top: calc(50% - 1px); }
            @media (max-width: 600px) { body { padding: 10px; } .word-page { padding: 26px 20px; } .ppt-text { font-size: 13px; } }
            </style>
            </head>
            <body>
            <main>{{body}}</main>
            </body>
            </html>
            """;
    }

    private static int ColumnIndex(string? reference)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return 0;
        }

        var result = 0;
        foreach (var character in reference)
        {
            if (!char.IsAsciiLetter(character))
            {
                break;
            }

            result = checked(result * 26 + char.ToUpperInvariant(character) - 'A' + 1);
        }

        return result;
    }

    private static int RowIndex(string reference)
    {
        var digits = new string(reference.SkipWhile(char.IsAsciiLetter).TakeWhile(char.IsAsciiDigit).ToArray());
        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var row)
            ? row
            : 0;
    }

    private static string ColumnName(int column)
    {
        var result = string.Empty;
        for (var value = column; value > 0; value = (value - 1) / 26)
        {
            result = (char)('A' + (value - 1) % 26) + result;
        }

        return result;
    }

    private static string Percent(long value, long total) =>
        (value * 100d / total).ToString("0.####", CultureInfo.InvariantCulture);

    private static string? SanitizeColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var color = value.Trim().TrimStart('#');
        if (color.Length == 8)
        {
            color = color[2..];
        }

        return color.Length == 6 && color.All(Uri.IsHexDigit)
            ? "#" + color.ToLowerInvariant()
            : null;
    }

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private sealed record MergeRange(int StartColumn, int StartRow, int EndColumn, int EndRow);
}

