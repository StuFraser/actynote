using System.Text.Json.Nodes;
using Actynote.Core.Integrations;
using Microsoft.Extensions.Options;

namespace Actynote.Application.Export;

public sealed record PlannerTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>The sign-in was refused or failed; the message is safe to show the user.</summary>
public sealed class PlannerOAuthException(string message) : Exception(message);

/// <summary>Exchanges an authorization code (and later a refresh token) for Microsoft tokens. Talks only to the configured token URL.</summary>
public sealed class PlannerOAuthClient(IHttpClientFactory httpFactory, IOptions<PlannerOptions> options, TimeProvider clock)
{
    public bool Configured => options.Value.Configured;

    public Task<PlannerTokens> ExchangeCodeAsync(string code, string codeVerifier, string redirectUri, CancellationToken ct) =>
        PostAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = redirectUri,
            ["scope"] = PlannerAuth.Scopes,
        }, previousRefreshToken: null, ct);

    /// <summary>Microsoft rotates refresh tokens, so the response normally carries a new one that must replace the old.</summary>
    public Task<PlannerTokens> RefreshAsync(string refreshToken, CancellationToken ct) =>
        PostAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
            ["scope"] = PlannerAuth.Scopes,
        }, refreshToken, ct);

    private async Task<PlannerTokens> PostAsync(Dictionary<string, string> form, string? previousRefreshToken, CancellationToken ct)
    {
        var o = options.Value;
        if (!o.Configured) throw new PlannerOAuthException("Planner isn't set up on this server (Planner__ClientId is missing).");
        form["client_id"] = o.ClientId!.Trim();
        if (!string.IsNullOrWhiteSpace(o.ClientSecret)) form["client_secret"] = o.ClientSecret.Trim();   // "Web" registrations only

        try
        {
            var http = httpFactory.CreateClient(AzureDevOpsTarget.HttpClientName);
            http.Timeout = TimeSpan.FromSeconds(30);
            using var request = new HttpRequestMessage(HttpMethod.Post, o.ResolvedTokenUrl) { Content = new FormUrlEncodedContent(form) };
            using var response = await http.SendAsync(request, ct);
            var raw = await response.Content.ReadAsStringAsync(ct);

            JsonNode? json = null;
            try { json = JsonNode.Parse(raw); } catch (System.Text.Json.JsonException) { }

            if (!response.IsSuccessStatusCode)
            {
                var error = json?["error"]?.GetValue<string>();
                var detail = json?["error_description"]?.GetValue<string>() ?? error;
                if (error == "invalid_grant")
                    throw new PlannerOAuthException("Microsoft says that approval has expired or was already used. Connect again.");
                if (detail?.Contains("AADSTS9002327", StringComparison.Ordinal) == true)
                    throw new PlannerOAuthException("The Entra app registration is set up as a Single-page application, which Microsoft only lets a browser redeem. Register the redirect URI under 'Mobile and desktop applications' (no secret) or 'Web' (with Planner__ClientSecret) instead.");
                // Provider-controlled error details may echo the code, verifier, refresh token, or client secret.
                throw new PlannerOAuthException($"Microsoft refused the sign-in (HTTP {(int)response.StatusCode}). Check the app registration and try again.");
            }

            var access = json?["access_token"]?.GetValue<string>();
            if (string.IsNullOrEmpty(access)) throw new PlannerOAuthException("Microsoft answered without an access token.");
            var refresh = json?["refresh_token"]?.GetValue<string>() ?? previousRefreshToken;
            if (string.IsNullOrEmpty(refresh))
                throw new PlannerOAuthException("Microsoft didn't return a refresh token, so the connection would stop working within the hour. Check that the offline_access permission is allowed for the app.");
            var seconds = json?["expires_in"] is { } e ? Math.Clamp(ReadSeconds(e), 60, 86_400) : 3600;
            return new PlannerTokens(access, refresh, clock.GetUtcNow().AddSeconds(seconds));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new PlannerOAuthException($"Couldn't reach Microsoft's sign-in service: {ex.Message}");
        }
    }

    // Microsoft sends expires_in as a number; some gateways send it as a string.
    private static int ReadSeconds(JsonNode n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : int.TryParse(n.ToString(), out var p) ? p : 3600;

}
