namespace Actynote.Core.Integrations;

/// <summary>
/// Microsoft Planner sign-in: the Microsoft identity platform (authorization code + PKCE), asking for Microsoft Graph's Planner scope.
/// Planner exists only for work or school accounts, so the "organizations" endpoint is used and personal Microsoft accounts are not offered.
/// </summary>
public static class PlannerAuth
{
    public const string AuthorizeEndpoint = "https://login.microsoftonline.com/organizations/oauth2/v2.0/authorize";

    /// <summary>Tasks.ReadWrite covers listing plans and buckets and creating tasks; offline_access is what returns a refresh token.</summary>
    public const string Scopes = "https://graph.microsoft.com/Tasks.ReadWrite offline_access";

    /// <summary>Shares Trello's callback page (its name is historical): it only relays code and state back to the app, and the app knows which sign-in it started.</summary>
    public const string CallbackPage = TrelloAuth.CallbackPage;

    public static string AuthorizeUrl(string clientId, string redirectUri, string state, string codeChallenge) =>
        AuthorizeEndpoint
        + "?client_id=" + Uri.EscapeDataString(clientId.Trim())
        + "&response_type=code"
        + "&redirect_uri=" + Uri.EscapeDataString(redirectUri)
        + "&response_mode=query"
        + "&scope=" + Uri.EscapeDataString(Scopes)
        + "&state=" + Uri.EscapeDataString(state)
        + "&prompt=select_account"
        + "&code_challenge=" + Uri.EscapeDataString(codeChallenge)
        + "&code_challenge_method=S256";
}
