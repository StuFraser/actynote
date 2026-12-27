using System.Net;
using System.Text;
using System.Text.Json;
using Actynote.Core.Contracts;
using Actynote.Application.Ai;
using Actynote.Application.Services;
using Actynote.Data;
using Actynote.Data.Entities;
using Actynote.Data.Security;
using Actynote.Web.Controllers;
using Actynote.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Actynote.Core.Tests;

public sealed class PostgresFactAttribute : FactAttribute
{
    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ACTYNOTE_TEST_POSTGRES")))
            Skip = "Set ACTYNOTE_TEST_POSTGRES to run isolated PostgreSQL integration tests.";
    }
}

public class DatabaseSecurityTests
{
    [PostgresFact]
    public async Task Ownership_discovery_and_restart_recovery_use_isolated_data()
    {
        var original = Environment.GetEnvironmentVariable("ACTYNOTE_TEST_POSTGRES")!;
        var schema = "test_" + Guid.NewGuid().ToString("N");
        await using var admin = new NpgsqlConnection(original);
        await admin.OpenAsync();
        await using (var create = new NpgsqlCommand($"CREATE SCHEMA \"{schema}\"", admin)) await create.ExecuteNonQueryAsync();
        try
        {
            var cs = new NpgsqlConnectionStringBuilder(original) { SearchPath = schema }.ConnectionString;
            var options = new DbContextOptionsBuilder<ActynoteDbContext>().UseNpgsql(cs).Options;
            await using var db = new ActynoteDbContext(options);
            await db.Database.ExecuteSqlRawAsync(db.Database.GenerateCreateScript());
            var now = DateTimeOffset.UtcNow;
            var alice = Guid.NewGuid(); var bob = Guid.NewGuid();
            db.AppUsers.AddRange(new AppUser { Id = alice, TenantId = "tenant", ObjectId = "alice", CreatedAt = now, LastSeenAt = now },
                new AppUser { Id = bob, TenantId = "tenant", ObjectId = "bob", CreatedAt = now, LastSeenAt = now });
            await db.SaveChangesAsync();
            db.CurrentUserId = alice;
            var workspace = new Workspace { Id = Guid.NewGuid(), Code = "TST001", Title = "Private", SourceText = "test", CreatedAt = now, UpdatedAt = now };
            var protector = new SecretProtector(Convert.ToBase64String(new byte[32]));
            var provider = new AiProvider { Id = Guid.NewGuid(), Name = "Alice", BaseUrl = "https://provider.example/v1", ApiKeyEncrypted = protector.Protect("alice-secret"), CreatedAt = now };
            db.AddRange(workspace, provider);
            await db.SaveChangesAsync();
            var run = new ExtractionRun { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, Status = ExtractionRunStatus.Queued, CreatedAt = now };
            var running = new ExtractionRun { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, Status = ExtractionRunStatus.Running, CreatedAt = now, StartedAt = now, HeartbeatAt = now };
            var cancelled = new ExtractionRun { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, Status = ExtractionRunStatus.Cancelled, CreatedAt = now, CompletedAt = now };
            db.ExtractionRuns.AddRange(run, running, cancelled);
            await db.SaveChangesAsync();
            await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlRawAsync("UPDATE \"Workspaces\" SET \"OwnerId\" = NULL WHERE \"Id\" = {0}", workspace.Id));

            db.CurrentUserId = bob;
            Assert.Empty(await db.Workspaces.AsNoTracking().ToListAsync());
            Assert.Empty(await db.AiProviders.AsNoTracking().ToListAsync());
            Assert.Empty(await db.ExtractionRuns.AsNoTracking().ToListAsync());
            var handler = new CaptureHandler();
            var controller = Controller(db, protector, handler, new DiscoverModelsRequest(provider.BaseUrl, null, provider.Id));
            Assert.IsType<NotFoundResult>(await controller.Discover(CancellationToken.None));
            Assert.Null(handler.LastRequest);

            db.CurrentUserId = alice;
            controller = Controller(db, protector, handler, new DiscoverModelsRequest("https://attacker.example/v1", null, provider.Id));
            Assert.IsType<BadRequestObjectResult>(await controller.Discover(CancellationToken.None));
            Assert.Null(handler.LastRequest);
            controller = Controller(db, protector, handler, new DiscoverModelsRequest(provider.BaseUrl, null, provider.Id));
            Assert.IsType<OkObjectResult>(await controller.Discover(CancellationToken.None));
            Assert.Equal("https://provider.example/v1/models", handler.LastRequest!.RequestUri!.ToString());
            Assert.Equal("alice-secret", handler.LastRequest.Headers.Authorization!.Parameter);

            var services = new ServiceCollection().AddDbContext<ActynoteDbContext>(o => o.UseNpgsql(cs)).BuildServiceProvider();
            await using (services)
            {
                var manager = new ExtractionTaskManager(services.GetRequiredService<IServiceScopeFactory>(), NullLogger<ExtractionTaskManager>.Instance);
                await manager.StartAsync(CancellationToken.None);
            }
            db.ChangeTracker.Clear();
            var recovered = await db.ExtractionRuns.AsNoTracking().SingleAsync(r => r.Id == run.Id);
            Assert.Equal(ExtractionRunStatus.Failed, recovered.Status);
            Assert.Contains("restarted", recovered.Error);
            Assert.Equal(ExtractionRunStatus.Failed, (await db.ExtractionRuns.AsNoTracking().SingleAsync(r => r.Id == running.Id)).Status);
            Assert.Equal(ExtractionRunStatus.Cancelled, (await db.ExtractionRuns.AsNoTracking().SingleAsync(r => r.Id == cancelled.Id)).Status);

            // Hold two model requests open to prove separate users can extract concurrently.
            db.CurrentUserId = alice;
            var modelA = new AiModel { Id = Guid.NewGuid(), AiProviderId = provider.Id, ModelId = "test", ContextTokens = 8192 };
            db.AiModels.Add(modelA);
            db.Segments.Add(new Segment { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, Label = "S1", Start = 0, End = 4, TokenEstimate = 1 });
            await db.SaveChangesAsync();
            db.CurrentUserId = bob;
            var workspaceB = new Workspace { Id = Guid.NewGuid(), Code = "TST002", Title = "Bob", SourceText = "test", CreatedAt = now, UpdatedAt = now };
            var providerB = new AiProvider { Id = Guid.NewGuid(), Name = "Bob", BaseUrl = "https://provider.example/v1", CreatedAt = now };
            db.AddRange(workspaceB, providerB);
            await db.SaveChangesAsync();
            var modelB = new AiModel { Id = Guid.NewGuid(), AiProviderId = providerB.Id, ModelId = "test", ContextTokens = 8192 };
            db.AiModels.Add(modelB);
            db.Segments.Add(new Segment { Id = Guid.NewGuid(), WorkspaceId = workspaceB.Id, Label = "S1", Start = 0, End = 4, TokenEstimate = 1 });
            await db.SaveChangesAsync();
            var runA = new ExtractionRun { Id = Guid.NewGuid(), WorkspaceId = workspace.Id, AiModelId = modelA.Id, Status = ExtractionRunStatus.Queued, CreatedAt = now };
            var runB = new ExtractionRun { Id = Guid.NewGuid(), WorkspaceId = workspaceB.Id, AiModelId = modelB.Id, Status = ExtractionRunStatus.Queued, CreatedAt = now };
            db.ExtractionRuns.AddRange(runA, runB);
            await db.SaveChangesAsync();
            var blocked = new BlockingHandler();
            var workerServices = new ServiceCollection().AddLogging().AddDbContext<ActynoteDbContext>(o => o.UseNpgsql(cs))
                .AddSingleton(protector).AddSingleton<IHttpClientFactory>(new BlockingClientFactory(blocked))
                .AddScoped<AiConfigResolver>().AddSingleton<ActionExtractorFactory>().AddScoped<ExtractionRunner>().BuildServiceProvider();
            await using (workerServices)
            {
                var manager = new ExtractionTaskManager(workerServices.GetRequiredService<IServiceScopeFactory>(), NullLogger<ExtractionTaskManager>.Instance);
                manager.Start(runA.Id);
                manager.Start(runB.Id);
                try { await blocked.BothStarted.Task.WaitAsync(TimeSpan.FromSeconds(15)); }
                finally { await manager.StopAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token); }
            }
            db.ChangeTracker.Clear();
            var states = await db.ExtractionRuns.IgnoreQueryFilters().Where(r => r.Id == runA.Id || r.Id == runB.Id).Select(r => r.Status).ToListAsync();
            Assert.Equal(2, states.Count);
            Assert.All(states, status => Assert.Equal(ExtractionRunStatus.Failed, status));
        }
        finally
        {
            await using var drop = new NpgsqlCommand($"DROP SCHEMA \"{schema}\" CASCADE", admin);
            await drop.ExecuteNonQueryAsync();
        }
    }

    private static AiProviderFunctions Controller(ActynoteDbContext db, SecretProtector protector, CaptureHandler handler, DiscoverModelsRequest body)
    {
        var controller = new AiProviderFunctions(db, protector, new ClientFactory(handler));
        var context = new DefaultHttpContext();
        context.Request.ContentType = "application/json";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body)));
        controller.ControllerContext = new ControllerContext { HttpContext = context };
        return controller;
    }

    private sealed class ClientFactory(CaptureHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequest = request;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":[]}") });
        }
    }

    private sealed class BlockingClientFactory(BlockingHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        private int _count;
        public TaskCompletionSource BothStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _count) == 2) BothStarted.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("The request should have been cancelled.");
        }
    }
}
