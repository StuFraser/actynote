using Actynote.Core.Export;

namespace Actynote.Application.Export;

/// <summary>Text shaping the export targets share. Each platform still escapes for its own format (HTML, ADF, Markdown).</summary>
public static class PushText
{
    public static string Collapse(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public static string Clip(string s, int max) => s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";

    /// <summary>The note as Markdown (Trello cards, GitHub issues): summary, owner/due/category, the source quote and the provenance footer.</summary>
    public static string Markdown(ExportItem item)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Summary)) parts.Add(Collapse(item.Summary));

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Owner)) meta.Add("**Owner:** " + Collapse(item.Owner));
        if (!string.IsNullOrWhiteSpace(item.Due)) meta.Add("**Due:** " + Collapse(item.Due));
        if (!string.IsNullOrWhiteSpace(item.CategoryName)) meta.Add("**Category:** " + Collapse(item.CategoryName));
        if (meta.Count > 0) parts.Add(string.Join("  ·  ", meta));

        if (!string.IsNullOrWhiteSpace(item.SourceQuote))
            parts.Add("> “" + Clip(Collapse(item.SourceQuote), AzureDevOpsTarget.MaxQuote) + "”");
        parts.Add("---\n_" + Collapse(item.Provenance()) + "_");
        return string.Join("\n\n", parts);
    }

    /// <summary>The note as plain text with line breaks (Planner task descriptions).</summary>
    public static string PlainText(ExportItem item)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Summary)) parts.Add(Collapse(item.Summary));

        var meta = new List<string>();
        if (!string.IsNullOrWhiteSpace(item.Owner)) meta.Add("Owner: " + Collapse(item.Owner));
        if (!string.IsNullOrWhiteSpace(item.Due)) meta.Add("Due: " + Collapse(item.Due));
        if (!string.IsNullOrWhiteSpace(item.CategoryName)) meta.Add("Category: " + Collapse(item.CategoryName));
        if (meta.Count > 0) parts.Add(string.Join("  ·  ", meta));

        if (!string.IsNullOrWhiteSpace(item.SourceQuote))
            parts.Add("Source: “" + Clip(Collapse(item.SourceQuote), AzureDevOpsTarget.MaxQuote) + "”");
        parts.Add(Collapse(item.Provenance()));
        return string.Join("\n\n", parts);
    }
}
