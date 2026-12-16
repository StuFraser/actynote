using Actynote.Core.Codes;
using Actynote.Core.Integrations;
using Actynote.Core.Contracts;
using Actynote.Data.Entities;
using CoreSegment = Actynote.Core.Segmentation.Segment;

namespace Actynote.Application.Services;

public static class Mapping
{
    public static WorkspaceDto ToDto(this Workspace w) => new(
        w.Id, w.Title, w.SourceText, w.Strategy, w.IsArchived, w.CreatedAt,
        w.Segments.OrderBy(s => s.Ordinal).Select(s => new SegmentDto(s.Id, s.Label, s.Start, s.End)).ToList(),
        ShortCode.ForWorkspace(w.Code));

    public static WorkspaceSummaryDto ToSummaryDto(this Workspace w, int actionItemCount) =>
        new(w.Id, w.Title, w.IsArchived, actionItemCount, w.CreatedAt, w.UpdatedAt, ShortCode.ForWorkspace(w.Code));

    public static ActionItemDto ToDto(this ActionItem a, IReadOnlyList<Guid>? possibleDuplicates = null) => new(
        a.Id, a.Title, a.Summary, a.Owner, a.Due, a.CategoryId, a.IsManual, a.SortOrder,
        a.Evidence.OrderBy(e => e.Start)
            .Select(e => new EvidenceDto(e.Segment?.Label ?? "", e.Quote, e.Start, e.End, e.MatchQuality))
            .ToList(),
        a.Colour, a.MergedIntoId, possibleDuplicates ?? [], ShortCode.ForNote(a.Code));

    public static AiModelDto ToDto(this AiModel m) => new(
        m.Id, m.AiProviderId, m.ModelId, m.DisplayName, m.ContextTokens, m.ResponseFormat, m.IsDefault, m.Thinking);

    public static AiProviderDto ToDto(this AiProvider p) => new(
        p.Id, p.Name, p.BaseUrl, !string.IsNullOrEmpty(p.ApiKeyEncrypted), p.TimeoutSeconds,
        p.Models.OrderBy(m => m.ModelId).Select(m => m.ToDto()).ToList());

    public static IntegrationDto ToDto(this Integration i) => new(
        i.Id, i.Platform,
        i.Name,
        System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(i.SettingsJson) ?? [],
        i.SecretKeys, i.CreatedAt);

    public static CategoryDto ToDto(this Category c) => new(c.Id, c.Name, c.Colour, c.SortOrder);

    public static ExtractionRunDto ToDto(this ExtractionRun r) => new(
        r.Id, r.WorkspaceId, r.Status, r.Model, r.PromptTokens, r.CompletionTokens, r.ActionItemCount,
        r.Error, r.Warnings, r.CreatedAt, r.CompletedAt, r.Phase, r.WindowIndex, r.WindowCount, r.AiModelId, r.MergeLevel, r.Detail);

    /// <summary>Rebuilds core segments (with text) from stored boundaries and the canonical source.</summary>
    public static IReadOnlyList<CoreSegment> ToCoreSegments(this Workspace w) =>
        w.Segments.OrderBy(s => s.Ordinal)
            .Select(s =>
            {
                var text = w.SourceText[s.Start..s.End];
                return new CoreSegment(s.Label, s.Ordinal, s.Start, s.End, text, s.TokenEstimate);
            })
            .ToList();
}
