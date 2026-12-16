using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Actynote.Core.Export;
using Actynote.Core.Integrations;
using Microsoft.Extensions.Options;

namespace Actynote.Application.Export;

/// <summary>
/// Creates Microsoft Planner tasks through Microsoft Graph using the user's OAuth access token (Bearer header), renewing it with the
/// refresh token when it is about to expire. The "scope" is the plan and the "item type" is the bucket; both are Graph ids chosen from
/// lists fetched live. A task's description is a separate resource, so each note takes two or three calls: create, read the details'
/// ETag, then patch the description in. The host comes from server config, never from the user.
/// </summary>
public sealed partial class PlannerTarget(IHttpClientFactory httpFactory, IOptions<PlannerOptions> options, PlannerOAuthClient oauth, TimeProvider clock) : IExportTarget
{
    public const int MaxTitle = 255, MaxPages = 5;
    private static readonly TimeSpan RefreshWindow = TimeSpan.FromMinutes(2);

    /// <summary>A new task's details aren't always readable at once; the read is retried this far apart (tests set it to zero).</summary>
    public TimeSpan RetryDelay { get; init; } = TimeSpan.FromMilliseconds(700);

    public IntegrationPlatform Platform => IntegrationPlatform.Planner;
    public string? ScopeLabel => "Plan";

    [GeneratedRegex("^[A-Za-z0-9_-]{16,64}$")]
    private static partial Regex IdPattern();

    /// <summary>Plan, bucket and task ids come from the client and end up in a URL path, so only Graph's own id shape is accepted.</summary>
    public static bool IsId(string? s) => s is not null && IdPattern().IsMatch(s);

