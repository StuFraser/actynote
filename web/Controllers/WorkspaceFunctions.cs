using Actynote.Application.Services;
using Actynote.Core.Codes;
using Actynote.Core.Contracts;
using Actynote.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Actynote.Web.Controllers;

[ApiController]
[Route("api")]
// All routes are gated by API authentication middleware, and data is scoped to the signed-in user by DbContext query filters.
public sealed class WorkspaceFunctions(ActynoteDbContext db, WorkspaceService workspaces, SourceFileExtractor sourceFiles) : ControllerBase
{
    [HttpPost("sources/extract")]
    public async Task<IActionResult> ExtractSourceFile(
        
        CancellationToken ct)
    {
        if (!Request.HasFormContentType) return new BadRequestObjectResult("Expected a multipart form with a file.");
        var form = await Request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0) return new BadRequestObjectResult("Choose a non-empty file.");
        if (file.Length > SourceFileExtractor.MaxUploadBytes)
            return new BadRequestObjectResult("That file is too large. The upload limit is 10 MB.");

        try
        {
            await using var stream = file.OpenReadStream();
            var text = await sourceFiles.ExtractAsync(stream, file.FileName, ct);
            if (string.IsNullOrWhiteSpace(text)) return new BadRequestObjectResult("No text could be extracted from that file.");
            return new OkObjectResult(new ExtractSourceTextResponse(file.FileName, text));
        }
        catch (SourceFileException ex)
        {
            return new BadRequestObjectResult(ex.Message);
        }
    }

    [HttpGet("workspaces")]
    public async Task<IActionResult> List(
        
        CancellationToken ct)
    {
        // Archived workspaces are hidden unless asked for: GET /api/workspaces?includeArchived=true
        var includeArchived = bool.TryParse(Request.Query["includeArchived"], out var flag) && flag;
        var rows = await db.Workspaces.AsNoTracking()
            .Where(w => includeArchived || !w.IsArchived)
            .OrderByDescending(w => w.UpdatedAt)
            .Select(w => new { Workspace = w, Count = w.ActionItems.Count(a => a.MergedIntoId == null) })
            .ToListAsync(ct);
        return new OkObjectResult(rows.Select(r => r.Workspace.ToSummaryDto(r.Count)));
    }

    [HttpGet("workspaces/{id:guid}")]
    public async Task<IActionResult> Get(
        
        Guid id,
        CancellationToken ct)
    {
        var w = await db.Workspaces.AsNoTracking().Include(x => x.Segments)
            .FirstOrDefaultAsync(x => x.Id == id, ct);
        return w is null ? new NotFoundResult() : new OkObjectResult(w.ToDto());
    }

    [HttpPost("workspaces")]
    public async Task<IActionResult> Create(
        
        CancellationToken ct)
    {
        var body = await ApiHttp.ReadBody<CreateWorkspaceRequest>(Request, ct);
        if (body is null) return new BadRequestObjectResult("Expected JSON body with sourceText.");
        try
        {
            var w = await workspaces.CreateAsync(body.SourceText, body.Title, body.Strategy, ct);
            return new CreatedResult($"/api/workspaces/{w.Id}", w.ToDto());
        }
        catch (SourceValidationException ex)
        {
            return new BadRequestObjectResult(ex.Message);
        }
    }

    [HttpPut("workspaces/{id:guid}/source")]
    public async Task<IActionResult> ReplaceSource(
        
        Guid id,
        CancellationToken ct)
    {
        var body = await ApiHttp.ReadBody<ReplaceSourceRequest>(Request, ct);
        if (body is null) return new BadRequestObjectResult("Expected JSON body with sourceText.");
        try
        {
            var w = await workspaces.ReplaceSourceAsync(id, body.SourceText, body.Strategy, ct);
            return w is null ? new NotFoundResult() : new OkObjectResult(w.ToDto());
        }
        catch (SourceValidationException ex)
        {
            return new BadRequestObjectResult(ex.Message);
        }
    }

    [HttpPut("workspaces/{id:guid}/title")]
    public async Task<IActionResult> Rename(
        
        Guid id,
        CancellationToken ct)
    {
        var body = await ApiHttp.ReadBody<RenameWorkspaceRequest>(Request, ct);
        if (body is null) return new BadRequestObjectResult("Expected JSON body with title.");
        try
        {
            var w = await workspaces.RenameAsync(id, body.Title, ct);
            return w is null ? new NotFoundResult() : new OkObjectResult(w.ToDto());
        }
        catch (SourceValidationException ex)
        {
            return new BadRequestObjectResult(ex.Message);
        }
    }

    /// <summary>Resolves a typed or pasted short code (W-… / N-…) to the workspace, and note, it names. Scoped to the signed-in user by the query filters.</summary>
    [HttpGet("lookup/{code}")]
    public async Task<IActionResult> Lookup(
        
        string code,
        CancellationToken ct)
    {
        if (!ShortCode.TryParse(code, out var kind, out var bare))
            return new BadRequestObjectResult("That isn't a Actynote code. Codes look like W-4K7Q2M (workspace) or N-9F2M8X (note).");

        if (kind == ShortCodeKind.Workspace)
        {
            var wid = await db.Workspaces.AsNoTracking().Where(w => w.Code == bare).Select(w => (Guid?)w.Id).FirstOrDefaultAsync(ct);
            return wid is { } w ? new OkObjectResult(new LookupResultDto(w, null)) : new NotFoundResult();
        }

        var note = await db.ActionItems.AsNoTracking().Where(a => a.Code == bare).Select(a => new { a.Id, a.WorkspaceId }).FirstOrDefaultAsync(ct);
        return note is null ? new NotFoundResult() : new OkObjectResult(new LookupResultDto(note.WorkspaceId, note.Id));
    }

    [HttpPost("workspaces/{id:guid}/archive")]
    public Task<IActionResult> Archive(
        
        Guid id, CancellationToken ct) => SetArchived(id, true, ct);

    [HttpPost("workspaces/{id:guid}/unarchive")]
    public Task<IActionResult> Unarchive(
        
        Guid id, CancellationToken ct) => SetArchived(id, false, ct);

    [HttpGet("workspaces/{id:guid}/runs")]
    public async Task<IActionResult> ListRuns(
        
        Guid id,
        CancellationToken ct)
    {
        var runs = await db.ExtractionRuns.AsNoTracking()
            .Where(r => r.WorkspaceId == id)
            .OrderByDescending(r => r.CreatedAt)
            .ToListAsync(ct);
        return new OkObjectResult(runs.Select(r => r.ToDto()));
    }

    [HttpGet("workspaces/{id:guid}/actions")]
    public async Task<IActionResult> ListActions(
        
        Guid id,
        CancellationToken ct)
    {
        return new OkObjectResult(await ActionItemQueries.LoadDtosAsync(db, id, ct));
    }

    private async Task<IActionResult> SetArchived(Guid id, bool archived, CancellationToken ct)
    {
        // Deliberately leaves UpdatedAt alone: archiving is housekeeping, not an edit.
        var w = await db.Workspaces.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (w is null) return new NotFoundResult();
        if (w.IsArchived != archived)
        {
            w.IsArchived = archived;
            await db.SaveChangesAsync(ct);
        }
        return new OkObjectResult(w.ToSummaryDto(await db.ActionItems.CountAsync(a => a.WorkspaceId == id && a.MergedIntoId == null, ct)));
    }

}
