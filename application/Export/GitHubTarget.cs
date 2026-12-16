using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Actynote.Core.Export;
using Actynote.Core.Integrations;

namespace Actynote.Application.Export;

/// <summary>
/// Creates GitHub issues in the repository saved on the connection, with a personal access token (fine-grained, Issues: read and write).
/// The host is fixed (api.github.com); owner and repository come from the saved connection and are validated before they reach a URL path.
/// There is no "scope" to choose at push time, so the dialog offers a single "Issue" choice.
/// </summary>
public sealed partial class GitHubTarget(IHttpClientFactory httpFactory) : IExportTarget
{
    public const string ApiBase = "https://api.github.com/";
    public const string ApiVersion = "2022-11-28";
    public const int MaxTitle = 256, MaxLabel = 50, MaxLabels = 20;

    public IntegrationPlatform Platform => IntegrationPlatform.GitHub;
    public string? ScopeLabel => null;

    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$")]
    private static partial Regex OwnerPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepoPattern();

    public static bool IsOwner(string? s) => s is not null && OwnerPattern().IsMatch(s);
    public static bool IsRepo(string? s) => s is not null && RepoPattern().IsMatch(s) && s is not ("." or "..");

    public async Task<PushOptionsDto> GetOptionsAsync(TargetConnection c, string? scope, CancellationToken ct)
    {
        try
        {
            var (owner, repo) = Repository(c);
            var json = await SendAsync(Build(c, HttpMethod.Get, $"repos/{owner}/{repo}"), ct);
            if (json?["has_issues"]?.GetValue<bool>() == false)
                return Fail($"Issues are turned off for {owner}/{repo}. Turn them on in the repository's settings.");
            return new([new PushOption("Issue", $"Issue in {json?["full_name"]?.GetValue<string>() ?? owner + "/" + repo}")], "Issue", null);
        }
        catch (ExportAuthException ex) { return Fail(ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return Fail($"Couldn't reach GitHub: {ex.Message}");
        }

        static PushOptionsDto Fail(string error) => new([], null, error);
    }

    public async Task<PushOutcome> PushAsync(TargetConnection c, ExportItem item, PushChoices choices, CancellationToken ct)
    {
        try
        {
            var (owner, repo) = Repository(c);
            using var request = Build(c, HttpMethod.Post, $"repos/{owner}/{repo}/issues");
            request.Content = new StringContent(BuildIssue(item, c.Setting("labels")).ToJsonString(), Encoding.UTF8, "application/json");
            var json = await SendAsync(request, ct);
            var number = json?["number"]?.ToString();
            return number is null
                ? new(item.NoteId, false, null, null, "GitHub answered without an issue number.")
                : new(item.NoteId, true, number, json?["html_url"]?.GetValue<string>(), null);
        }
        catch (ExportAuthException) { throw; }
        catch (GitHubRequestException ex) { return new(item.NoteId, false, null, null, ex.Message); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            return new(item.NoteId, false, null, null, $"Couldn't reach GitHub: {ex.Message}");
        }
    }

    /// <summary>The issue payload. Public so the field mapping can be tested without HTTP.</summary>
    public static JsonObject BuildIssue(ExportItem item, string? defaultLabels)
    {
        var labels = new List<string>();
        foreach (var l in (defaultLabels ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                     .Append(item.CategoryName ?? ""))
        {
            var label = PushText.Clip(PushText.Collapse(l.Replace(",", " ")), MaxLabel);
            if (label.Length > 0 && !labels.Contains(label, StringComparer.OrdinalIgnoreCase)) labels.Add(label);
        }
        var issue = new JsonObject
        {
            ["title"] = PushText.Clip(PushText.Collapse(item.Title), MaxTitle),
            ["body"] = PushText.Markdown(item),
        };
        if (labels.Count > 0) issue["labels"] = new JsonArray(labels.Take(MaxLabels).Select(l => (JsonNode)JsonValue.Create(l)!).ToArray());
        return issue;
    }

    private static (string Owner, string Repo) Repository(TargetConnection c)
    {
        var owner = c.Setting("owner").Trim();
        var repo = c.Setting("repo").Trim();
        // These end up in a URL path, so anything that isn't a plain GitHub name is refused rather than escaped.
        if (!IsOwner(owner) || !IsRepo(repo)) throw new ExportAuthException("The owner or repository saved on this connection isn't a valid GitHub name. Edit the connection.");
        return (owner, repo);
    }

    private static HttpRequestMessage Build(TargetConnection c, HttpMethod method, string relative)
    {
        var request = new HttpRequestMessage(method, ApiBase + relative);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", c.Secret("token"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", ApiVersion);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Actynote", "1.0"));   // GitHub rejects requests without one
        return request;
    }

    private async Task<JsonNode?> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var _ = request;
        var http = httpFactory.CreateClient(AzureDevOpsTarget.HttpClientName);
        http.Timeout = TimeSpan.FromSeconds(30);
        using var response = await http.SendAsync(request, ct);
        var raw = await response.Content.ReadAsStringAsync(ct);
        string? message = null;
        JsonNode? json = null;
        try { json = JsonNode.Parse(raw); message = json?["message"]?.GetValue<string>(); } catch (System.Text.Json.JsonException) { }

        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new ExportAuthException("GitHub rejected the token. Check that it hasn't expired or been revoked.");
        if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            if (response.Headers.TryGetValues("x-ratelimit-remaining", out var left) && left.FirstOrDefault() == "0" || message?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true)
                throw new ExportAuthException("GitHub's rate limit was reached. Wait a few minutes and try again.");
            throw new ExportAuthException("The token isn't allowed to do that. A fine-grained token needs Issues: read and write on this repository.");
        }
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new ExportAuthException("GitHub couldn't find that repository, or the token has no access to it. Check the owner, repository and the token's repository access.");
        if (response.StatusCode == HttpStatusCode.Gone)
            throw new ExportAuthException("Issues are turned off for this repository.");
        if (!response.IsSuccessStatusCode)
            throw new GitHubRequestException($"GitHub refused it ({(int)response.StatusCode}): {PushText.Clip(PushText.Collapse(Detail(json, message) ?? response.ReasonPhrase ?? "no details"), 300)}");
        return json;
    }

    /// <summary>422 responses list what was wrong in an errors array; fold it into the message.</summary>
    private static string? Detail(JsonNode? json, string? message)
    {
        var errors = (json?["errors"] as JsonArray ?? [])
            .Select(e => e is JsonValue v && v.TryGetValue<string>(out var s) ? s : e?["message"]?.GetValue<string>() ?? e?["code"]?.GetValue<string>())
            .Where(x => !string.IsNullOrWhiteSpace(x));
        var joined = string.Join("; ", errors);
        return joined.Length == 0 ? message : $"{message} ({joined})";
    }

    private sealed class GitHubRequestException(string message) : Exception(message);
}
