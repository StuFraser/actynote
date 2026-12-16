namespace Actynote.Core.Integrations;

/// <summary>Platforms notes can be pushed to. Stored by name, so don't rename members.</summary>
public enum IntegrationPlatform
{
    GitHub,
    Trello,
    AzureDevOps,
    Jira,
    Planner,
    Webhook,
}

public enum FieldKind
{
    Text,
    Url,
    /// <summary>Write-only: encrypted on the server and never sent back to the client.</summary>
    Secret,
}

/// <param name="Key">Stable identifier used in storage and requests.</param>
/// <param name="Default">Pre-filled on new connections, and used when the field is left empty.</param>
/// <param name="AllowedHosts">For URL fields the server will call: exact hosts, or suffixes starting with "." (".visualstudio.com").
/// Stops a saved URL from pointing the server at an internal address.</param>
public sealed record FieldDef(
    string Key,
    string Label,
    FieldKind Kind = FieldKind.Text,
    bool Required = true,
    string? Help = null,
    string? Placeholder = null,
    string? Default = null,
    IReadOnlyList<string>? AllowedHosts = null,
    int MinimumLength = 0)
{
    public bool IsSecret => Kind == FieldKind.Secret;
}

/// <param name="UsesOAuth">Connected by approving access in a pop-up rather than filling in fields; the server stores the resulting tokens.</param>
/// <param name="Hidden">Built but not offered when adding a connection (not ready to test or support). Existing connections still show and work.</param>
public sealed record PlatformDef(
    IntegrationPlatform Platform,
    string Name,
    string Description,
    IReadOnlyList<FieldDef> Fields,
    string? HelpUrl = null,
    bool UsesOAuth = false,
    bool Hidden = false);

/// <summary>
/// What each platform needs from the user. The Blazor form is generated from this and the API validates against it, so
/// adding a platform's configuration is one entry here (the push implementation is a separate piece).
/// </summary>
public static class IntegrationCatalog
{
    public static IReadOnlyList<PlatformDef> All { get; } =
    [
        new(IntegrationPlatform.GitHub, "GitHub Issues", "Create an issue in a repository for each note.",
        [
            new("owner", "Owner", Help: "The user or organisation that owns the repository.", Placeholder: "octocat"),
            new("repo", "Repository", Placeholder: "hello-world"),
            new("token", "Personal access token", FieldKind.Secret,
                Help: "A fine-grained token with Issues: read and write on this repository."),
            new("labels", "Default labels", Required: false, Help: "Comma-separated; applied to every issue.", Placeholder: "actynote, triage"),
        ], "https://github.com/settings/personal-access-tokens"),

        new(IntegrationPlatform.Trello, "Trello", "Create a card on a list for each note. The board and list are chosen each time you push.",
            [], UsesOAuth: true),

        new(IntegrationPlatform.AzureDevOps, "Azure DevOps", "Create a work item in a project for each note.",
        [
            new("organizationUrl", "Organisation URL", FieldKind.Url, Placeholder: "https://dev.azure.com/your-org",
                Help: "Azure DevOps Services only (dev.azure.com or your-org.visualstudio.com).", AllowedHosts: ["dev.azure.com", ".visualstudio.com"]),
            new("project", "Default project", Required: false, Placeholder: "My Project",
                Help: "Pre-selected when you push. The project, work item type and area path are chosen each time."),
            new("pat", "Personal access token", FieldKind.Secret, Help: "Needs the Work Items (Read & write) scope."),
        ]),

        new(IntegrationPlatform.Jira, "Jira", "Create an issue in a project for each note (Jira Cloud).",
        [
            new("siteUrl", "Site URL", FieldKind.Url, Placeholder: "https://your-site.atlassian.net",
                Help: "Jira Cloud only (your-site.atlassian.net).", AllowedHosts: [".atlassian.net", ".jira.com"]),
            new("email", "Account email", Help: "The Atlassian account the API token belongs to."),
            new("apiToken", "API token", FieldKind.Secret),
            new("projectKey", "Project key", Placeholder: "ABC"),
            new("issueType", "Issue type", Default: "Task", Help: "Name of an issue type in the project, e.g. Task, Bug, Story."),
        ], "https://id.atlassian.com/manage-profile/security/api-tokens"),

        new(IntegrationPlatform.Planner, "Microsoft Planner", "Create a task in a plan for each note. The plan and bucket are chosen each time you push. Work or school accounts only.",
            [], UsesOAuth: true, Hidden: true),   // hidden until it has been tested against a real tenant

        new(IntegrationPlatform.Webhook, "Webhook", "Send each selected action item as signed JSON to an HTTPS endpoint.",
        [
            new("url", "Endpoint URL", FieldKind.Url, Placeholder: "https://example.com/actynote", Help: "HTTPS only. The endpoint must be publicly reachable; local and private network addresses are blocked."),
            new("signingSecret", "Signing secret", FieldKind.Secret, Help: "Use a random secret of at least 32 characters. Actynote signs every request with HMAC-SHA256.", MinimumLength: 32),
        ]),
    ];

    public static FieldDef? Field(IntegrationPlatform platform, string key) => Get(platform).Fields.FirstOrDefault(f => f.Key == key);

    public static PlatformDef Get(IntegrationPlatform platform) => All.First(p => p.Platform == platform);
}
