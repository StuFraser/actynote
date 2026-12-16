using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Actynote.Core.Export;
using Actynote.Core.Integrations;

namespace Actynote.Application.Export;

/// <summary>
/// Creates Jira Cloud issues (REST API v3) with the account email and an API token (Basic auth). The "scope" is the project and the
/// "item type" is the issue type, both listed live; the saved project key and issue type are the defaults. Descriptions are sent as
/// Atlassian Document Format, which is what v3 requires. The site host is re-checked against the allow-list on every call.
/// </summary>
public sealed partial class JiraTarget(IHttpClientFactory httpFactory) : IExportTarget
{
    public const int MaxSummary = 255, MaxProjects = 500;

    public IntegrationPlatform Platform => IntegrationPlatform.Jira;
    public string? ScopeLabel => "Project";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_]{1,254}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex("^[0-9]{1,20}$")]
    private static partial Regex NumericId();

    /// <summary>Project keys and issue type ids come from the client and end up in a URL path or a payload, so only Jira's own shapes are accepted.</summary>
    public static bool IsProjectKey(string? s) => s is not null && KeyPattern().IsMatch(s);
    public static bool IsIssueTypeId(string? s) => s is not null && NumericId().IsMatch(s);

    public async Task<PushOptionsDto> GetOptionsAsync(TargetConnection c, string? scope, CancellationToken ct)
    {
        try
        {
            IReadOnlyList<PushOption>? projects = null;
            var chosen = scope?.Trim();
            var fallback = c.Setting("projectKey").Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(chosen))
            {
                try { projects = await ListProjectsAsync(c, ct); }
                catch (ExportAuthException) when (IsProjectKey(fallback)) { projects = [new(fallback, fallback)]; }
                if (projects.Count == 0) return new([], null, "No projects were found for this account.", ScopeLabel, ItemTypeLabel: "Issue type");
                chosen = projects.Any(p => p.Value == fallback) ? fallback : projects[0].Value;
            }
            else if (!IsProjectKey(chosen)) return Fail("That isn't a Jira project key.");

            using var request = Build(c, HttpMethod.Get, $"rest/api/3/issue/createmeta/{chosen}/issuetypes?maxResults=100");
            var json = await SendAsync(request, ct);
            var types = ((json?["issueTypes"] ?? json?["values"]) as JsonArray ?? [])
                .Where(t => t?["subtask"]?.GetValue<bool>() != true)
                .Select(t => (Id: t?["id"]?.ToString(), Name: t?["name"]?.GetValue<string>()))
                .Where(t => IsIssueTypeId(t.Id) && !string.IsNullOrWhiteSpace(t.Name))
                .Select(t => new PushOption(t.Id!, t.Name!))
                .ToList();
            if (types.Count == 0)
                return new([], null, $"{chosen} has no issue types you can create. Check your permissions on the project.", ScopeLabel, projects, chosen, "Issue type");

            var wanted = c.Setting("issueType").Trim();
            var preferred = types.FirstOrDefault(t => t.Label.Equals(wanted, StringComparison.OrdinalIgnoreCase))
                ?? types.FirstOrDefault(t => t.Label.Equals("Task", StringComparison.OrdinalIgnoreCase)) ?? types[0];
            return new(types, preferred.Value, null, ScopeLabel, projects, chosen, "Issue type");
        }
        catch (ExportAuthException ex) { return Fail(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return Fail($"Couldn't reach Jira: {ex.Message}");
        }

        PushOptionsDto Fail(string error) => new([], null, error, ScopeLabel, ItemTypeLabel: "Issue type");
    }

    private async Task<IReadOnlyList<PushOption>> ListProjectsAsync(TargetConnection c, CancellationToken ct)
    {
        var all = new List<PushOption>();
        for (int start = 0; all.Count < MaxProjects; )
        {
            using var request = Build(c, HttpMethod.Get, $"rest/api/3/project/search?maxResults=100&startAt={start}&orderBy=name");
            var json = await SendAsync(request, ct);
            var page = (json?["values"] as JsonArray ?? []).ToList();
            all.AddRange(page
                .Select(p => (Key: p?["key"]?.GetValue<string>(), Name: p?["name"]?.GetValue<string>()))
                .Where(p => IsProjectKey(p.Key))
                .Select(p => new PushOption(p.Key!, string.IsNullOrWhiteSpace(p.Name) ? p.Key! : $"{p.Name} ({p.Key})")));
            if (page.Count == 0 || json?["isLast"]?.GetValue<bool>() != false) break;
            start += page.Count;
        }
        return all;
    }

    public async Task<PushOutcome> PushAsync(TargetConnection c, ExportItem item, PushChoices choices, CancellationToken ct)
    {
        if (!IsProjectKey(choices.Scope)) return new(item.NoteId, false, null, null, "Choose a project.");
        if (!IsIssueTypeId(choices.ItemType)) return new(item.NoteId, false, null, null, "Choose an issue type.");
        try
        {
            using var request = Build(c, HttpMethod.Post, "rest/api/3/issue");
            request.Content = new StringContent(BuildIssue(item, choices.Scope!, choices.ItemType).ToJsonString(), Encoding.UTF8, "application/json");
            var json = await SendAsync(request, ct);
            var key = json?["key"]?.GetValue<string>();
            return key is null
                ? new(item.NoteId, false, null, null, "Jira answered without an issue key.")
                : new(item.NoteId, true, key, $"{Site(c)}/browse/{key}", null);
        }
        catch (ExportAuthException) { throw; }
        catch (JiraRequestException ex) { return new(item.NoteId, false, null, null, ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new(item.NoteId, false, null, null, $"Couldn't reach Jira: {ex.Message}");
        }
    }

    /// <summary>The create-issue payload. Public so the field mapping can be tested without HTTP.</summary>
    public static JsonObject BuildIssue(ExportItem item, string projectKey, string issueTypeId) => new()
    {
        ["fields"] = new JsonObject
        {
            ["project"] = new JsonObject { ["key"] = projectKey },
            ["issuetype"] = new JsonObject { ["id"] = issueTypeId },
            ["summary"] = PushText.Clip(PushText.Collapse(item.Title), MaxSummary),
            ["description"] = BuildDescription(item),
        },
    };

    /// <summary>Atlassian Document Format: summary, owner/due/category, the source quote, a rule and the provenance footer.</summary>
    public static JsonObject BuildDescription(ExportItem item)
    {
        var content = new JsonArray();
        if (!string.IsNullOrWhiteSpace(item.Summary)) content.Add(Paragraph(Text(PushText.Collapse(item.Summary))));

        var meta = new List<(string Label, string Value)>();
        if (!string.IsNullOrWhiteSpace(item.Owner)) meta.Add(("Owner", PushText.Collapse(item.Owner)));
        if (!string.IsNullOrWhiteSpace(item.Due)) meta.Add(("Due", PushText.Collapse(item.Due)));
        if (!string.IsNullOrWhiteSpace(item.CategoryName)) meta.Add(("Category", PushText.Collapse(item.CategoryName)));
        if (meta.Count > 0)
        {
            var nodes = new List<JsonNode>();
            foreach (var (label, value) in meta)
            {
                if (nodes.Count > 0) nodes.Add(Text("  ·  "));
                nodes.Add(Text(label + ": ", "strong"));
                nodes.Add(Text(value));
            }
            content.Add(Paragraph(nodes.ToArray()));
        }

        if (!string.IsNullOrWhiteSpace(item.SourceQuote))
            content.Add(new JsonObject
            {
                ["type"] = "blockquote",
                ["content"] = new JsonArray(Paragraph(Text("“" + PushText.Clip(PushText.Collapse(item.SourceQuote), AzureDevOpsTarget.MaxQuote) + "”"))),
            });

        content.Add(new JsonObject { ["type"] = "rule" });
        content.Add(Paragraph(Text(PushText.Collapse(item.Provenance()), "em")));
        return new JsonObject { ["type"] = "doc", ["version"] = 1, ["content"] = content };
    }

    private static JsonObject Paragraph(params JsonNode[] inline) => new() { ["type"] = "paragraph", ["content"] = new JsonArray(inline) };

    // ADF rejects empty text nodes, so callers only pass non-empty text.
    private static JsonObject Text(string text, string? mark = null)
    {
        var node = new JsonObject { ["type"] = "text", ["text"] = text };
        if (mark is not null) node["marks"] = new JsonArray(new JsonObject { ["type"] = mark });
        return node;
    }

    private static string Site(TargetConnection c)
    {
        var site = c.Setting("siteUrl").Trim().TrimEnd('/');
        var field = IntegrationCatalog.Field(IntegrationPlatform.Jira, "siteUrl");
        // Re-checked here, not just when saved: the server must never send credentials to a host that isn't Jira Cloud.
        if (!Uri.TryCreate(site, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !IntegrationValidation.HostAllowed(site, field!.AllowedHosts!))
            throw new ExportAuthException("The site URL isn't a Jira Cloud address (your-site.atlassian.net). Edit the connection.");
        return $"{u.Scheme}://{u.Authority}";
    }

    private static HttpRequestMessage Build(TargetConnection c, HttpMethod method, string relative)
    {
        var request = new HttpRequestMessage(method, $"{Site(c)}/{relative}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{c.Setting("email").Trim()}:{c.Secret("apiToken")}")));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private async Task<JsonNode?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var http = httpFactory.CreateClient(AzureDevOpsTarget.HttpClientName);
        http.Timeout = TimeSpan.FromSeconds(30);
        using var response = await http.SendAsync(request, ct);
        var raw = await response.Content.ReadAsStringAsync(ct);

        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Found or HttpStatusCode.Redirect)
            throw new ExportAuthException("Jira rejected the email or API token. Check the token hasn't been revoked and the email is the one it was created under.");
        if (response.StatusCode == HttpStatusCode.Forbidden)
            throw new ExportAuthException("This account isn't allowed to do that in Jira. It needs permission to browse the project and create issues in it.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ExportAuthException("Jira couldn't find that site or project. Check the connection's site URL and the project key.");
        if (!response.IsSuccessStatusCode)
            throw new JiraRequestException($"Jira refused it ({(int)response.StatusCode}): {PushText.Clip(PushText.Collapse(Detail(raw) ?? response.ReasonPhrase ?? "no details"), 300)}");
        return string.IsNullOrWhiteSpace(raw) ? null : JsonNode.Parse(raw);
    }

    /// <summary>Jira reports problems as errorMessages (general) and errors (per field, e.g. "summary": "…").</summary>
    private static string? Detail(string raw)
    {
        try
        {
            var json = JsonNode.Parse(raw);
            var general = (json?["errorMessages"] as JsonArray ?? []).Select(m => m?.GetValue<string>());
            var fields = (json?["errors"] as JsonObject ?? []).Select(kv => $"{kv.Key}: {kv.Value}");
            var joined = string.Join("; ", general.Concat(fields).Where(x => !string.IsNullOrWhiteSpace(x)));
            return joined.Length == 0 ? null : joined;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    private sealed class JiraRequestException(string message) : Exception(message);
}