    public async Task<PushOptionsDto> GetOptionsAsync(TargetConnection c, string? scope, CancellationToken ct)
    {
        try
        {
            IReadOnlyList<PushOption>? plans = null;
            var chosen = scope?.Trim();
            if (string.IsNullOrEmpty(chosen))
            {
                plans = await ListPlansAsync(c, ct);
                if (plans.Count == 0) return Fail("No plans were found for this account. Create or join a plan in Planner first.");
                chosen = plans[0].Value;
            }
            else if (!IsId(chosen)) return Fail("That isn't a Planner plan.");

            var buckets = Options((await GetAsync(c, $"planner/plans/{chosen}/buckets", ct))?["value"], "name");
            if (buckets.Count == 0) return new([], null, "That plan has no buckets. Add one in Planner first.", ScopeLabel, plans, chosen, "Add to bucket");
            return new(buckets, buckets[0].Value, null, ScopeLabel, plans, chosen, "Add to bucket");
        }
        catch (ExportAuthException ex) { return Fail(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return Fail($"Couldn't reach Microsoft Planner: {ex.Message}");
        }

        PushOptionsDto Fail(string error) => new([], null, error, ScopeLabel, ItemTypeLabel: "Add to bucket");
    }

    private async Task<IReadOnlyList<PushOption>> ListPlansAsync(TargetConnection c, CancellationToken ct)
    {
        var all = new List<PushOption>();
        var relative = "me/planner/plans";
        for (int page = 0; relative is not null && page < MaxPages; page++)
        {
            var json = await GetAsync(c, relative, ct);
            all.AddRange(Options(json?["value"], "title"));
            relative = NextLink(json?["@odata.nextLink"]?.GetValue<string>());
        }
        return all.OrderBy(p => p.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>
    /// The next page's address relative to the API base, or null. The bearer token is only ever sent to the configured Graph host, so
    /// a link pointing anywhere else is ignored.
    /// </summary>
    private string? NextLink(string? link)
    {
        var baseUri = new Uri(options.Value.ResolvedApiBaseUrl);
        if (string.IsNullOrEmpty(link) || !Uri.TryCreate(link, UriKind.Absolute, out var u)) return null;
        if (u.Scheme != baseUri.Scheme || !u.Authority.Equals(baseUri.Authority, StringComparison.OrdinalIgnoreCase)) return null;
        if (!u.AbsolutePath.StartsWith(baseUri.AbsolutePath, StringComparison.Ordinal)) return null;
        return u.AbsolutePath[baseUri.AbsolutePath.Length..] + u.Query;
    }

    private static List<PushOption> Options(JsonNode? array, string labelField) =>
        (array as JsonArray ?? [])
            .Select(n => (Id: n?["id"]?.GetValue<string>(), Name: n?[labelField]?.GetValue<string>()))
            .Where(x => IsId(x.Id) && !string.IsNullOrWhiteSpace(x.Name))
            .Select(x => new PushOption(x.Id!, x.Name!))
            .ToList();

    public async Task<PushOutcome> PushAsync(TargetConnection c, ExportItem item, PushChoices choices, CancellationToken ct)
    {
        if (!IsId(choices.Scope)) return new(item.NoteId, false, null, null, "Choose a plan.");
        if (!IsId(choices.ItemType)) return new(item.NoteId, false, null, null, "Choose a bucket.");

        string id;
        try
        {
            using var request = Build(c, HttpMethod.Post, "planner/tasks");
            request.Headers.TryAddWithoutValidation("Prefer", "return=representation");
            request.Content = new StringContent(new JsonObject
            {
                ["planId"] = choices.Scope,
                ["bucketId"] = choices.ItemType,
                ["title"] = PushText.Clip(PushText.Collapse(item.Title), MaxTitle),
            }.ToJsonString(), Encoding.UTF8, "application/json");
            var json = await SendAsync(request, ct);
            var created = json?["id"]?.GetValue<string>();
            if (!IsId(created)) return new(item.NoteId, false, null, null, "Planner answered without a task id.");
            id = created!;
        }
        catch (ExportAuthException) { throw; }
        catch (PlannerRequestException ex) { return new(item.NoteId, false, null, null, ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new(item.NoteId, false, null, null, $"Couldn't reach Microsoft Planner: {ex.Message}");
        }

        // The task now exists, so from here on it counts as pushed whatever happens: failing the note would invite a duplicate on retry.
        // If the description can't be added the task is still there, just without the notes text.
        try { await SetDescriptionAsync(c, id, PushText.PlainText(item), ct); }
        catch (Exception ex) when (ex is ExportAuthException or PlannerRequestException or HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { }

        return new(item.NoteId, true, id, BoardUrl(choices.Scope!), null);
    }

    /// <summary>A link to the plan's board; Graph returns no web address for a task. Planner's own sign-in resolves the tenant.</summary>
    public static string BoardUrl(string planId) => "https://tasks.office.com/Home/Planner/#/plantaskboard?planId=" + Uri.EscapeDataString(planId);

    private async Task SetDescriptionAsync(TargetConnection c, string taskId, string description, CancellationToken ct)
    {
        string? etag = null;
        for (int attempt = 0; attempt < 3 && etag is null; attempt++)
        {
            if (attempt > 0 && RetryDelay > TimeSpan.Zero) await Task.Delay(RetryDelay, ct);
            try { etag = (await GetAsync(c, $"planner/tasks/{taskId}/details", ct))?["@odata.etag"]?.GetValue<string>(); }
            catch (PlannerRequestException) when (attempt < 2) { /* not readable yet */ }
        }
        if (string.IsNullOrEmpty(etag)) return;

        using var patch = Build(c, HttpMethod.Patch, $"planner/tasks/{taskId}/details");
        patch.Headers.TryAddWithoutValidation("If-Match", etag);
        patch.Headers.TryAddWithoutValidation("Prefer", "return=minimal");
        patch.Content = new StringContent(new JsonObject { ["description"] = description, ["previewType"] = "description" }.ToJsonString(), Encoding.UTF8, "application/json");
        await SendAsync(patch, ct);
    }

    public static Dictionary<string, string> ToSecrets(PlannerTokens t) => new()
    {
        ["accessToken"] = t.AccessToken,
        ["refreshToken"] = t.RefreshToken,
        ["expiresAt"] = t.ExpiresAt.ToString("O"),
    };

    public async Task<IReadOnlyDictionary<string, string>?> RefreshSecretsAsync(TargetConnection c, CancellationToken ct)
    {
        if (c.Secret("accessToken").Length == 0)
            throw new ExportAuthException("This Planner connection has no sign-in saved. Edit it and choose Reconnect.");

        var expires = DateTimeOffset.TryParse(c.Secret("expiresAt"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var e)
            ? e : DateTimeOffset.MinValue;
        if (expires - clock.GetUtcNow() > RefreshWindow) return null;

        var refresh = c.Secret("refreshToken");
        if (refresh.Length == 0) throw new ExportAuthException("Planner access has expired. Edit the connection and choose Reconnect.");
        try { return ToSecrets(await oauth.RefreshAsync(refresh, ct)); }
        catch (PlannerOAuthException ex)
        {
            throw new ExportAuthException($"Planner access has expired and couldn't be renewed ({ex.Message}). Edit the connection and choose Reconnect.");
        }
    }

    private HttpRequestMessage Build(TargetConnection c, HttpMethod method, string relative)
    {
        var request = new HttpRequestMessage(method, options.Value.ResolvedApiBaseUrl + relative);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", c.Secret("accessToken"));
        request.Headers.Accept.Add(new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<JsonNode?> GetAsync(TargetConnection c, string relative, CancellationToken ct)
    {
        using var request = Build(c, HttpMethod.Get, relative);
        return await SendAsync(request, ct);
    }

    private async Task<JsonNode?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var http = httpFactory.CreateClient(AzureDevOpsTarget.HttpClientName);
        http.Timeout = TimeSpan.FromSeconds(30);
        using var response = await http.SendAsync(request, ct);
        var raw = await response.Content.ReadAsStringAsync(ct);
        var detail = Detail(raw);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ExportAuthException($"Microsoft didn't accept the sign-in ({PushText.Clip(detail ?? "no details", 200)}). Edit the connection and choose Reconnect.");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new ExportAuthException($"Planner says this account isn't allowed to do that ({PushText.Clip(detail ?? "no details", 200)}). It needs to be a member of the plan, and the app needs the Tasks.ReadWrite permission.");
        if (!response.IsSuccessStatusCode)
            throw new PlannerRequestException($"Planner refused it ({(int)response.StatusCode}): {PushText.Clip(detail ?? response.ReasonPhrase ?? "no details", 300)}");
        return string.IsNullOrWhiteSpace(raw) ? null : JsonNode.Parse(raw);
    }

    /// <summary>Graph errors look like { "error": { "code": "...", "message": "..." } }.</summary>
    private static string? Detail(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var e = JsonNode.Parse(raw)?["error"];
            var message = e?["message"]?.GetValue<string>();
            var code = e?["code"]?.GetValue<string>();
            var text = string.Join(": ", new[] { code, message }.Where(x => !string.IsNullOrWhiteSpace(x)));
            return PushText.Collapse(text.Length > 0 ? text : raw);
        }
        catch (System.Text.Json.JsonException) { return PushText.Collapse(raw); }
    }

    private sealed class PlannerRequestException(string message) : Exception(message);
}
