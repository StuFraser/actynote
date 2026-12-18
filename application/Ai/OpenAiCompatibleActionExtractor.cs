using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Actynote.Core.Contracts;
using Actynote.Core.Extraction;
using Actynote.Core.Segmentation;
using Actynote.Core.Text;
using Microsoft.Extensions.Logging;

namespace Actynote.Application.Ai;

public sealed class ExtractionFailedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Plain OpenAI-style chat completions + response_format. No backend-specific code paths,
/// so the same client works against Ollama, LM Studio or a hosted provider.
/// One call = one window; windowing and merging live in ExtractionRunner.
/// </summary>
public sealed class OpenAiCompatibleActionExtractor(
    HttpClient http,
    AiProviderOptions options,
    ILogger<OpenAiCompatibleActionExtractor> logger) : IActionExtractor
{
    private readonly AiProviderOptions _opt = options;

    public int PromptBudgetTokens => _opt.PromptBudget;

    public async Task<ExtractionResult> ExtractAsync(ExtractionWindow window, CancellationToken cancellationToken = default)
    {
        var segments = window.Segments;
        if (string.IsNullOrWhiteSpace(_opt.BaseUrl) || string.IsNullOrWhiteSpace(_opt.Model))
            throw new ExtractionFailedException("The AI provider has no base URL or model configured.");

        int estimate = ExtractionPrompt.EstimateTokens(segments);
        if (estimate > _opt.PromptBudget)
        {
            throw new ExtractionFailedException(
                $"Window is ~{estimate} tokens but the prompt budget is {_opt.PromptBudget} " +
                $"(context {_opt.ContextTokens}, with {_opt.SafetyMargin:P0} safety margin and {_opt.MinimumOutputTokens} tokens of automatic answer room). " +
                "A single document segment is too large for this model. Try High detail or check its context size in Advanced AI settings.");
        }

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = ExtractionPrompt.SystemFor(_opt.Detail) },
            new JsonObject { ["role"] = "user", ["content"] = ExtractionPrompt.BuildUserMessage(window) },
        };

        var (response, completion, warnings) = await CompleteJsonAsync<ExtractionResponse>(
            messages, "action_points", ExtractionPrompt.Schema(), estimate, cancellationToken);
        return Result(response, completion, estimate, warnings);
    }

    public int EstimateConsolidationTokens(IReadOnlyList<ConsolidationCandidate> candidates) =>
        ConsolidationPrompt.EstimateTokens(candidates);

    public async Task<ConsolidationResult> ConsolidateAsync(IReadOnlyList<ConsolidationCandidate> candidates, MergeLevel level, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(_opt.BaseUrl) || string.IsNullOrWhiteSpace(_opt.Model))
            throw new ExtractionFailedException("The AI provider has no base URL or model configured.");

        var messages = new JsonArray
        {
            new JsonObject { ["role"] = "system", ["content"] = ConsolidationPrompt.SystemFor(level) },
            new JsonObject { ["role"] = "user", ["content"] = ConsolidationPrompt.BuildUserMessage(candidates) },
        };

        var (response, c, warnings) = await CompleteJsonAsync<ConsolidationResponse>(
            messages, ConsolidationPrompt.SchemaName, ConsolidationPrompt.Schema(), ConsolidationPrompt.EstimateTokens(candidates), cancellationToken);
        logger.LogInformation("Consolidation call: {Candidates} candidates, {Groups} merge group(s), prompt {Prompt}, completion {Completion}",
            candidates.Count, response.Merges.Count, c.Usage?.PromptTokens, c.Usage?.CompletionTokens);
        return new ConsolidationResult(response, c.Model, c.FinishReason, c.Usage, warnings);
    }

    /// <summary>Completes, parses as <typeparamref name="T"/>, and retries once with a correction if the JSON is bad.</summary>
    private async Task<(T Value, Completion Completion, List<string> Warnings)> CompleteJsonAsync<T>(
        JsonArray messages, string schemaName, JsonObject schema, int promptTokens, CancellationToken ct) where T : class
    {
        var warnings = new List<string>();
        var first = await CompleteAsync(messages, schemaName, schema, OutputBudget(promptTokens), ct);
        if (TryParse<T>(first.Content, out var value, out var parseError))
            return (value!, first, warnings);

        // Validate-and-retry: many OpenAI-compatible backends only partially honour strict schemas.
        logger.LogWarning("Model returned invalid JSON ({Error}); retrying once.", parseError);
        warnings.Add($"First response was invalid JSON ({parseError}); retried.");
        messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = first.Content });
        const string correction = "That was not valid JSON in the required shape. Respond again with the JSON object only, no prose or code fences.";
        messages.Add(new JsonObject
        {
            ["role"] = "user",
            ["content"] = correction,
        });

        int retryPromptTokens = promptTokens + TokenEstimator.Estimate(first.Content) + TokenEstimator.Estimate(correction) + 20;
        var second = await CompleteAsync(messages, schemaName, schema, OutputBudget(retryPromptTokens), ct);
        if (TryParse<T>(second.Content, out value, out parseError))
            return (value!, second, warnings);

        throw new ExtractionFailedException($"Model returned invalid JSON twice: {parseError}");
    }

    private ExtractionResult Result(ExtractionResponse response, Completion c, int estimate, List<string> warnings)
    {
        logger.LogInformation(
            "Extraction call: model {Model}, finish {Finish}, prompt {Prompt} (est {Estimate}), completion {CompletionTokens}, {Count} action points",
            c.Model, c.FinishReason, c.Usage?.PromptTokens, estimate, c.Usage?.CompletionTokens, response.ActionPoints.Count);

        // Local backends can silently truncate over-long prompts.
        if (c.Usage?.PromptTokens is int actual && actual < estimate / 2)
        {
            warnings.Add($"Prompt tokens reported ({actual}) are far below the estimate ({estimate}); the server may have truncated the input. Check its context length setting.");
        }
        return new ExtractionResult(response, c.Model, c.FinishReason, c.Usage, warnings);
    }

    private sealed record Completion(string Content, string Model, string? FinishReason, TokenUsage? Usage);

    private async Task<Completion> CompleteAsync(JsonArray messages, string schemaName, JsonObject schema, int outputTokens, CancellationToken ct)
    {
        var body = new JsonObject
        {
            ["model"] = _opt.Model,
            ["messages"] = messages.DeepClone(),
            ["temperature"] = 0,
            ["max_tokens"] = outputTokens,
            ["stream"] = false,
        };
        // Only when the user chose a thinking level for this model: real OpenAI rejects it on non-reasoning models.
        if (_opt.Thinking.ToEffort() is { } effort) body["reasoning_effort"] = effort;
        switch (_opt.ResponseFormat)
        {
            case ResponseFormatMode.JsonSchema:
                body["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = schemaName,
                        ["strict"] = true,
                        ["schema"] = schema,
                    },
                };
                break;
            case ResponseFormatMode.JsonObject:
                body["response_format"] = new JsonObject { ["type"] = "json_object" };
                break;
        }

        // Newer OpenAI models (including GPT-5) require max_completion_tokens. Keep the
        // broadly supported max_tokens parameter by default, and retry only when the API
        // explicitly rejects it and tells us which replacement to use.
        var (statusCode, raw) = await SendAsync(body, ct);
        if (statusCode == HttpStatusCode.BadRequest && RequiresMaxCompletionTokens(raw))
        {
            body.Remove("max_tokens");
            body["max_completion_tokens"] = outputTokens;
            (statusCode, raw) = await SendAsync(body, ct);
        }

        if ((int)statusCode < 200 || (int)statusCode >= 300)
        {
            // The provider controls this body and can echo the Authorization header. Don't persist it
            // in ExtractionRun.Error or Warnings, which are returned to the browser. Extract only a
            // short error message and redact the configured key before exposing it.
            var providerMessage = ReadProviderErrorMessage(raw);
            if (!string.IsNullOrEmpty(_opt.ApiKey))
                providerMessage = providerMessage?.Replace(_opt.ApiKey, "[redacted]", StringComparison.Ordinal);
            throw new ExtractionFailedException(string.IsNullOrWhiteSpace(providerMessage)
                ? $"Provider returned HTTP {(int)statusCode}."
                : $"Provider returned HTTP {(int)statusCode}: {providerMessage}");
        }

        // A provider can also echo the credential inside a successful JSON response (including the
        // returned model name or extracted note text). Redact it before parsing or persistence.
        if (!string.IsNullOrEmpty(_opt.ApiKey))
            raw = raw.Replace(_opt.ApiKey, "[redacted]", StringComparison.Ordinal);

        JsonNode? root;
        try { root = JsonNode.Parse(raw); }
        catch (JsonException ex) { throw new ExtractionFailedException("Provider response was not valid JSON.", ex); }

        var choice = root?["choices"]?[0];
        var message = choice?["message"];
        var finish = choice?["finish_reason"]?.GetValue<string>();
        var model = root?["model"]?.GetValue<string>() ?? _opt.Model;
        var content = ReadMessageContent(message?["content"]);
        if (string.IsNullOrWhiteSpace(content))
        {
            if (finish == "length")
                throw new ExtractionFailedException(
                    "The model used its response space without returning an answer. Try setting Thinking to Off, reducing the source window size, or using a model with a larger context.");

            if (message?["refusal"]?.GetValue<string>() is { Length: > 0 } refusal)
                throw new ExtractionFailedException($"The model refused the request: {refusal}");

            if (message?["reasoning"] is not null || message?["reasoning_content"] is not null)
                throw new ExtractionFailedException(
                    $"Model '{model}' returned reasoning but no final answer (finish reason: {finish ?? "unknown"}). Try setting Thinking to Off or use a model/provider that returns a final answer with structured output.");

            throw new ExtractionFailedException(
                $"Provider returned HTTP success but no assistant text (model '{model}', finish reason: {finish ?? "unknown"}). Check the provider's activity log for details.");
        }

        TokenUsage? usage = null;
        if (root?["usage"] is JsonObject u)
        {
            usage = new TokenUsage(
                u["prompt_tokens"]?.GetValue<int>(),
                u["completion_tokens"]?.GetValue<int>(),
                u["total_tokens"]?.GetValue<int>());
        }

        if (finish == "length")
        {
            throw new ExtractionFailedException(
                "The model used all available response space before finishing. This window's notes may be missing; try a smaller source window or a model with a larger context.");
        }

        return new Completion(content, model, finish, usage);
    }

    private async Task<(HttpStatusCode StatusCode, string Raw)> SendAsync(JsonObject body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, _opt.BaseUrl.TrimEnd('/') + "/chat/completions")
        {
            Content = JsonContent.Create(body),
        };
        if (!string.IsNullOrEmpty(_opt.ApiKey))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _opt.ApiKey);

        using var response = await http.SendAsync(request, ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    private static bool RequiresMaxCompletionTokens(string raw)
    {
        var message = ReadProviderErrorMessage(raw);
        return message is not null
               && message.Contains("max_tokens", StringComparison.OrdinalIgnoreCase)
               && message.Contains("max_completion_tokens", StringComparison.OrdinalIgnoreCase)
               && message.Contains("not supported", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadMessageContent(JsonNode? content)
    {
        if (content is JsonValue value && value.TryGetValue<string>(out var text))
            return text;

        // Some OpenAI-compatible APIs represent message content as typed text parts.
        if (content is JsonArray parts)
            return string.Concat(parts
                .OfType<JsonObject>()
                .Where(part => part["type"]?.GetValue<string>() == "text")
                .Select(part => part["text"]?.GetValue<string>() ?? ""));

        return null;
    }

    private static string? ReadProviderErrorMessage(string raw)
    {
        try
        {
            var root = JsonNode.Parse(raw);
            var message = root?["error"]?["message"]?.GetValue<string>()
                          ?? root?["message"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(message)) return null;
            message = message.Trim();
            return message.Length <= 500 ? message : message[..500];
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private int OutputBudget(int promptTokens)
    {
        int available = _opt.AvailableOutputTokens(promptTokens);
        if (available < 256)
            throw new ExtractionFailedException("The prompt leaves too little room for a response. Reduce the window size or use a model with a larger context.");
        return available;
    }

    internal static bool TryParse<T>(string content, out T? response, out string? error) where T : class
    {
        response = null;
        error = null;
        var json = StripCodeFence(content);
        try
        {
            response = JsonSerializer.Deserialize<T>(json);
            if (response is null) { error = "empty response"; return false; }
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static string StripCodeFence(string s)
    {
        var t = s.Trim();
        if (!t.StartsWith("```")) return t;
        int firstNl = t.IndexOf('\n');
        int lastFence = t.LastIndexOf("```", StringComparison.Ordinal);
        return firstNl > 0 && lastFence > firstNl ? t[(firstNl + 1)..lastFence].Trim() : t;
    }

}
