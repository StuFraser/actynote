# Running and developing Actynote

This guide covers local setup, integration configuration, the API and development tools. For an overview of the app, see the [README](README.md).

## Getting started

### Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- PostgreSQL (local, on another machine, or via `docker compose`)
- An OpenAI-compatible model endpoint, e.g. [Ollama](https://ollama.com) running an
  8B instruct model

### 1. Dependencies (optional Docker route)

```bash
docker compose up -d          # PostgreSQL on :5432
```

### 2. Configure the API

The API host is `web/Actynote.Web.csproj` (ASP.NET Core), with native MVC controllers. Reusable service code lives in `application/Actynote.Application.csproj`. It reads `local.settings.json` during local runs. Production deployments should set `Cors__Origins__0` (and subsequent indexed values) to the exact Blazor origin(s).

```bash
cp local.settings.sample.json local.settings.json   # gitignored
```

Then edit `local.settings.json`. AI providers and models are configured in the app (the AI providers button in the top bar); there is no app-wide fallback.

| Setting | Example | Notes |
|---------|---------|-------|
| `ConnectionStrings__Postgres` | `Host=db;Database=actynote;Username=…;Password=…` | |
| `Auth__Mode` | `Dev` | `Dev` = fake user, no sign-in (Development only). Leave unset (Entra) once the app registrations exist; see [Sign-in](#4-sign-in-microsoft-entra-external-id) |
| `Auth__TenantId`, `Auth__ClientId` | *(GUIDs)* | Entra mode only: your tenant and the **API** app registration. `Auth__Audience` is an optional extra accepted audience |
| `Auth__Authority` | `https://<name>.ciamlogin.com/<tenant-id>/v2.0` | Entra External ID only. Where the API loads signing keys and the expected issuer from. Leave empty for a workforce tenant |
| `Encryption__Key` | *(32 random bytes, base64)* | `openssl rand -base64 32`. Needed to store API keys; back it up, as losing it makes stored keys unreadable |
| `Cors__Origins__0` | `http://localhost:5189` | Allowed Blazor origin; configure additional indexed values for more origins |

### 3. Create the database

```bash
dotnet tool restore
dotnet ef database update --project data/Actynote.Data.csproj --startup-project web/Actynote.Web.csproj
```

`dotnet ef` reads the connection string from `local.settings.json`. A
`ConnectionStrings__Postgres` environment variable, if set, takes precedence (useful in CI).
The `RequireOwners` migration deletes ownerless workspaces, AI providers, AI models,
integrations and note pushes (including dependent records where applicable) before making
their owner columns required. Back up an existing database before applying migrations.

### 4. Sign-in (Microsoft Entra External ID)

Sign-in uses **Microsoft Entra External ID**, Microsoft's service for public sign-up (email one-time
code, and social providers if you add them). It is free for the first 50,000 monthly active users;
check current pricing. Skip this section for local work and use dev mode (see [API](#api)).

The tenant and app IDs are not secrets: `blazor/wwwroot/appsettings.json` is downloaded by every
visitor, and there is no client secret anywhere. Security rests on the API validating every token.

One-off setup in the [Entra admin center](https://entra.microsoft.com):

1. **External tenant.** Entra ID → Overview → Manage tenants → Create → **External**. This needs an
   Azure subscription *in the directory you create it from* (otherwise the dropdown is empty). Choose
   the data location carefully: it cannot be changed. Then switch into the new tenant.
2. **API registration** (`Actynote API`): single tenant. Under *Expose an API*, accept the default
   Application ID URI (`api://<client-id>`) and add a scope `access_as_user` (admins and users).
3. **Web registration** (`Actynote Web`): add **Single-page application** redirect URIs for each
   front-end origin. Add the login callback (e.g. `http://localhost:5189/authentication/login-callback`)
   and the site root (e.g. `http://localhost:5189/`) so Entra can return users to the public landing page
   after logout. Repeat for the HTTPS debug origin and deployed URL.
   Under *API permissions* add `access_as_user` from the API and **grant admin consent**.
4. **User flow.** External Identities → User flows → New: *Email one-time passcode* (or with password),
   collecting **Display Name**, returned in the token (otherwise the name claim is `unknown`). Add the
   web app to the flow's *Applications*, or sign-up is not offered.

Then configure both sides:

| Where | Setting | Value |
|-------|---------|-------|
| `local.settings.json` | `Auth__Mode` | leave unset or `Entra` |
| | `Auth__TenantId` | the external tenant's id |
| | `Auth__Authority` | `https://<name>.ciamlogin.com/<tenant-id>/v2.0` |
| | `Auth__ClientId` | the **API** registration's client id |
| `blazor/wwwroot/appsettings.json` | `Auth:TenantId` | the external tenant's id |
| | `Auth:Authority` | `https://<name>.ciamlogin.com/<tenant-id>` |
| | `Auth:ClientId` | the **Web** registration's client id |
| | `Auth:ApiScope` | `api://<api-client-id>/access_as_user` |

Notes:

- **Issuer:** the API reads the expected issuer and signing keys from the tenant's published metadata.
  External ID uses `<tenant-id>.ciamlogin.com`, a workforce tenant `login.microsoftonline.com`.
  A workforce tenant also works: leave `Auth__Authority` empty and omit `Auth:Authority`.
  Workforce accounts must sign in with their tenant UPN (`you@<name>.onmicrosoft.com`); a personal
  Microsoft account is rejected unless invited as a guest.
- **Tiers:** each user has a `Tier` (`Lite` by default, or `Full`) in the `AppUsers` table, deliberately
  kept out of the identity provider so it stays swappable. Promote someone with
  `UPDATE "AppUsers" SET "Tier" = 'Full' WHERE "DisplayName" = '…';`. Per-tier limits are not enforced yet.
- **Sign-up is open:** anyone who finds the site can create an account, so per-user caps matter.

### 5. Push to other tools (optional)

Notes can be pushed from a category (the ⤴ button) to GitHub, Jira, Azure DevOps, Trello or a custom webhook
(Microsoft Planner is built too, but hidden until it has been tested). Each user adds their own connections with the 🔌 button; tokens are encrypted on
the server (`Encryption__Key`) and never shown again. A note pushed once is skipped next time
unless you choose to push it again. What each one needs:

| Platform | Connection | Server config |
| --- | --- | --- |
| **GitHub Issues** | owner, repository and a fine-grained personal access token with *Issues: read and write* on that repository. Each note becomes an issue labelled with its category. github.com only. | none |
| **Jira Cloud** | site URL (`*.atlassian.net`), account email, an [API token](https://id.atlassian.com/manage-profile/security/api-tokens) and a default project key. The project and issue type are chosen when you push. | none |
| **Azure DevOps** | organisation URL and a personal access token (*Work Items: Read & write*). | none |
| **Trello** | "Connect with Trello" (OAuth 2.0 + PKCE). | `Trello__ClientId`; callback URL `<front end origin>/trello-callback.html` registered on the Power-Up |
| **Microsoft Planner** (built, currently hidden from the connection picker: `Hidden: true` in `IntegrationCatalog`) | "Connect with Microsoft" (OAuth 2.0 + PKCE) with a **work or school** account (Planner isn't available on personal Microsoft accounts). The plan and bucket are chosen when you push. | `Planner__ClientId` (and `Planner__ClientSecret` for a Web registration) |
| **Webhook** | Public HTTPS endpoint and random signing secret (at least 32 characters). Each selected note is sent as a versioned JSON event with HMAC-SHA256 signature headers. Private/local network addresses and redirects are blocked. | none |

Webhook requests are one `POST` per note. The JSON envelope has `id`, `type` (`action_item.exported`), `version` (`1`), `created_at`, and `data` containing `workspace` and `action_item`. `source_quote` is `null` unless **Include the source quote** is selected. Headers are `X-Actynote-Event`, `X-Actynote-Delivery`, `Idempotency-Key`, `X-Actynote-Timestamp` (Unix seconds), and `X-Actynote-Signature`. The signature is `v1=` plus lowercase hex HMAC-SHA256 of the UTF-8 signing secret over `<timestamp>.<exact request body bytes>`. Receivers should compare signatures in constant time, reject timestamps outside their replay window (for example, five minutes), and deduplicate by delivery ID. A 2xx response marks that note delivered; other responses are reported as failures. Delivery is manual and at-most-once per push attempt; automatic retries and event subscriptions are not included.

**Enabling Trello** (once per Actynote installation, by the operator):

1. Create and configure the Actynote Trello OAuth application/Power-Up with Trello, allowing the scopes `read:board:trello`, `write:board:trello` and `offline_access`.
2. Register the exact deployed frontend callback URL, including any base path: `<front end base URL>/trello-callback.html`.
3. Set `Trello__ClientId` in the API host's application settings to that application's client ID. Set `Trello__ClientSecret` only if the registration requires one. Restart the API if needed.
4. Each user can then select **Connect with Trello** and approve access to their own account. They do not need to configure the application or know the client ID.

**Feedback:** Enable Discussions on the GitHub repository and create the `Ideas` and `Feedback` discussion categories. Configure `Feedback__GitHubToken` on the API host with a GitHub token that can write discussions on the repository. The default repository is `StuFraser/actynote`; self-hosters can set `Feedback__RepositoryOwner` and `Feedback__RepositoryName`. Feedback is public and posted under the token owner's account; the form warns users not to include private information. The token stays on the API server. Without it, submissions report an error.

**Registering the Planner app** (once per Actynote installation, in any Entra tenant):

1. Entra admin centre → App registrations → New. Supported account types: **Accounts in any
   organizational directory (multitenant)**.
2. Add the redirect URI `<front end origin>/trello-callback.html` (e.g. `http://localhost:5189/trello-callback.html`;
   the page's name is historical, it serves every provider). Register it under **Mobile and desktop
   applications** (a public client, no secret) or under **Web** with a client secret in
   `Planner__ClientSecret`. **Don't use *Single-page application*:** Microsoft only lets a browser
   redeem codes for that type, and Actynote redeems them on the server.
3. API permissions → Microsoft Graph → delegated **Tasks.ReadWrite** (users can consent themselves;
   some organisations require admin consent). `offline_access` is requested automatically.
4. Set `Planner__ClientId` to the application (client) ID.

### 6. Run

```bash
cd web && dotnet run            # API on http://localhost:5080/api
cd blazor && dotnet watch      # UI on http://localhost:5189
```

The front end finds the API through `blazor/wwwroot/appsettings.json` (`ApiBaseUrl`).

## API

Browsing to the API host's root redirects to the Swagger UI at `/swagger`, and the OpenAPI
document is at `/swagger/v1/swagger.json`. Both are publicly accessible in all environments;
Most API operations still require authentication; feedback submission is anonymous. In Swagger UI, use **Authorize** to enter an
Entra access token for the API. In local dev authentication mode, no token is needed.

Except for the anonymous feedback submission endpoint, API endpoints require sign-in: a valid access token from the configured Entra tenant (scope `access_as_user`), otherwise 401.
All data (workspaces, notes, AI providers) belongs to the signed-in user; other users' data returns 404. For local work without
sign-in, set `Auth__Mode=Dev` (a fixed fake user, no tokens; the API refuses to start with it outside Development) and leave the
`Auth` section of `blazor/wwwroot/appsettings.json` empty. Everything is under `/api`.

| Area | Routes |
|------|--------|
| Workspaces | `GET/POST workspaces`, `GET workspaces/{id}`, `PUT workspaces/{id}/source` (**wipes** notes, categories and runs), `POST workspaces/{id}/archive`, `POST workspaces/{id}/unarchive` |
| Extraction | `POST workspaces/{id}/extract` (`202`, or `409` if one is running; optional `{ aiModelId }`), `GET workspaces/{id}/runs`, `GET runs/{id}`, `POST runs/{id}/cancel` |
| Notes | `GET workspaces/{id}/actions` (includes merged notes), `POST workspaces/{id}/actions` (manual note; optional `sourceStart`/`sourceEnd` become its evidence), `PUT actions/{id}`, `DELETE actions/{id}` (returns the full note list; notes merged into it are freed), `PUT actions/{id}/category` |
| Merging | `POST actions/{id}/merge` `{ targetId }`, `POST actions/{id}/unmerge`, `POST actions/{id}/not-duplicate` `{ otherId }` |
| Categories | `GET/POST workspaces/{id}/categories`, `PUT/DELETE categories/{id}` |
| AI providers | `GET/POST ai/providers`, `PUT/DELETE ai/providers/{id}`, `POST ai/providers/{id}/models`, `PUT/DELETE ai/models/{id}`, `GET ai/models`, `POST ai/discover` (lists an endpoint's models; also "test connection") |

## Development

```bash
dotnet build
dotnet test
dotnet ef migrations add <Name> --project data/Actynote.Data.csproj --startup-project web/Actynote.Web.csproj
```

The PostgreSQL integration test is skipped unless `ACTYNOTE_TEST_POSTGRES` is set to a
test database connection string. It creates and drops a temporary schema, so the database
user must be allowed to create schemas. For example, set that variable in your shell and run
`dotnet test tests/Actynote.Core.Tests/Actynote.Core.Tests.csproj`. Use a test database, not production.

### Benchmarking models and window sizes

`tools/Actynote.Bench` runs the extraction pipeline over the documents in `samples/` (text, Markdown,
Word and PDF) for each model and window profile you list in `bench.json`, and writes a table plus JSON and
CSV results to `bench-results/` (gitignored). Use it to tune defaults and catch regressions after changing
prompts or the pipeline. Local servers must really run the context size you configure (for Ollama, check
`ollama ps`); otherwise the results are invalid, and the run warns that the prompt was truncated.

```bash
cp tools/Actynote.Bench/bench.sample.json tools/Actynote.Bench/bench.json   # gitignored; edit
dotnet run --project tools/Actynote.Bench -- --config tools/Actynote.Bench/bench.json --max-docs 2
```

For iterating on the pipeline plumbing, a 3–4B model is enough. Switch to an 8B model
when tuning prompts and checking how faithfully quotes are copied.

