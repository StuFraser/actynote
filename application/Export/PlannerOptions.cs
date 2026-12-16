namespace Actynote.Application.Export;

/// <summary>
/// Actynote's Microsoft Planner app: one Entra app registration for the whole service (multitenant, work and school accounts).
/// Users approve access to their own Planner; the resulting tokens are stored per connection. Config: Planner__ClientId (required
/// for Connect) and Planner__ClientSecret (only for a "Web" registration; a "Mobile and desktop" public client uses PKCE alone).
/// Do not register the redirect URI under "Single-page application": Microsoft only lets a browser redeem codes for that type, not this server.
/// </summary>
public sealed class PlannerOptions
{
    public const string Section = "Planner";
    public const string DefaultTokenUrl = "https://login.microsoftonline.com/organizations/oauth2/v2.0/token";
    public const string DefaultApiBaseUrl = "https://graph.microsoft.com/v1.0/";

    public string? ClientId { get; set; }
    public string? ClientSecret { get; set; }
    /// <summary>Planner__TokenUrl: overridable for tests or a national cloud.</summary>
    public string? TokenUrl { get; set; }
    /// <summary>Planner__ApiBaseUrl: where Graph calls go, with a trailing slash.</summary>
    public string? ApiBaseUrl { get; set; }

    public bool Configured => !string.IsNullOrWhiteSpace(ClientId);
    public string ResolvedTokenUrl => string.IsNullOrWhiteSpace(TokenUrl) ? DefaultTokenUrl : TokenUrl.Trim();
    public string ResolvedApiBaseUrl => string.IsNullOrWhiteSpace(ApiBaseUrl) ? DefaultApiBaseUrl : ApiBaseUrl.Trim().TrimEnd('/') + "/";
}
