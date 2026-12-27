using System.Diagnostics;
using System.Text.Json;
using Actynote.Application.Ai;
using Actynote.Core.Contracts;
using Actynote.Core.Extraction;
using Actynote.Core.Segmentation;

namespace Actynote.Bench;

/// <summary>Uses Apple's on-device Foundation Models through the small Swift/macOS bridge.</summary>
internal sealed class AppleFoundationModelsActionExtractor(AppleFoundationBridge bridge, string model, AiProviderOptions options) : IActionExtractor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public int PromptBudgetTokens => options.PromptBudget;

    public async Task<ExtractionResult> ExtractAsync(ExtractionWindow window, CancellationToken cancellationToken = default)
    {
        var prompt = ExtractionPrompt.SystemFor(options.Detail) + "\n\n" + ExtractionPrompt.BuildUserMessage(window);
        var raw = await bridge.GenerateAsync("extract", model, prompt, cancellationToken);
        var value = JsonSerializer.Deserialize<ExtractionResponse>(raw, Json)
                    ?? throw new ExtractionFailedException("Apple Foundation Models returned an empty extraction.");
        return new ExtractionResult(value, model, "completed", null, []);
    }

    public int EstimateConsolidationTokens(IReadOnlyList<ConsolidationCandidate> candidates) => ConsolidationPrompt.EstimateTokens(candidates);

    public async Task<ConsolidationResult> ConsolidateAsync(IReadOnlyList<ConsolidationCandidate> candidates, MergeLevel level, CancellationToken cancellationToken = default)
    {
        var prompt = ConsolidationPrompt.SystemFor(level) + "\n\n" + ConsolidationPrompt.BuildUserMessage(candidates);
        var raw = await bridge.GenerateAsync("consolidate", model, prompt, cancellationToken);
        var value = JsonSerializer.Deserialize<ConsolidationResponse>(raw, Json)
                    ?? throw new ExtractionFailedException("Apple Foundation Models returned an empty consolidation.");
        return new ConsolidationResult(value, model, "completed", null, []);
    }
}

internal sealed class AppleFoundationBridge : IAsyncDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly Process _process;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public int ContextTokens { get; }

    private AppleFoundationBridge(Process process, int contextTokens)
    {
        _process = process;
        ContextTokens = contextTokens;
    }

    public static async Task<AppleFoundationBridge> StartAsync(string packagePath)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("Apple Foundation Models benchmarking requires macOS 26 or later.");
        var build = new ProcessStartInfo("swift", ["build", "--package-path", packagePath, "-c", "release"])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        using (var compiler = Process.Start(build) ?? throw new InvalidOperationException("Could not start Swift compiler."))
        {
            var stdout = compiler.StandardOutput.ReadToEndAsync();
            var stderr = compiler.StandardError.ReadToEndAsync();
            await compiler.WaitForExitAsync();
            if (compiler.ExitCode != 0) throw new InvalidOperationException("Swift bridge build failed: " + (await stderr).Trim());
            _ = await stdout;
        }

        var executable = Path.Combine(packagePath, ".build", "release", "ActynoteAppleFoundationBridge");
        var start = new ProcessStartInfo(executable) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Apple Foundation Models bridge.");
        var startupLine = await process.StandardOutput.ReadLineAsync();
        var startup = startupLine is null ? null : JsonSerializer.Deserialize<BridgeStartup>(startupLine, Json);
        if (startup is not { Ok: true, ContextSize: > 0 })
        {
            var error = startup?.Error ?? (await process.StandardError.ReadToEndAsync()).Trim();
            try { process.Kill(entireProcessTree: true); } catch { }
            process.Dispose();
            throw new InvalidOperationException("Apple Foundation Models unavailable: " + (string.IsNullOrWhiteSpace(error) ? "bridge did not report model context." : error));
        }
        return new AppleFoundationBridge(process, startup.ContextSize);
    }

    public async Task<string> GenerateAsync(string mode, string model, string prompt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_process.HasExited) throw new ExtractionFailedException("Apple Foundation Models bridge exited: " + (await _process.StandardError.ReadToEndAsync()).Trim());
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new BridgeRequest(mode, model, prompt), Json).AsMemory(), cancellationToken);
            await _process.StandardInput.FlushAsync(cancellationToken);
            var line = await _process.StandardOutput.ReadLineAsync(cancellationToken)
                       ?? throw new ExtractionFailedException("Apple Foundation Models bridge closed its output.");
            var reply = JsonSerializer.Deserialize<BridgeReply>(line, Json);
            if (reply is not { Ok: true, Response: not null })
                throw new ExtractionFailedException("Apple Foundation Models: " + (reply?.Error ?? "bridge returned an invalid response."));
            return reply.Response;
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        try { _process.StandardInput.Close(); } catch { }
        await _process.WaitForExitAsync();
        _process.Dispose();
        _gate.Dispose();
    }

    private sealed record BridgeRequest(string Mode, string Model, string Prompt);
    private sealed record BridgeReply(bool Ok, string? Model, string? Response, string? Error);
    private sealed record BridgeStartup(bool Ok, int ContextSize, string? Error);
}
