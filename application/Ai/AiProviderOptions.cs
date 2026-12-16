using Actynote.Core.Contracts;

namespace Actynote.Application.Ai;

/// <summary>
/// Any OpenAI-compatible chat-completions endpoint (Ollama, LM Studio, OpenAI, Azure, OpenRouter...).
/// Bound from the "AiProvider" config section. Used as a fallback when no model is configured in the database (see AiConfigResolver).
/// </summary>
public sealed class AiProviderOptions
{
    public const string Section = "AiProvider";

    /// <summary>Base URL including the version path, e.g. http://mini:11434/v1.</summary>
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>Dummy value for Ollama.</summary>
    public string? ApiKey { get; set; }

    /// <summary>User-set context window; there's no standard way to query it.</summary>
    public int ContextTokens { get; set; } = 8192;
    /// <summary>The workspace's extraction detail preset, used to estimate per-window answer room.</summary>
    public ExtractionDetail Detail { get; set; } = ExtractionDetail.Balanced;
    public double SafetyMargin { get; set; } = 0.1;

    public ResponseFormatMode ResponseFormat { get; set; } = ResponseFormatMode.JsonSchema;
    /// <summary>Default sends nothing; otherwise sent as <c>reasoning_effort</c>.</summary>
    public ThinkingMode Thinking { get; set; } = ThinkingMode.Default;
    public int TimeoutSeconds { get; set; } = 300;

    /// <summary>Usable tokens after a margin for tokenizer and provider differences.</summary>
    public int SafeTokenBudget => (int)(ContextTokens * (1 - SafetyMargin));

    /// <summary>Automatic minimum response room used only when planning prompt windows; never a response cap.</summary>
    public int MinimumOutputTokens => Math.Min(Detail switch
    {
        ExtractionDetail.Brief => 1536,
        ExtractionDetail.Detailed => 2048,
        _ => 1536,
    }, Math.Max(256, SafeTokenBudget / 3));

    /// <summary>Tokens available to a prompt while preserving the automatic minimum response room.</summary>
    public int PromptBudget => Math.Max(0, SafeTokenBudget - MinimumOutputTokens);

    /// <summary>Remaining usable context for a response to this specific prompt.</summary>
    public int AvailableOutputTokens(int promptTokens) => Math.Max(0, SafeTokenBudget - promptTokens);
}
