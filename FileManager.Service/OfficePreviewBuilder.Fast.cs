using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace FileManager.Service;

public sealed partial class OfficePreviewBuilder
{
    private const int MaximumFastWordParagraphs = 24;
    private const int MaximumFastPresentationParagraphs = 32;
    private const int MaximumFastSpreadsheetRows = 80;
    private const int MaximumFastSpreadsheetColumns = 32;
    private const int MaximumFastSharedStrings = 20_000;
    private const int MaximumFastTextCharacters = 12_000;

    private OfficePreviewContent BuildFastInitial(
        string path,
        PreviewCategory category,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(path);
        if (fileInfo.Length > MaxOfficeFileBytes)
        {
            throw new FileOperationException(
                FileOperationErrorKind.Unsupported,
                "Office 文件超过 100 MB，应用内仅支持较小的文件。请用其他程序打开。");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var notices = new List<string>();
        string body;
        string description;
        int renderedSections;
        using var archive = ZipFile.OpenRead(path);
        switch (category)
        {
            case PreviewCategory.Word:
                description = "Word 文档";
                body = BuildFastWord(archive, cancellationToken, out renderedSections);
                break;
            case PreviewCategory.Spreadsheet:
                description = "Excel 表格";
                body = BuildFastSpreadsheet(
                    archive,
                    cancellationToken,
                    out renderedSections);
                break;
            case PreviewCategory.Presentation:
                description = "PowerPoint 演示文稿";
                body = BuildFastPresentation(
                    archive,
                    cancellationToken,
                    out renderedSections);
                break;
            default:
                throw new FileOperationException(
                    FileOperationErrorKind.Unsupported,
                    "这不是受支持的 Office 文件。");
        }

        notices.Add("已先显示快速可读内容，完整排版会随后自动补全。");
        var plainText = ConvertFastHtmlToText(body);
        StorePlainText(CreateCacheKey(path, category), plainText);
        return new OfficePreviewContent(
            BuildHtml(description, body),
            description,
            notices,
            IsPartial: true,
            RenderedSections: renderedSections,
            PlainText: plainText);
    }

    private static string BuildFastWord(
        ZipArchive archive,
        CancellationToken cancellationToken,
        out int renderedSections)
    {
        using var stream = OpenEntry(archive, "word/document.xml");
        using var reader = CreateXmlReader(stream);
        var body = new StringBuilder();
        var paragraph = new StringBuilder();
        renderedSections = 0;

        while (reader.Read())
        {
            if ((renderedSections & 1) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (reader.NodeType == XmlNodeType.Element)
            {
                if (IsWordNamespace(reader.NamespaceURI) && reader.LocalName == "t")
                {
                    AppendBoundedText(paragraph, reader.ReadElementContentAsString());
                    continue;
                }

                if (IsWordNamespace(reader.NamespaceURI) && reader.LocalName == "tab")
                {
                    EnsureRoom(paragraph, 6);
                    paragraph.Append("&emsp;");
                }
                else if (IsWordNamespace(reader.NamespaceURI) && reader.LocalName == "br")
                {
                    EnsureRoom(paragraph, 4);
                    paragraph.Append("<br>");
                }
            }
            else if (reader.NodeType == XmlNodeType.EndElement &&
                     IsWordNamespace(reader.NamespaceURI) &&
                     reader.LocalName == "p")
            {
                body.Append("<p>").Append(paragraph).Append("</p>");
                paragraph.Clear();
                renderedSections++;
                if (renderedSections >= MaximumFastWordParagraphs ||
                    body.Length >= MaximumFastTextCharacters)
                {
                    break;
                }
            }
        }

        if (body.Length == 0)
        {
            throw new InvalidDataException("Word 文档没有可流式读取的正文。");
        }

        return "<article class=\"word-page\">" + body + "</article>";
    }

    private static string BuildFastPresentation(
        ZipArchive archive,
        CancellationToken cancellationToken,
        out int renderedSections)
    {
        var slidePath = FindFirstSlidePath(archive)
            ?? throw new InvalidDataException("演示文稿中找不到第一张幻灯片。");
        using var stream = OpenEntry(archive, slidePath);
        using var reader = CreateXmlReader(stream);
        var body = new StringBuilder();
        var paragraph = new StringBuilder();
        var paragraphs = 0;
        renderedSections = 0;

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element &&
                IsDrawingNamespace(reader.NamespaceURI) &&
                reader.LocalName == "t")
            {
                AppendBoundedText(paragraph, reader.ReadElementContentAsString());
                continue;
            }

            if (reader.NodeType == XmlNodeType.EndElement &&
                IsDrawingNamespace(reader.NamespaceURI) &&
                reader.LocalName == "p")
            {
                if (paragraph.Length > 0)
                {
                    body.Append("<p>").Append(paragraph).Append("</p>");
                    paragraph.Clear();
                    paragraphs++;
                }

                if (paragraphs >= MaximumFastPresentationParagraphs ||
                    body.Length >= MaximumFastTextCharacters)
                {
                    break;
                }
            }
        }

        if (body.Length == 0)
        {
            body.Append("<p class=\"empty\">第一张幻灯片主要包含图片或图形，正在载入完整排版。</p>");
        }

        renderedSections = 1;
        return "<section class=\"slide-section\"><div class=\"slide-label\">幻灯片 1 · 快速文字预览</div>" +
               "<article class=\"word-page\">" + body + "</article></section>";
    }

