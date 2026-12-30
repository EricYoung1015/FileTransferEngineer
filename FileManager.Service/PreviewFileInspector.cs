using System.IO.Compression;

namespace FileManager.Service;

public static class PreviewFileInspector
{
    private static readonly Dictionary<string, string> KnownMimeTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".pdf"] = "application/pdf",
            [".doc"] = "application/msword",
            [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            [".docm"] = "application/vnd.ms-word.document.macroEnabled.12",
            [".rtf"] = "application/rtf",
            [".odt"] = "application/vnd.oasis.opendocument.text",
            [".xls"] = "application/vnd.ms-excel",
            [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            [".xlsm"] = "application/vnd.ms-excel.sheet.macroEnabled.12",
            [".ods"] = "application/vnd.oasis.opendocument.spreadsheet",
            [".ppt"] = "application/vnd.ms-powerpoint",
            [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            [".pptm"] = "application/vnd.ms-powerpoint.presentation.macroEnabled.12",
            [".odp"] = "application/vnd.oasis.opendocument.presentation",
            [".zip"] = "application/zip",
            [".rar"] = "application/vnd.rar",
            [".7z"] = "application/x-7z-compressed",
            [".apk"] = "application/vnd.android.package-archive",
            [".txt"] = "text/plain",
            [".log"] = "text/plain",
            [".md"] = "text/markdown",
            [".csv"] = "text/csv",
            [".json"] = "application/json",
            [".xml"] = "application/xml",
            [".html"] = "text/html",
            [".htm"] = "text/html",
            [".css"] = "text/css",
            [".js"] = "text/javascript",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".png"] = "image/png",
            [".gif"] = "image/gif",
            [".bmp"] = "image/bmp",
            [".webp"] = "image/webp",
            [".svg"] = "image/svg+xml",
            [".mp3"] = "audio/mpeg",
            [".wav"] = "audio/wav",
            [".m4a"] = "audio/mp4",
            [".flac"] = "audio/flac",
            [".aac"] = "audio/aac",
            [".ogg"] = "audio/ogg",
            [".amr"] = "audio/amr",
            [".mp4"] = "video/mp4",
            [".m4v"] = "video/mp4",
            [".mkv"] = "video/x-matroska",
            [".webm"] = "video/webm",
            [".mov"] = "video/quicktime",
            [".avi"] = "video/x-msvideo",
            [".3gp"] = "video/3gpp",
            [".tar"] = "application/x-tar",
            [".gz"] = "application/gzip"
        };

    private static readonly HashSet<string> PlainTextExtensions =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ".txt", ".log", ".md", ".markdown", ".json", ".xml", ".config", ".ini",
            ".yaml", ".yml", ".cs", ".xaml", ".css", ".js", ".mjs", ".ts", ".java",
            ".kt", ".py", ".c", ".h", ".cpp", ".hpp", ".sql", ".sh", ".bat",
            ".html", ".htm", ".svg"
        };

    public static string GetMimeType(string path)
    {
        var extension = Path.GetExtension(path);
        return KnownMimeTypes.TryGetValue(extension, out var mimeType)
            ? mimeType
            : "application/octet-stream";
    }

    public static PreviewFileType Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var extension = Path.GetExtension(path).ToLowerInvariant();
        Span<byte> header = stackalloc byte[512];
        int headerLength;
        using (var stream = new FileStream(
                   path,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.Read,
                   bufferSize: 512,
                   FileOptions.SequentialScan))
        {
            headerLength = stream.Read(header);
        }

        var bytes = header[..headerLength];
        var pdfHeader = bytes.IndexOf("%PDF-"u8);
        if (pdfHeader >= 0)
        {
            return Result(PreviewCategory.Pdf, PreviewAvailability.BuiltIn, ".pdf",
                "PDF 文档", "application/pdf");
        }

        var imageMime = DetectImageMime(bytes);
        if (imageMime is not null)
        {
            return Result(
                PreviewCategory.Image,
                PreviewAvailability.BuiltIn,
                extension is ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp"
                    ? extension
                    : ExtensionForMime(imageMime),
                "图片",
                imageMime);
        }

        if (LooksLikeZip(bytes))
        {
            return InspectZip(path, extension);
        }

        if (extension == ".apk")
        {
            return Result(PreviewCategory.Package, PreviewAvailability.ExternalOnly, ".apk",
                "Android 安装包", "application/vnd.android.package-archive");
        }

        if (extension == ".csv" && (bytes.Length == 0 || LooksLikeText(bytes)))
        {
            return Result(PreviewCategory.Csv, PreviewAvailability.BuiltIn, ".csv",
                "CSV 表格", "text/csv");
        }

        if ((PlainTextExtensions.Contains(extension) &&
             (bytes.Length == 0 || LooksLikeText(bytes))) ||
            LooksLikeText(bytes))
        {
            return Result(PreviewCategory.Text, PreviewAvailability.BuiltIn,
                extension.Length == 0 ? ".txt" : extension, "文本文件",
                GetMimeType(path) == "application/octet-stream" ? "text/plain" : GetMimeType(path));
        }

        return InspectByExtension(extension);
    }

    private static PreviewFileType InspectZip(string path, string extension)
    {
        if (extension is ".odt" or ".ods" or ".odp")
        {
            var category = extension switch
            {
                ".odt" => PreviewCategory.Word,
                ".ods" => PreviewCategory.Spreadsheet,
                _ => PreviewCategory.Presentation
            };
            return Result(
                category,
                PreviewAvailability.ExternalOnly,
                extension,
                extension switch
                {
                    ".odt" => "文字处理文档",
                    ".ods" => "电子表格",
                    _ => "演示文稿"
                },
                KnownMimeTypes[extension]);
        }

        try
        {
            using var archive = ZipFile.OpenRead(path);
            var names = archive.Entries
                .Take(2_000)
                .Select(entry => entry.FullName.Replace('\\', '/'))
                .ToArray();
            var hasContentTypes = names.Any(name =>
                string.Equals(name, "[Content_Types].xml", StringComparison.OrdinalIgnoreCase));

            if (hasContentTypes && names.Any(name =>
                    name.StartsWith("word/", StringComparison.OrdinalIgnoreCase)))
            {
                return Result(PreviewCategory.Word, PreviewAvailability.BuiltIn, ".docx",
                    "Word 文档", KnownMimeTypes[".docx"]);
            }

            if (hasContentTypes && names.Any(name =>
                    name.StartsWith("xl/", StringComparison.OrdinalIgnoreCase)))
            {
                return Result(PreviewCategory.Spreadsheet, PreviewAvailability.BuiltIn, ".xlsx",
                    "Excel 表格", KnownMimeTypes[".xlsx"]);
            }

            if (hasContentTypes && names.Any(name =>
                    name.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase)))
            {
                return Result(PreviewCategory.Presentation, PreviewAvailability.BuiltIn, ".pptx",
                    "PowerPoint 演示文稿", KnownMimeTypes[".pptx"]);
            }

            var isApk = extension == ".apk" ||
                        (names.Any(name => name == "AndroidManifest.xml") &&
                         names.Any(name =>
                             name == "classes.dex" ||
                             name.StartsWith("res/", StringComparison.OrdinalIgnoreCase)));
            if (isApk)
            {
                return Result(PreviewCategory.Package, PreviewAvailability.ExternalOnly, ".apk",
                    "Android 安装包", KnownMimeTypes[".apk"]);
            }

            return Result(PreviewCategory.Zip, PreviewAvailability.BuiltIn, ".zip",
                "ZIP 压缩包", KnownMimeTypes[".zip"]);
        }
        catch (InvalidDataException)
        {
            return extension switch
            {
                ".apk" => Result(PreviewCategory.Package, PreviewAvailability.ExternalOnly, ".apk",
                    "Android 安装包", KnownMimeTypes[".apk"]),
                _ => Result(PreviewCategory.Zip, PreviewAvailability.BuiltIn, ".zip",
                    "ZIP 压缩包", KnownMimeTypes[".zip"])
            };
        }
    }

    private static PreviewFileType InspectByExtension(string extension)
    {
        return extension switch
        {
            ".docx" => Result(PreviewCategory.Word, PreviewAvailability.BuiltIn, ".docx",
                "Word 文档", KnownMimeTypes[".docx"]),
            ".xlsx" => Result(PreviewCategory.Spreadsheet, PreviewAvailability.BuiltIn, ".xlsx",
                "Excel 表格", KnownMimeTypes[".xlsx"]),
            ".pptx" => Result(PreviewCategory.Presentation, PreviewAvailability.BuiltIn, ".pptx",
                "PowerPoint 演示文稿", KnownMimeTypes[".pptx"]),
            ".doc" or ".docm" or ".rtf" or ".odt" =>
                External(extension, "文字处理文档"),
            ".xls" or ".xlsm" or ".ods" =>
                External(extension, "电子表格"),
            ".ppt" or ".pptm" or ".odp" =>
                External(extension, "演示文稿"),
            ".rar" or ".7z" or ".tar" or ".gz" =>
                External(extension, "压缩包", PreviewCategory.Archive),
            ".apk" => Result(PreviewCategory.Package, PreviewAvailability.ExternalOnly, ".apk",
                "Android 安装包", KnownMimeTypes[".apk"]),
            ".mp3" or ".wav" or ".m4a" or ".flac" or ".aac" or ".ogg" or ".amr" =>
                External(extension, "音频", PreviewCategory.Audio),
            ".mp4" or ".mkv" or ".webm" or ".mov" or ".m4v" or ".avi" or ".3gp" =>
                External(extension, "视频", PreviewCategory.Video),
            _ => Result(
                PreviewCategory.Other,
                PreviewAvailability.ExternalOnly,
                extension,
                "文件",
                "application/octet-stream")
        };
    }

    private static PreviewFileType External(
        string extension,
        string description,
        PreviewCategory category = PreviewCategory.Other)
    {
        return Result(
            category,
            PreviewAvailability.ExternalOnly,
            extension,
            description,
            GetMimeType("file" + extension));
    }

    private static PreviewFileType Result(
        PreviewCategory category,
        PreviewAvailability availability,
        string extension,
        string description,
        string mimeType)
    {
        return new PreviewFileType(category, availability, mimeType, description, extension);
    }

    private static string? DetectImageMime(ReadOnlySpan<byte> header)
    {
        if (StartsWith(header, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }

        if (StartsWith(header, [0xFF, 0xD8, 0xFF]))
        {
            return "image/jpeg";
        }

        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }

        if (header.StartsWith("BM"u8))
        {
            return "image/bmp";
        }

        if (header.Length >= 12 && header[..4].SequenceEqual("RIFF"u8) &&
            header.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }

        return null;
    }

    private static string ExtensionForMime(string mime) => mime switch
    {
        "image/png" => ".png",
        "image/jpeg" => ".jpg",
        "image/gif" => ".gif",
        "image/bmp" => ".bmp",
        "image/webp" => ".webp",
        _ => ".img"
    };

    private static bool LooksLikeZip(ReadOnlySpan<byte> header) =>
        header.Length >= 4 &&
        header[0] == (byte)'P' &&
        header[1] == (byte)'K' &&
        (header[2] == 3 || header[2] == 5 || header[2] == 7) &&
        (header[3] == 4 || header[3] == 6 || header[3] == 8);

    private static bool LooksLikeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0)
        {
            return false;
        }

        if (bytes.Length >= 2 &&
            ((bytes[0] == 0xFF && bytes[1] == 0xFE) ||
             (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            return true;
        }

        var controlCharacters = 0;
        foreach (var value in bytes)
        {
            if (value == 0)
            {
                return false;
            }

            if (value < 0x09 || (value > 0x0D && value < 0x20))
            {
                controlCharacters++;
            }
        }

        return controlCharacters * 20 < bytes.Length;
    }

    private static bool StartsWith(ReadOnlySpan<byte> source, ReadOnlySpan<byte> prefix) =>
        source.StartsWith(prefix);

    private static bool StartsWith(ReadOnlySpan<byte> source, ReadOnlySpan<char> prefix)
    {
        Span<byte> encoded = stackalloc byte[prefix.Length];
        for (var index = 0; index < prefix.Length; index++)
        {
            encoded[index] = (byte)prefix[index];
        }

        return source.StartsWith(encoded);
    }
}

