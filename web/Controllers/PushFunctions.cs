using System.Text.Json;
using Actynote.Application.Export;
using Actynote.Core.Codes;
using Actynote.Core.Export;
using Actynote.Data;
using Actynote.Data.Entities;
using Actynote.Data.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Actynote.Web.Controllers;

[ApiController]
[Route("api")]
// Pushing notes to a saved connection. Notes are loaded here from their ids (owner-filtered), so a client can only push content it owns.
public sealed class PushFunctions(ActynoteDbContext db, SecretProtector secrets, IEnumerable<IExportTarget> targets) : ControllerBase
{
    [HttpGet("integrations/{id:guid}/push-options")]
    public async Task<IActionResult> Options(
         Guid id, CancellationToken ct)
    {
        var resolved = await Resolve(id, ct);
        if (resolved.Error is not null) return resolved.Error;
        var options = await resolved.Target!.GetOptionsAsync(resolved.Connection!, Request.Query["scope"].ToString(), ct);
        return new OkObjectResult(options with
        {
            Error = resolved.Connection!.RedactSecrets(options.Error),
            ItemTypes = options.ItemTypes.Select(x => x with
            {
                Value = resolved.Connection.RedactSecrets(x.Value) ?? "",
                Label = resolved.Connection.RedactSecrets(x.Label) ?? "",
            }).ToList(),
            Scopes = options.Scopes?.Select(x => x with
            {
                Value = resolved.Connection.RedactSecrets(x.Value) ?? "",
                Label = resolved.Connection.RedactSecrets(x.Label) ?? "",
            }).ToList(),
            Scope = resolved.Connection.RedactSecrets(options.Scope),
            DefaultItemType = resolved.Connection.RedactSecrets(options.DefaultItemType),
        });
    }

    [HttpPost("integrations/{id:guid}/push")]
    public async Task<IActionResult> Push(
         Guid id, CancellationToken ct)
    {
        var body = await ApiHttp.ReadBody<PushRequest>(Request, ct);
        if (body is null) return new BadRequestObjectResult("Expected JSON body with workspaceId, noteIds and itemType.");
        var noteIds = body.NoteIds?.Distinct().ToList() ?? [];
        if (noteIds.Count == 0) return new BadRequestObjectResult("Choose at least one note.");
        if (noteIds.Count > PushSupport.MaxNotes) return new BadRequestObjectResult($"Push at most {PushSupport.MaxNotes} notes at a time.");
        if (string.IsNullOrWhiteSpace(body.ItemType) || body.ItemType.Length > 200) return new BadRequestObjectResult("Choose what to create (e.g. Task).");

        var resolved = await Resolve(id, ct);
        if (resolved.Error is not null) return resolved.Error;

        var scope = string.IsNullOrWhiteSpace(body.Scope) ? null : body.Scope.Trim();
        if (resolved.Target!.ScopeLabel is { } label && scope is null) return new BadRequestObjectResult($"Choose a {label.ToLowerInvariant()}.");
        if (scope is { Length: > 200 } || body.AreaPath is { Length: > 500 }) return new BadRequestObjectResult("The project or area path is too long.");
        var choices = new PushChoices(body.ItemType.Trim(), scope, string.IsNullOrWhiteSpace(body.AreaPath) ? null : body.AreaPath.Trim());

        var workspace = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Id == body.WorkspaceId, ct);
        if (workspace is null) return new NotFoundResult();