    private static string BuildFastSpreadsheet(
        ZipArchive archive,
        CancellationToken cancellationToken,
        out int renderedSections)
    {
        var (sheetPath, sheetName) = FindFirstWorksheet(archive);
        using var stream = OpenEntry(archive, sheetPath);
        using var reader = CreateXmlReader(stream);
        var rows = new List<Dictionary<int, FastCell>>();
        Dictionary<int, FastCell>? currentRow = null;
        var cellReference = string.Empty;
        var cellType = string.Empty;
        var cellValue = new StringBuilder();
        var isInsideCell = false;
        var isInlineText = false;
        var isValue = false;
        var maximumSharedIndex = -1;

        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element)
            {
                if (!IsSpreadsheetNamespace(reader.NamespaceURI))
                {
                    continue;
                }

                switch (reader.LocalName)
                {
                    case "row":
                        currentRow = [];
                        break;
                    case "c":
                        isInsideCell = true;
                        cellReference = reader.GetAttribute("r") ?? string.Empty;
                        cellType = reader.GetAttribute("t") ?? string.Empty;
                        cellValue.Clear();
                        isInlineText = cellType == "inlineStr";
                        if (reader.IsEmptyElement)
                        {
                            isInsideCell = false;
                        }

                        break;
                    case "v" when isInsideCell:
                        isValue = true;
                        if (reader.IsEmptyElement)
                        {
                            isValue = false;
                        }

                        break;
                    case "t" when isInsideCell && isInlineText:
                        AppendBoundedText(cellValue, reader.ReadElementContentAsString());
                        continue;
                }
            }
            else if (reader.NodeType == XmlNodeType.Text && isValue)
            {
                AppendBoundedText(cellValue, reader.Value);
            }
            else if (reader.NodeType == XmlNodeType.EndElement &&
                     IsSpreadsheetNamespace(reader.NamespaceURI))
            {
                switch (reader.LocalName)
                {
                    case "v":
                        isValue = false;
                        break;
                    case "c" when isInsideCell:
                        isInsideCell = false;
                        var column = GetCellColumn(cellReference, currentRow?.Count ?? 0);
                        if (currentRow is not null &&
                            column >= 0 &&
                            column < MaximumFastSpreadsheetColumns)
                        {
                            var value = cellValue.ToString();
                            currentRow[column] = new FastCell(cellType, value);
                            if (cellType == "s" &&
                                int.TryParse(
                                    value,
                                    NumberStyles.Integer,
                                    CultureInfo.InvariantCulture,
                                    out var sharedIndex))
                            {
                                maximumSharedIndex = Math.Max(
                                    maximumSharedIndex,
                                    sharedIndex);
                            }
                        }

                        break;
                    case "row":
                        if (currentRow is not null)
                        {
                            rows.Add(currentRow);
                            currentRow = null;
                        }

                        if (rows.Count >= MaximumFastSpreadsheetRows)
                        {
                            goto RowsComplete;
                        }

                        break;
                }
            }
        }

    RowsComplete:
        var sharedStrings = maximumSharedIndex >= 0
            ? ReadFastSharedStrings(archive, maximumSharedIndex, cancellationToken)
            : [];
        var html = new StringBuilder();
        html.Append("<section class=\"sheet\"><h2>")
            .Append(E(sheetName))
            .Append("</h2><div class=\"sheet-scroll\"><table class=\"excel-grid\"><tbody>");
        foreach (var row in rows)
        {
            html.Append("<tr>");
            var columnCount = row.Count == 0 ? 1 : Math.Min(
                MaximumFastSpreadsheetColumns,
                row.Keys.Max() + 1);
            for (var column = 0; column < columnCount; column++)
            {
                var value = string.Empty;
                if (row.TryGetValue(column, out var cell))
                {
                    if (cell.Type == "s" &&
                        int.TryParse(
                            cell.Value,
                            NumberStyles.Integer,
                            CultureInfo.InvariantCulture,
                            out var index) &&
                        index >= 0 &&
                        index < sharedStrings.Count)
                    {
                        value = sharedStrings[index];
                    }
                    else
                    {
                        value = cell.Type switch
                        {
                            "b" => cell.Value == "1" ? "TRUE" : "FALSE",
                            "s" => string.Empty,
                            _ => cell.Value
                        };
                    }
                }

                html.Append("<td>").Append(E(value)).Append("</td>");
            }

            html.Append("</tr>");
        }

        if (rows.Count == 0)
        {
            html.Append("<tr><td>这个工作表没有可直接显示的数据。</td></tr>");
        }

        html.Append("</tbody></table></div></section>");
        renderedSections = 1;
        return html.ToString();
    }

    private static List<string> ReadFastSharedStrings(
        ZipArchive archive,
        int maximumIndex,
        CancellationToken cancellationToken)
    {
        var values = new List<string>();
        var entry = archive.GetEntry("xl/sharedStrings.xml");
        if (entry is null)
        {
            return values;
        }

        using var stream = entry.Open();
        using var reader = CreateXmlReader(stream);
        var value = new StringBuilder();
        var insideText = false;
        while (reader.Read() && values.Count <= maximumIndex &&
               values.Count < MaximumFastSharedStrings)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.NodeType == XmlNodeType.Element &&
                IsSpreadsheetNamespace(reader.NamespaceURI) &&
                reader.LocalName == "t")
            {
                insideText = !reader.IsEmptyElement;
            }
            else if (reader.NodeType == XmlNodeType.Text && insideText)
            {
                AppendBoundedText(value, reader.Value);
            }
            else if (reader.NodeType == XmlNodeType.EndElement &&
                     IsSpreadsheetNamespace(reader.NamespaceURI) &&
                     reader.LocalName == "t")
            {
                insideText = false;
            }
            else if (reader.NodeType == XmlNodeType.EndElement &&
                     IsSpreadsheetNamespace(reader.NamespaceURI) &&
                     reader.LocalName == "si")
            {
                values.Add(value.ToString());
                value.Clear();
            }
        }

        return values;
    }

    private static (string Path, string Name) FindFirstWorksheet(ZipArchive archive)
    {
        using var workbook = OpenEntry(archive, "xl/workbook.xml");
        var document = LoadXmlPart(workbook);
        var sheet = document.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "sheet")
            ?? throw new InvalidDataException("工作簿中没有工作表。");
        var relationshipId = sheet.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "id")?.Value;
        var name = sheet.Attributes()
            .FirstOrDefault(attribute => attribute.Name.LocalName == "name")?.Value
            ?? "工作表";
        if (string.IsNullOrWhiteSpace(relationshipId))
        {
            throw new InvalidDataException("第一张工作表缺少关系信息。");
        }

        using var relationshipsStream = OpenEntry(archive, "xl/_rels/workbook.xml.rels");
        var relationships = LoadXmlPart(relationshipsStream);
        var target = relationships.Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == "Relationship" &&
                element.Attributes().Any(attribute =>
                    attribute.Name.LocalName == "Id" &&
                    attribute.Value == relationshipId))
            ?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Target")?.Value;
        if (string.IsNullOrWhiteSpace(target))
        {
            throw new InvalidDataException("第一张工作表路径无效。");
        }

        var normalized = target.Replace('\\', '/').TrimStart('/');
        return normalized.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)
            ? (normalized, name)
            : ("xl/" + normalized.TrimStart('/'), name);
    }

    private static string? FindFirstSlidePath(ZipArchive archive)
    {
        using var presentation = OpenEntry(archive, "ppt/presentation.xml");
        var document = LoadXmlPart(presentation);
        var relationshipId = document.Descendants()
            .FirstOrDefault(element => element.Name.LocalName == "sldId")?
            .Attributes().FirstOrDefault(attribute =>
                attribute.Name.LocalName == "id" &&
                !string.IsNullOrEmpty(attribute.Name.NamespaceName))?.Value;
        if (string.IsNullOrWhiteSpace(relationshipId))
        {
            return null;
        }

        using var relationshipsStream = OpenEntry(
            archive,
            "ppt/_rels/presentation.xml.rels");
        var relationships = LoadXmlPart(relationshipsStream);
        var target = relationships.Descendants()
            .FirstOrDefault(element =>
                element.Name.LocalName == "Relationship" &&
                element.Attributes().Any(attribute =>
                    attribute.Name.LocalName == "Id" &&
                    attribute.Value == relationshipId))
            ?.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == "Target")?.Value;
        if (string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        var normalized = target.Replace('\\', '/').TrimStart('/');
        return normalized.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase)
            ? normalized
            : ("ppt/" + normalized.TrimStart('/'));
    }

    private static XDocument LoadXmlPart(Stream stream)
    {
        using var reader = CreateXmlReader(stream);
        return XDocument.Load(reader, LoadOptions.None);
    }

    private static Stream OpenEntry(ZipArchive archive, string path)
    {
        var entry = archive.GetEntry(path)
            ?? throw new InvalidDataException($"Office 文件缺少 {path}。");
        if (entry.Length > MaximumExpandedOfficeBytes)
        {
            throw new InvalidDataException("Office 文件内容过大。");
        }

        return entry.Open();
    }

    private static XmlReader CreateXmlReader(Stream stream) =>
        XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            CloseInput = true
        });

    private static void AppendBoundedText(StringBuilder target, string value)
    {
        if (target.Length >= MaximumFastTextCharacters)
        {
            return;
        }

        var room = MaximumFastTextCharacters - target.Length;
        target.Append(E(value.Length <= room ? value : value[..room]));
    }

    private static void EnsureRoom(StringBuilder target, int characters)
    {
        if (target.Length + characters <= MaximumFastTextCharacters)
        {
            return;
        }
    }

    private static string ConvertFastHtmlToText(string html)
    {
        var prepared = html
            .Replace("</p>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("</tr>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("</td>", "\t", StringComparison.OrdinalIgnoreCase)
            .Replace("<br>", "\n", StringComparison.OrdinalIgnoreCase)
            .Replace("&emsp;", "\t", StringComparison.OrdinalIgnoreCase);
        var text = new StringBuilder(prepared.Length);
        var insideTag = false;
        foreach (var character in prepared)
        {
            if (character == '<')
            {
                insideTag = true;
                continue;
            }

            if (insideTag)
            {
                if (character == '>')
                {
                    insideTag = false;
                    if (text.Length > 0 && text[^1] != '\n' && text[^1] != '\t')
                    {
                        text.Append(' ');
                    }
                }

                continue;
            }

            text.Append(character);
        }

        var decoded = WebUtility.HtmlDecode(text.ToString());
        var lines = decoded
            .Split(
                new[] { '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return string.Join('\n', lines);
    }

    private static int GetCellColumn(string reference, int fallback)
    {
        var column = 0;
        var found = false;
        foreach (var character in reference)
        {
            if (!char.IsAsciiLetter(character))
            {
                break;
            }

            found = true;
            column = column * 26 + char.ToUpperInvariant(character) - 'A' + 1;
        }

        return found ? column - 1 : fallback;
    }

    private static bool IsWordNamespace(string value) =>
        value.Contains("wordprocessingml", StringComparison.OrdinalIgnoreCase);

    private static bool IsDrawingNamespace(string value) =>
        value.Contains("drawingml", StringComparison.OrdinalIgnoreCase);

    private static bool IsSpreadsheetNamespace(string value) =>
        value.Contains("spreadsheetml", StringComparison.OrdinalIgnoreCase);

    private sealed record FastCell(string Type, string Value);
}
