using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Actynote.Core.Contracts;

namespace Actynote.Core.Export;

/// <summary>A finished download: the bytes, a suggested file name and the media type.</summary>
public sealed record ExportFile(string FileName, string ContentType, byte[] Content);

/// <summary>
/// The "lite" file exports (Markdown, CSV, Excel) for one group of notes. Pure and browser-safe: built on the client from the notes
/// already on screen, so nothing is sent anywhere. Merged notes are left out (they are duplicates folded into another note) and
/// the order follows the board, the same rules as the email export.
/// </summary>
public static class FileExport
{
    public const string MarkdownType = "text/markdown;charset=utf-8";
    public const string CsvType = "text/csv;charset=utf-8";
    public const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static readonly string[] Headers = ["Ref", "Title", "Summary", "Owner", "Due", "Source quote", "Category", "Workspace"];

    public static ExportFile Markdown(string workspaceTitle, string scopeName, IEnumerable<ActionItemDto> notes) =>
        new(FileName(workspaceTitle, scopeName, "md"), MarkdownType, new UTF8Encoding(false).GetBytes(BuildMarkdown(workspaceTitle, scopeName, notes)));

    public static ExportFile Csv(string workspaceTitle, string scopeName, IEnumerable<ActionItemDto> notes) =>
        // The BOM makes Excel read the file as UTF-8 instead of guessing a legacy code page and mangling accents and quotes.
        new(FileName(workspaceTitle, scopeName, "csv"), CsvType, new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(BuildCsv(workspaceTitle, scopeName, notes))).ToArray());

    public static ExportFile Xlsx(string workspaceTitle, string scopeName, IEnumerable<ActionItemDto> notes) =>
        new(FileName(workspaceTitle, scopeName, "xlsx"), XlsxType, XlsxWriter.Write(scopeName, Rows(workspaceTitle, scopeName, notes)));

    // ---- Markdown ----

    public static string BuildMarkdown(string workspaceTitle, string scopeName, IEnumerable<ActionItemDto> notes)
    {
        var list = EmailExport.Shareable(notes);
        var sb = new StringBuilder();
        sb.Append("# Action items: ").Append(Line(scopeName)).Append('\n').Append('\n');
        sb.Append("From “").Append(Line(workspaceTitle)).Append("” · ").Append(list.Count == 1 ? "1 item" : $"{list.Count} items").Append('\n');

        for (int i = 0; i < list.Count; i++)
        {
            var n = list[i];
            sb.Append('\n').Append("## ").Append(i + 1).Append(". ").Append(Line(n.Title));
            if (Ref(n) is { Length: > 0 } r) sb.Append("  `").Append(r).Append('`');
            sb.Append('\n');

            var meta = new List<string>();
            if (!string.IsNullOrWhiteSpace(n.Owner)) meta.Add("- **Owner:** " + Line(n.Owner));
            if (!string.IsNullOrWhiteSpace(n.Due)) meta.Add("- **Due:** " + Line(n.Due));
            if (meta.Count > 0) sb.Append('\n').Append(string.Join('\n', meta)).Append('\n');

            if (!string.IsNullOrWhiteSpace(n.Summary)) sb.Append('\n').Append(n.Summary.Trim().Replace("\r\n", "\n")).Append('\n');

            foreach (var e in n.Evidence.Where(e => !string.IsNullOrWhiteSpace(e.Quote)))
            {
                sb.Append('\n');
                foreach (var l in e.Quote.Trim().Replace("\r\n", "\n").Split('\n')) sb.Append("> ").Append(l.TrimEnd()).Append('\n');
            }
        }
        return sb.ToString();
    }

    // ---- CSV / Excel rows ----

    /// <summary>The header row then one row per note; shared by CSV and Excel so they always agree.</summary>
    public static IReadOnlyList<string[]> Rows(string workspaceTitle, string scopeName, IEnumerable<ActionItemDto> notes) =>
        [Headers, .. EmailExport.Shareable(notes).Select(n => new[]
        {
            Ref(n), n.Title.Trim(), n.Summary?.Trim() ?? "", n.Owner?.Trim() ?? "", n.Due?.Trim() ?? "",
            string.Join("\n\n", n.Evidence.Select(e => e.Quote.Trim()).Where(q => q.Length > 0)),
            scopeName, workspaceTitle,
        })];

    public static string BuildCsv(string workspaceTitle, string scopeName, IEnumerable<ActionItemDto> notes) =>
        string.Join("\r\n", Rows(workspaceTitle, scopeName, notes).Select(r => string.Join(',', r.Select(CsvCell)))) + "\r\n";

    /// <summary>
    /// Quotes a cell when needed. A cell starting with = + - or @ is read as a formula by Excel and friends, and note text comes
    /// from documents and a language model, so it is prefixed with an apostrophe to keep it as plain text.
    /// </summary>
    public static string CsvCell(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r') value = "'" + value;
        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    // ---- names ----

    /// <summary>"Workspace - Category.ext", cleaned of characters that file systems reject.</summary>
    public static string FileName(string workspaceTitle, string scopeName, string extension)
    {
        var parts = new[] { workspaceTitle, scopeName }.Select(p => Regex.Replace(p, @"[\\/:*?""<>|\p{Cc}]+", " ").Trim()).Where(p => p.Length > 0);
        var stem = string.Join(" - ", parts);
        stem = Regex.Replace(stem, @"\s+", " ").Trim(' ', '.');
        if (stem.Length > 100) stem = stem[..100].TrimEnd(' ', '.');
        return (stem.Length == 0 ? "action-items" : stem) + "." + extension;
    }

    /// <summary>The note's reference as shown in the app. <c>ActionItemDto.Code</c> is already display-formatted (N-xxxxxx).</summary>
    private static string Ref(ActionItemDto n) => n.Code.Trim();

    private static string Line(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>
/// A minimal .xlsx writer: one sheet, text cells, a bold header row, wrapped text and sensible column widths. An .xlsx is a zip of XML
/// parts, so this needs only System.IO.Compression (available in the browser) and no spreadsheet library.
/// </summary>
public static class XlsxWriter
{
    private static readonly int[] Widths = [11, 40, 60, 16, 16, 70, 18, 28];

    public static byte[] Write(string sheetName, IReadOnlyList<string[]> rows)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
            Add(zip, "_rels/.rels",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Add(zip, "xl/workbook.xml",
                $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="{Escape(SheetName(sheetName))}" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            Add(zip, "xl/_rels/workbook.xml.rels",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
            // Style 0 = default, 1 = bold header, 2 = wrapped, top-aligned body text.
            Add(zip, "xl/styles.xml",
                """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"><alignment vertical="top"/></xf><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment vertical="top" wrapText="1"/></xf></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""");
            Add(zip, "xl/worksheets/sheet1.xml", Sheet(rows));
        }
        return ms.ToArray();
    }

    private static string Sheet(IReadOnlyList<string[]> rows)
    {
        var sb = new StringBuilder("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">""");
        sb.Append("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews>""");
        sb.Append("<cols>");
        for (int c = 0; c < Widths.Length; c++) sb.Append($"""<col min="{c + 1}" max="{c + 1}" width="{Widths[c]}" customWidth="1"/>""");
        sb.Append("</cols><sheetData>");
        for (int r = 0; r < rows.Count; r++)
        {
            sb.Append($"""<row r="{r + 1}">""");
            for (int c = 0; c < rows[r].Length; c++)
            {
                var text = Clean(rows[r][c]);
                if (text.Length == 0) continue;
                sb.Append($"""<c r="{Column(c)}{r + 1}" s="{(r == 0 ? 1 : 2)}" t="inlineStr"><is><t xml:space="preserve">{Escape(text)}</t></is></c>""");
            }
            sb.Append("</row>");
        }
        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    private static void Add(ZipArchive zip, string name, string xml)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var s = entry.Open();
        s.Write(new UTF8Encoding(false).GetBytes(xml));
    }

    private static string Column(int index) => ((char)('A' + index)).ToString(); // fewer than 26 columns

    private static string Escape(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    /// <summary>Control characters other than tab and newline are not allowed in XML, and Excel caps a cell at 32,767 characters.</summary>
    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Replace("\r\n", "\n").Replace('\r', '\n'))
            if (ch is '\t' or '\n' || (ch >= ' ' && ch is not ('\uFFFE' or '\uFFFF'))) sb.Append(ch);
        return sb.Length <= 32767 ? sb.ToString() : sb.ToString(0, 32767);
    }

    /// <summary>Sheet names: 31 characters at most, none of  [ ] : * ? / \, and not empty.</summary>
    private static string SheetName(string name)
    {
        var cleaned = Regex.Replace(name, @"[\[\]:*?/\\]+", " ").Trim();
        if (cleaned.Length > 31) cleaned = cleaned[..31].TrimEnd();
        return cleaned.Length == 0 ? "Action items" : cleaned;
    }
}
