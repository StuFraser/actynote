using Actynote.Application.Services;
using Actynote.Core.Contracts;
using Actynote.Data;
using Actynote.Data.Entities;
using Actynote.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Actynote.Web.Controllers;

[ApiController]
[Route("api")]
public sealed class ExtractionController(ActynoteDbContext db, ExtractionTaskManager tasks) : ControllerBase
{
    [HttpPost("workspaces/{id:guid}/extract")]
    public async Task<IActionResult> Start(Guid id, CancellationToken ct)
    {
        if (!await db.Workspaces.AnyAsync(w => w.Id == id && !w.IsArchived, ct)) return NotFound();
        var request = await ApiHttp.ReadBody<StartExtractionRequest>(Request, ct);
        var modelId = request?.AiModelId;
        if (modelId is Guid requested && !await db.AiModels.AnyAsync(m => m.Id == requested, ct))
            return BadRequest("That AI model no longer exists.");
        modelId ??= await db.ExtractionRuns.AsNoTracking().Where(r => r.WorkspaceId == id && r.AiModelId != null)
            .OrderByDescending(r => r.CreatedAt).Select(r => r.AiModelId).FirstOrDefaultAsync(ct);
        var mergeLevel = request?.MergeLevel ?? await db.ExtractionRuns.AsNoTracking().Where(r => r.WorkspaceId == id && r.MergeLevel != null)
            .OrderByDescending(r => r.CreatedAt).Select(r => r.MergeLevel).FirstOrDefaultAsync(ct);
        var detail = request?.Detail ?? await db.ExtractionRuns.AsNoTracking().Where(r => r.WorkspaceId == id && r.Detail != null)
            .OrderByDescending(r => r.CreatedAt).Select(r => r.Detail).FirstOrDefaultAsync(ct);
        var active = await db.ExtractionRuns.AsNoTracking()
            .Where(r => r.WorkspaceId == id && (r.Status == ExtractionRunStatus.Queued || r.Status == ExtractionRunStatus.Running))
            .OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(ct);
        if (active is not null && await ExtractionRunReaper.FailIfStaleAsync(db, active, ct)) active = null;
        if (active is not null) return Conflict(active.ToDto());

        {
            var run = new ExtractionRun
            {
                Id = Guid.CreateVersion7(), WorkspaceId = id, Status = ExtractionRunStatus.Queued,
                AiModelId = modelId, MergeLevel = mergeLevel ?? MergeLevel.Medium,
                Detail = detail ?? ExtractionDetail.Balanced, CreatedAt = DateTimeOffset.UtcNow,
            };
            db.ExtractionRuns.Add(run);
            await db.SaveChangesAsync(ct);
            tasks.Start(run.Id);
            return Accepted($"/api/runs/{run.Id}", run.ToDto());
        }
    }

    [HttpGet("runs/{id:guid}")]
    public async Task<IActionResult> GetRun(Guid id, CancellationToken ct)
    {
        var run = await db.ExtractionRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (run is not null) await ExtractionRunReaper.FailIfStaleAsync(db, run, ct);
        return run is null ? NotFound() : Ok(run.ToDto());
    }

    [HttpPost("runs/{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        await db.ExtractionRuns.Where(r => r.Id == id && (r.Status == ExtractionRunStatus.Queued || r.Status == ExtractionRunStatus.Running))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, ExtractionRunStatus.Cancelled).SetProperty(r => r.CompletedAt, now), ct);
        var run = await db.ExtractionRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
        return run is null ? NotFound() : Ok(run.ToDto());
    }
}
