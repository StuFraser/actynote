using Actynote.Application.Services;
using Actynote.Core.Contracts;
using Actynote.Data;
using Microsoft.EntityFrameworkCore;

namespace Actynote.Web.Services;

/// <summary>Tracks concurrently running extractions in this API process. There is no waiting queue.</summary>
public sealed class ExtractionTaskManager(IServiceScopeFactory scopes, ILogger<ExtractionTaskManager> logger) : IHostedService
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Task> _active = new();
    private readonly CancellationTokenSource _stopping = new();

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // A single API instance is assumed. Work left behind by the previous process is not retried:
        // a model request may already have incurred a charge.
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ActynoteDbContext>();
        var now = DateTimeOffset.UtcNow;
        await db.ExtractionRuns.IgnoreQueryFilters()
            .Where(r => r.Status == ExtractionRunStatus.Queued || r.Status == ExtractionRunStatus.Running)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.Status, ExtractionRunStatus.Failed)
                .SetProperty(r => r.Error, "The extraction was interrupted because the API restarted. Run it again.")
                .SetProperty(r => r.CompletedAt, now), cancellationToken);
    }

    public void Start(Guid id)
    {
        var task = RunAsync(id);
        _active[id] = task;
        _ = task.ContinueWith(completed => _active.TryRemove(id, out Task? _),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task RunAsync(Guid id)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ExtractionRunner>().RunAsync(id, _stopping.Token);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested) { }
        catch (Exception ex)
        {
            logger.LogError(ex, "Extraction {RunId} failed unexpectedly.", id);
            try
            {
                using var scope = scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ActynoteDbContext>();
                await db.ExtractionRuns.IgnoreQueryFilters()
                    .Where(r => r.Id == id && (r.Status == ExtractionRunStatus.Queued || r.Status == ExtractionRunStatus.Running))
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, ExtractionRunStatus.Failed)
                        .SetProperty(r => r.Error, "The extraction failed unexpectedly. Run it again.")
                        .SetProperty(r => r.CompletedAt, DateTimeOffset.UtcNow));
            }
            catch (Exception updateError) { logger.LogError(updateError, "Could not mark extraction {RunId} as failed.", id); }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stopping.CancelAsync();
        await Task.WhenAll(_active.Values).WaitAsync(cancellationToken);
    }
}
