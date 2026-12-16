using Actynote.Application.Services;
using Actynote.Core.Contracts;
using Actynote.Data;
using Microsoft.EntityFrameworkCore;

namespace Actynote.Web.Services;

public sealed class QueuedExtractionWorker(IServiceScopeFactory scopes, ILogger<QueuedExtractionWorker> logger) : BackgroundService
{
    private readonly System.Threading.Channels.Channel<Guid> _queue = System.Threading.Channels.Channel.CreateUnbounded<Guid>();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, byte> _pending = new();

    public void Enqueue(Guid id)
    {
        if (_pending.TryAdd(id, 0)) _queue.Writer.TryWrite(id);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var activeRuns = new System.Collections.Concurrent.ConcurrentDictionary<Guid, Task>();
        var recoveryScan = ScanQueuedRunsAsync(stoppingToken);
        try
        {
            await foreach (var id in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                var task = ProcessRunAsync(id, stoppingToken);
                activeRuns[id] = task;
                _ = task.ContinueWith(
                    completed => activeRuns.TryRemove(id, out Task? _),
                    CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            _queue.Writer.TryComplete();
        }

        await recoveryScan;
        await Task.WhenAll(activeRuns.Values);
    }

    private async Task ScanQueuedRunsAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            do
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<ActynoteDbContext>();
                    var queued = await db.ExtractionRuns.IgnoreQueryFilters().AsNoTracking()
                        .Where(r => r.Status == ExtractionRunStatus.Queued)
                        .OrderBy(r => r.CreatedAt).Select(r => r.Id).ToListAsync(stoppingToken);
                    foreach (var id in queued) Enqueue(id);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception ex) { logger.LogError(ex, "Failed to scan queued extractions."); }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }

    private async Task ProcessRunAsync(Guid id, CancellationToken stoppingToken)
    {
        try
        {
            using var scope = scopes.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ExtractionRunner>().RunAsync(id, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception ex) { logger.LogError(ex, "Queued extraction {RunId} failed.", id); }
        finally { _pending.TryRemove(id, out _); }
    }
}