        var notes = (await db.ActionItems
            .Include(a => a.Category).Include(a => a.Evidence).ThenInclude(e => e.Segment)
            .Where(a => a.WorkspaceId == workspace.Id && a.MergedIntoId == null && noteIds.Contains(a.Id))
            .ToListAsync(ct)).ToDictionary(a => a.Id);
        var already = (await db.NotePushes.Where(p => p.IntegrationId == id && p.Scope == scope && noteIds.Contains(p.ActionItemId)).ToListAsync(ct))
            .GroupBy(p => p.ActionItemId).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.PushedAt).First());

        var outcomes = new List<PushOutcome>();
        string? stopped = null;
        foreach (var noteId in noteIds)
        {
            if (!notes.TryGetValue(noteId, out var note)) { outcomes.Add(Fail(noteId, "That note no longer exists, or was merged into another.")); continue; }
            if (stopped is not null) { outcomes.Add(Fail(noteId, "Not attempted: " + stopped)); continue; }
            if (!body.Repush && already.TryGetValue(noteId, out var prior))
            {
                outcomes.Add(new(noteId, false, prior.ExternalId, prior.ExternalUrl, "Already pushed."));
                continue;
            }

            try
            {
                var outcome = await resolved.Target!.PushAsync(resolved.Connection!, ToItem(note, workspace, body.IncludeSource), choices, ct);
                outcome = outcome with
                {
                    ExternalId = resolved.Connection!.RedactSecrets(outcome.ExternalId),
                    Url = resolved.Connection.RedactSecrets(outcome.Url),
                    Error = resolved.Connection.RedactSecrets(outcome.Error),
                };
                outcomes.Add(outcome);
                if (outcome.Ok)
                    db.NotePushes.Add(new NotePush
                    {
                        Id = Guid.NewGuid(), ActionItemId = noteId, IntegrationId = id, ExternalId = outcome.ExternalId!,
                        ExternalUrl = outcome.Url, ItemType = choices.ItemType, Scope = scope, PushedAt = DateTimeOffset.UtcNow,
                    });
            }
            catch (ExportAuthException ex)
            {
                stopped = resolved.Connection!.RedactSecrets(ex.Message);
                outcomes.Add(Fail(noteId, stopped ?? "The external service rejected the request."));
            }
        }
        await db.SaveChangesAsync(ct);   // keep records of what did get created even if later notes failed
        return new OkObjectResult(new PushResponse(outcomes));
    }

    [HttpGet("workspaces/{id:guid}/pushes")]
    public async Task<IActionResult> ListPushes(
         Guid id, CancellationToken ct)
    {
        if (!await db.Workspaces.AnyAsync(w => w.Id == id, ct)) return new NotFoundResult();
        var noteIds = db.ActionItems.Where(a => a.WorkspaceId == id).Select(a => a.Id);
        var rows = await db.NotePushes.AsNoTracking().Where(p => noteIds.Contains(p.ActionItemId)).ToListAsync(ct);
        return new OkObjectResult(rows.OrderByDescending(p => p.PushedAt)
            .Select(p => new NotePushDto(p.ActionItemId, p.IntegrationId, p.ExternalId, p.ExternalUrl, p.ItemType, p.PushedAt, p.Scope)));
    }

    private static PushOutcome Fail(Guid noteId, string error) => new(noteId, false, null, null, error);

    private static ExportItem ToItem(ActionItem n, Workspace workspace, bool includeSource)
    {
        var first = includeSource ? n.Evidence.OrderBy(e => e.Segment?.Ordinal ?? int.MaxValue).ThenBy(e => e.Start).FirstOrDefault() : null;
        return new(n.Id, n.Title, n.Summary, n.Owner, n.Due, first?.Quote, n.Category?.Name, workspace.Title,
            ShortCode.ForNote(n.Code), ShortCode.ForWorkspace(workspace.Code), workspace.CreatedAt);
    }

    private sealed record Resolved(IExportTarget? Target, TargetConnection? Connection, IActionResult? Error);

    private async Task<Resolved> Resolve(Guid id, CancellationToken ct)
    {
        var i = await db.Integrations.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (i is null) return new(null, null, new NotFoundResult());
        var target = targets.FirstOrDefault(t => t.Platform == i.Platform);
        if (target is null) return new(null, null, new BadRequestObjectResult($"Pushing to {i.Platform} isn't supported yet."));
        try
        {
            var settings = JsonSerializer.Deserialize<Dictionary<string, string>>(i.SettingsJson) ?? [];
            var secretValues = string.IsNullOrEmpty(i.SecretsEncrypted)
                ? []
                : JsonSerializer.Deserialize<Dictionary<string, string>>(secrets.Unprotect(i.SecretsEncrypted)) ?? [];
            var connection = new TargetConnection(settings, secretValues);

            // Expiring credentials (OAuth) are renewed here and the new ones saved, so every caller gets a usable connection.
            if (await target.RefreshSecretsAsync(connection, ct) is { } renewed)
            {
                i.SecretsEncrypted = secrets.Protect(JsonSerializer.Serialize(renewed));
                i.SecretKeys = renewed.Keys.Order().ToList();
                await db.SaveChangesAsync(ct);
                connection = new TargetConnection(settings, renewed);
            }
            return new(target, connection, null);
        }
        catch (SecretProtectionException ex) { return new(null, null, new ObjectResult(ex.Message) { StatusCode = 500 }); }
        catch (ExportAuthException ex) { return new(null, null, new BadRequestObjectResult(ex.Message)); }
    }
}
