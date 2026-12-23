using Actynote.Data;
using Actynote.Data.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Actynote.Application.Ai;

/// <summary>
/// Turns "which model?" into a concrete <see cref="AiProviderOptions"/>:
/// the requested model, else the workspace default model.
/// </summary>
public sealed class AiConfigResolver(ActynoteDbContext db, SecretProtector secrets)
{
    public async Task<AiProviderOptions> ResolveAsync(Guid? aiModelId, CancellationToken ct)
    {
        var query = db.AiModels.AsNoTracking().Include(m => m.Provider);
        var model = aiModelId is Guid id
            ? await query.FirstOrDefaultAsync(m => m.Id == id, ct)
            : null;
        if (aiModelId is not null && model is null)
            throw new ExtractionFailedException("The AI model selected for this extraction was deleted before the run completed. Select an available model and start a new extraction.");

        model ??= await query.FirstOrDefaultAsync(m => m.IsDefault, ct);

        if (model?.Provider is { } p)
        {
            return new AiProviderOptions
            {
                BaseUrl = p.BaseUrl,
                Model = model.ModelId,
                ApiKey = string.IsNullOrEmpty(p.ApiKeyEncrypted) ? null : secrets.Unprotect(p.ApiKeyEncrypted),
                ContextTokens = model.ContextTokens,
                ResponseFormat = model.ResponseFormat,
                Thinking = model.Thinking,
                TimeoutSeconds = p.TimeoutSeconds,
                SafetyMargin = 0.1,
            };
        }

        throw new ExtractionFailedException(aiModelId is null
            ? "The default AI model or its provider was deleted before this extraction started. Choose an available model in AI settings and start a new extraction."
            : "The AI model's provider was deleted before this extraction started. Choose an available model in AI settings and start a new extraction.");
    }
}

/// <summary>Builds an extractor for a resolved config. The HttpClient timeout is per provider, so each extractor gets its own client.</summary>
public sealed class ActionExtractorFactory(IHttpClientFactory httpFactory, ILoggerFactory loggerFactory)
{
    public OpenAiCompatibleActionExtractor Create(AiProviderOptions options)
    {
        var http = httpFactory.CreateClient("ai");
        http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        return new OpenAiCompatibleActionExtractor(http, options, loggerFactory.CreateLogger<OpenAiCompatibleActionExtractor>());
    }
}
