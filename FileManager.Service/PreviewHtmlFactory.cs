using System.Net;
using System.Text;
using FileManager.Service;

namespace FileManager.Service;

public static class PreviewHtmlFactory
{
    public static string BuildCsv(CsvPreview preview)
    {
        var html = new StringBuilder("""
            <!doctype html><html lang="zh-CN"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <style>
            html,body{margin:0;background:#eef0f3;color:#20242a;font:13px/1.45 system-ui,sans-serif}
            body{padding:12px}.note{max-width:100%;margin:0 0 10px;padding:10px;background:#fff9e8;border:1px solid #d9cda9;border-radius:9px;color:#5d4a17}
            .scroll{overflow:auto;max-width:100%;max-height:calc(100vh - 70px);background:#fff;border:1px solid #cbd0d7}
            table{border-collapse:collapse;table-layout:auto}td{min-width:88px;max-width:360px;padding:5px 8px;border:1px solid #d9dde3;vertical-align:top;white-space:pre-wrap;overflow-wrap:anywhere}
            tr:first-child td{position:sticky;top:0;z-index:1;background:#f1f3f6;font-weight:650}
            </style></head><body>
            """);
        html.Append("<div class=\"scroll\"><table><tbody>");
        for (var rowIndex = 0; rowIndex < preview.Rows.Count; rowIndex++)
        {
            var row = preview.Rows[rowIndex];
            html.Append("<tr>");
            foreach (var value in row)
            {
                html.Append("<td>").Append(E(value)).Append("</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</tbody></table></div></body></html>");
        return html.ToString();
    }

    private static string E(string value) => WebUtility.HtmlEncode(value);
}

