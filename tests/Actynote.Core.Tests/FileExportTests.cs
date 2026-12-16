using System.IO.Compression;
using System.Text;
using Actynote.Core.Contracts;
using Actynote.Core.Export;
using Actynote.Core.Extraction;

namespace Actynote.Core.Tests;

public class FileExportTests
{
    private static ActionItemDto Note(string title, string? owner = null, string? due = null, string? summary = null,
        int sort = 0, Guid? mergedInto = null, string code = "N-ABC234", params string[] quotes) =>
        new(Guid.NewGuid(), title, summary, owner, due, null, false, sort,
            quotes.Select((q, i) => new EvidenceDto($"S{i + 1}", q, 0, q.Length, MatchQuality.Exact)).ToList(),
            MergedIntoId: mergedInto, Code: code);

    [Fact]
    public void Markdown_has_a_heading_per_note_with_details_and_quotes()
    {
        var md = FileExport.BuildMarkdown("Team call", "Follow ups",
            [Note("Ring Sam", "Priya", "Friday", "About the rota.", 0, null, "N-ABC234", "Priya will ring Sam.\nBy Friday.")]);

        Assert.StartsWith("# Action items: Follow ups\n\nFrom “Team call” · 1 item\n", md);
        Assert.Contains("## 1. Ring Sam  `N-ABC234`\n", md);
        Assert.Contains("- **Owner:** Priya\n- **Due:** Friday\n", md);
        Assert.Contains("\nAbout the rota.\n", md);
        Assert.Contains("> Priya will ring Sam.\n> By Friday.\n", md);
    }

    [Fact]
    public void Merged_notes_are_left_out_and_order_follows_the_board()
    {
        var keep = Note("Second", sort: 2);
        var first = Note("First", sort: 1);
        var merged = Note("Dupe", sort: 0, mergedInto: keep.Id);

        var rows = FileExport.Rows("W", "C", [keep, first, merged]);

        Assert.Equal(["First", "Second"], rows.Skip(1).Select(r => r[1]));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a,b", "\"a,b\"")]
    [InlineData("say \"hi\"", "\"say \"\"hi\"\"\"")]
    [InlineData("two\nlines", "\"two\nlines\"")]
    [InlineData("=SUM(A1)", "'=SUM(A1)")]
    [InlineData("-5 days", "'-5 days")]
    [InlineData("@cmd", "'@cmd")]
    [InlineData("", "")]
    public void Csv_cells_are_quoted_and_formulas_neutralised(string input, string expected) =>
        Assert.Equal(expected, FileExport.CsvCell(input));

    [Fact]
    public void Csv_has_a_header_row_and_a_utf8_bom()
    {
        var file = FileExport.Csv("W", "C", [Note("Ring Sam", "Priya", quotes: "q")]);

        Assert.Equal([0xEF, 0xBB, 0xBF], file.Content.Take(3));
        var text = Encoding.UTF8.GetString(file.Content, 3, file.Content.Length - 3);
        Assert.StartsWith("Ref,Title,Summary,Owner,Due,Source quote,Category,Workspace\r\n", text);
        Assert.Contains("N-ABC234,Ring Sam,,Priya,,q,C,W\r\n", text);
        Assert.Equal("W - C.csv", file.FileName);
    }

    [Fact]
    public void File_names_drop_characters_file_systems_reject()
    {
        Assert.Equal("Q3 plan v2 - Ops.md", FileExport.FileName("Q3 plan: v2?", "Ops/", "md"));
        Assert.Equal("action-items.csv", FileExport.FileName("", " ", "csv"));
        Assert.Equal("Only title.csv", FileExport.FileName("Only title", "", "csv"));
        Assert.True(FileExport.FileName(new string('x', 300), "c", "xlsx").Length <= 105);
    }

    [Fact]
    public void Xlsx_is_a_zip_with_the_expected_parts_and_the_notes_as_text()
    {
        var file = FileExport.Xlsx("Team & co", "Follow/ups", [Note("Ring <Sam>", "Priya", quotes: "He said \"go\"\u0001")]);

        using var zip = new ZipArchive(new MemoryStream(file.Content));
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        foreach (var part in new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml", "xl/worksheets/sheet1.xml" })
            Assert.Contains(part, names);

        string Read(string n) { using var r = new StreamReader(zip.GetEntry(n)!.Open()); return r.ReadToEnd(); }
        var sheet = Read("xl/worksheets/sheet1.xml");
        Assert.Contains("Ring &lt;Sam&gt;", sheet);
        Assert.Contains("He said &quot;go&quot;", sheet);
        Assert.False(sheet.Contains('\u0001'));
        Assert.Contains("name=\"Follow ups\"", Read("xl/workbook.xml"));
        // Every part must be well-formed XML or Excel reports a corrupt file.
        foreach (var e in zip.Entries) System.Xml.Linq.XDocument.Parse(Read(e.FullName));
        Assert.Equal("Team & co - Follow_ups".Replace('_', ' ').Replace("/", " "), Path.GetFileNameWithoutExtension(file.FileName).Replace("  ", " "));
    }
}
