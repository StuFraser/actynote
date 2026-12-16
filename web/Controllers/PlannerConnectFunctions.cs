using System.Text.Json;
using Actynote.Application.Export;
using Actynote.Application.Services;
using Actynote.Core.Integrations;
using Actynote.Data;
using Actynote.Data.Entities;
using Actynote.Data.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Actynote.Web.Controllers;

/// <summary>"Connect with Microsoft": completes the OAuth sign-in and stores the user's tokens. The tokens never go to the browser.</summary>
[ApiController]
[Route("api")]
public sealed class PlannerConnectFunctions(ActynoteDbContext db, SecretProtector secrets, PlannerOAuthClient oauth, IOptions<PlannerOptions> options) : ControllerBase
{
    [HttpGet("integrations/planner/connect-info")]
    public IActionResult Info()
    {
        var id = options.Value.ClientId?.Trim();
        return new OkObjectResult(string.IsNullOrEmpty(id) ? new PlannerConnectInfoDto(false, null) : new PlannerConnectInfoDto(true, id));
    }

    [HttpPost("integrations/planner/connect")]
    public async Task<IActionResult> Connect(
         CancellationToken ct)
    {
        var body = await ApiHttp.ReadBody<PlannerConnectRequest>(Request, ct);
        if (body is null) return new BadRequestObjectResult("Expected JSON body with name, code, codeVerifier and redirectUri.");
        if (!oauth.Configured) return new BadRequestObjectResult("Planner isn't set up on this server (Planner__ClientId is missing).");
        if (Problem(body) is { } problem) return new BadRequestObjectResult(problem);

        var name = body.Name.Trim();
        Integration? existing = null;
        if (body.IntegrationId is Guid id)
        {
            existing = await db.Integrations.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (existing is null) return new NotFoundResult();
            if (existing.Platform != IntegrationPlatform.Planner) return new BadRequestObjectResult("That isn't a Planner connection.");
        }
        var lower = name.ToLower();
        if (await db.Integrations.AnyAsync(x => x.Name.ToLower() == lower && x.Id != body.IntegrationId, ct))
            return new ConflictObjectResult($"A connection named '{name}' already exists.");

        PlannerTokens tokens;
        try { tokens = await oauth.ExchangeCodeAsync(body.Code.Trim(), body.CodeVerifier.Trim(), body.RedirectUri.Trim(), ct); }
        catch (PlannerOAuthException ex) { return new BadRequestObjectResult(ex.Message); }

        try
        {
            var protectedSecrets = secrets.Protect(JsonSerializer.Serialize(PlannerTarget.ToSecrets(tokens)));
            var keys = PlannerTarget.ToSecrets(tokens).Keys.Order().ToList();
            if (existing is null)
            {
                existing = new Integration { Id = Guid.NewGuid(), Platform = IntegrationPlatform.Planner, Name = name, CreatedAt = DateTimeOffset.UtcNow };
                db.Integrations.Add(existing);
            }
            existing.Name = name;
            existing.SettingsJson = "{}";
            existing.SecretsEncrypted = protectedSecrets;
            existing.SecretKeys = keys;
        }
        catch (SecretProtectionException ex) { return new ObjectResult(ex.Message) { StatusCode = 500 }; }

        await db.SaveChangesAsync(ct);
        return body.IntegrationId is null ? new CreatedResult($"/api/integrations/{existing.Id}", existing.ToDto()) : new OkObjectResult(existing.ToDto());
    }

    private static string? Problem(PlannerConnectRequest r)
    {
        if (string.IsNullOrWhiteSpace(r.Name)) return "Name is required.";
        if (r.Name.Trim().Length > IntegrationValidation.MaxName) return $"Name is too long (max {IntegrationValidation.MaxName} characters).";
        if (string.IsNullOrWhiteSpace(r.Code) || r.Code.Length > 2048) return "Microsoft didn't send an approval code. Try connecting again.";
        if (string.IsNullOrWhiteSpace(r.CodeVerifier) || r.CodeVerifier.Length is < 43 or > 128) return "The sign-in was interrupted. Try connecting again.";
        // Only the app's own callback page is ever a valid redirect; Microsoft also checks it against the registered redirect URIs.
        if (!Uri.TryCreate(r.RedirectUri, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")
            || !u.AbsolutePath.EndsWith("/" + PlannerAuth.CallbackPage, StringComparison.Ordinal) || !string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment))
            return "That isn't a valid callback address.";
        return null;
    }
}
