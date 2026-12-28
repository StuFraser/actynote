# Actynote

From information to action.

Paste in a meeting transcript, project plan or contract. Actynote uses an LLM to
extract action points and shows them as sticky notes. Click a note and the passage it
came from is highlighted in the source, so every action point can be traced back to its
evidence.

The aim is for notes to be grouped into categories and published per category to other
tools (email, GitHub Issues, Azure DevOps, Jira, Trello, calendars). It's built for
business analysts, project consultants and anyone else with long documents full of
things that need doing.

> **Status:** early development. You can add documents, extract and manage action notes,
> organise them into categories, sign in with Microsoft Entra, and export or push notes to
> other tools. See the [Roadmap](#roadmap) for work in progress. The web API enforces
> authentication when Entra is configured; use development mode only for local work.

## What you can do

- **Extract** action points from pasted text or an uploaded `.txt`, `.md`, `.docx` or text-based
  `.pdf` file. Long documents are split into token-sized
  windows, extracted window by window, then consolidated. You can cancel a run part-way.
- **Trace** every note to its source: click a note and its evidence is highlighted.
- **Edit** notes (title, summary, owner, due date, colour) and filter by party, deadline
  and possible duplicates.
- **Add and delete** notes. Right-click a note for Edit / Delete (delete asks first).
  Add your own note by right-clicking empty space in a notes panel, or by selecting a
  passage in the source and clicking "New note from selection", which attaches the passage
  as the note's evidence. Manual notes survive re-extraction.
- **Categorise** notes: add, rename, recolour and delete categories per workspace, and drag
  notes between Uncategorised and the categories.
- **Merge duplicates.** Likely repeats are merged automatically; notes that *might* be the
  same task are flagged ⚠ for you to review. Merging is non-destructive and can be undone.
- **Share by email.** Turn Uncategorised, a category or everything into a plain-text email: preview it,
  choose the notes and details, then open it in your mail program or copy it. Nothing is sent from
  Actynote, so it needs no credentials. Very long lists are cut at a whole note (mail links are
  length-limited); Copy always gets the full text.
- **Export to a file.** The ⇩ Export menu beside a category's tabs saves it as Markdown, CSV or Excel
  (.xlsx), built in the browser with no upload. Email is in the same menu.
- **Choose the model** for each extraction from the providers you've configured.
- **Archive** workspaces (read-only) and keep several documents side by side.

There is a built-in **Help** page (the `?` in the top bar) written for end users.

## Bring your own AI

Actynote doesn't host a model. It talks to an **OpenAI-compatible
chat-completions endpoint**, so it works with Ollama, LM Studio, OpenAI, Azure OpenAI,
OpenRouter and others. It only uses plain chat completions plus `response_format`, with
no code specific to any one backend.

Providers and models are managed in the app (the ⚙ in the top bar): add a provider,
choose a model, and start extracting with the defaults. Per-workspace **Brief**,
**Balanced** and **Detailed** settings control chunk size and the amount of detail requested.
Set each model's context window to what its server actually loads. Actynote calculates the
maximum response capacity for each request from the context left after its prompt, keeping a
10% safety margin for token-estimation and provider differences; there is no separate output
reservation to tune. This is a ceiling, so a model can finish sooner. Response-format and
**Thinking** controls are under Advanced settings for troubleshooting. Thinking (Model default,
Off, Low, Medium, High) is sent as the OpenAI-style `reasoning_effort`
parameter, only when set. Reasoning models such as Qwen 3.5 or Gemma 4 spend context on
hidden reasoning; turning it off can make extraction faster. Leave it on Model default for
non-reasoning models (e.g. Llama 3.1) and for services
that reject the parameter; DeepSeek-R1 ignores it. API keys are encrypted at rest and are
never sent back to the browser. The model for each extraction is picked from a dropdown.

Configure an AI provider and model in the app before running an extraction. There is no app-wide default or fallback model.

In production, AI endpoints must use HTTPS and resolve only to public network addresses;
redirects and URLs containing credentials are rejected. Local or private endpoints such as
Ollama are available when the API runs in the Development environment. These rules apply
to both model discovery and extraction. A provider's URL cannot be changed after it is
created: add a new provider for a different endpoint. Testing an existing provider uses
its saved URL; a saved key is never sent to a different URL.

**Window size affects quality.** The context window you give a model decides how big each
extraction window is, and smaller windows often surface more (and more detailed) notes at
the cost of speed and some near-duplicates. See "Getting better results" in the Help page.

## How source linking works

LLMs are bad at counting characters, so the model never returns character positions.

1. **Normalise:** at ingest, line endings are normalised once. After that, the source
   text never changes.
2. **Segment:** the text is split into non-overlapping segments of at most 512
   characters, labelled `S1`, `S2`, and so on. Splitting tries structural units first
   (paragraphs for prose, speaker turns for transcripts), then sentences, then the last
   whitespace before the limit. Words are never split.
3. **Extract:** the model sees `[S12] text…` and returns JSON. Each action point lists
   its evidence as a segment ID plus a short verbatim quote:
   ```json
   { "action_points": [{
       "id": "ap_1", "title": "Send revised budget to finance",
       "summary": "…", "owner": "Sam", "due": "Friday",
       "evidence": [{ "segment_id": "S12", "quote": "I'll get the revised budget over by Friday" }]
   }]}
   ```
4. **Validate and resolve:** the code drops evidence that points at segment IDs that
   don't exist (a guard against hallucination). It then finds each quote inside its
   segment, trying in order:
   - **exact** match
   - **normalised** match: ignores whitespace, curly quotes, dashes and case, and copes
     with `…` in the quote
   - **whole segment**: if the quote still can't be found, the whole segment is
     highlighted and the note is flagged low confidence

Extraction runs **asynchronously**. `POST …/extract` returns `202`, a hosted background
worker calls the model, and the front end polls the run until it finishes. A run can be
cancelled (`POST /api/runs/{id}/cancel`). Notes are only written when a run finishes, so
cancelling or failing never touches existing notes. Extractions can run concurrently.
If the API restarts, unfinished runs are marked failed; start them again to retry.

## Duplicates and merging

Overlapping windows report some tasks twice, and the same task can be raised more than
once in a document (a request, then a later confirmation).

- **Automatic:** repeats from the same passage are merged in code, and the model's
  "exactly the same task" suggestions in the consolidation pass are applied. The model only
  suggests; code does the merging, so evidence is never rewritten. A **Merging** setting
  (low / medium / aggressive, next to the model dropdown) controls how readily it merges:
  low only flags, medium merges clear repeats (and won't merge notes with clearly different
  owners), aggressive also merges differently-worded repeats. Long lists are consolidated in batches.
- **Flagged:** the consolidation pass also lists notes that *might* be the same task, and a
  whole-document title comparison adds more. These show a ⚠ and are never merged
  automatically.
- **Manual:** drag a note onto another, or use the buttons in a note's detail view, to merge
  it into that note. A merged note keeps its own text and evidence, is hidden on the main
  screen, follows its parent's category, and can be unmerged.

## Architecture

```
Blazor WASM  ──HTTP──▶  ASP.NET Core Web API  ──▶  PostgreSQL
 (browser)                         │                  ▲
                                   └── hosted extraction worker
                                             │
                                OpenAI-compatible endpoint (Ollama, LM Studio, hosted…)
```

| Folder   | Project                    | Purpose |
|----------|----------------------------|---------|
| `core/`  | `Actynote.Core`        | Shared extraction/domain logic, DTOs, validation, and export formatting. |
| `application/` | `Actynote.Application` | Shared API services, authentication, AI clients, integrations, and extraction pipeline used by both hosts. |
| `data/`  | `Actynote.Data`        | EF Core DbContext, entities, migrations (Npgsql), API-key encryption. |
| `web/`   | `Actynote.Web`          | Current ASP.NET Core Web API host, with native controllers and a background extraction worker. |
| `blazor/`| `Actynote.Blazor`      | Standalone Blazor WebAssembly front end, including the Help page. |
| `tests/` | `Actynote.Core.Tests` | xUnit tests for core logic, validation, key encryption, and email export. |
| `tools/` | `Actynote.Bench`       | Benchmark harness: runs the real extraction pipeline over `samples/` for every model × window-size combination, with no database or UI. See `tools/Actynote.Bench/README.md`. |

Rules worth knowing:
- `blazor` holds no secrets. Everything in it can be downloaded by anyone, and it
  reaches data only through the API.
- `core` must not reference EF Core, Npgsql or Azure SDKs.
- AI access goes through `IActionExtractor`, built per run from the chosen model.
  Export targets that call external services will be separate implementations of one shared interface.

### Why the API runs as a web app

An extraction can spend minutes waiting for a third-party model endpoint to finish. In a
short-lived serverless request, that waiting time can keep an invocation active and make
per-run costs harder to predict. The current host is a conventional ASP.NET Core Web
API with its own background extraction worker, so deployment can use an App Service plan
that fits the stage of the project. An F1 plan may be suitable for an early, low-volume
trial; its free-tier limits are not a promise of uninterrupted background processing.

Extraction jobs are recorded in PostgreSQL. Unfinished jobs are marked failed on startup
and are not retried automatically, avoiding accidental repeat AI requests and charges.
The current worker runs in the web process, so long-running work still depends on that
process staying available. Production use may call for an always-on paid plan or a separate
durable worker. Startup recovery assumes a single API instance; do not run multiple instances
without coordinating recovery and job ownership.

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

Then edit `local.settings.json`. AI providers and models are configured in the app (⚙ in the top bar); there is no app-wide fallback.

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
API operations still require authentication. In Swagger UI, use **Authorize** to enter an
Entra access token for the API. In local dev authentication mode, no token is needed.

Every endpoint requires sign-in: a valid access token from the configured Entra tenant (scope `access_as_user`), otherwise 401.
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

## Roadmap

1. ✅ **Walking skeleton:** paste, segment, single-window extraction, notes, highlighting
2. ✅ (mostly) **Large documents:** token-budgeted windows with overlap, de-duplication in
   code plus a model consolidation pass, cancel and timeout handling, a benchmark harness
   (`tools/Actynote.Bench`). Still to do: fuzzy quote matching (about 5% of quotes fall back
   to whole-segment highlighting in testing). Consolidation is now batched so small windows
   don't skip it, but it only compares notes within a batch (position order)
3. **Categories** ✅ (add/rename/delete, drag and drop), **bring-your-own AI settings** ✅,
   **duplicate flags and merging** ✅, in-app **Help** ✅, **manual notes** ✅,
   **deleting notes** ✅
4. ✅ **File upload:** txt, md, PDF (text only, no OCR), docx. Tables and multi-column PDFs
   are not yet checked closely
5. Sign-in (Entra External ID, open sign-up), per-user data and AI provider settings: 🚧 sign-in,
   token validation, per-user data and the Lite/Full `Tier` column are done; SSRF guard and the
   per-tier usage limits still to do
6. Export per category: ✅ **email** (preview, then open in your mail program or copy; no credentials),
   ✅ **Markdown, CSV and Excel files** (built in the browser).
   ✅ **Push** to GitHub Issues, Jira, Azure DevOps, Trello and Microsoft Planner, behind one shared
   interface (`IExportTarget`). Still to do: a test-connection button, GitHub OAuth instead of tokens, and
   targets for Linear, Asana and others
7. Deployment: ASP.NET Core web app + Azure Database for PostgreSQL; front end on GitHub
   Pages or Azure Static Web Apps.

## License

Copyright (C) 2026 Stuart Fraser

Actynote is licensed under the [GNU Affero General Public License v3.0](LICENSE).
If you run a modified version of Actynote as a network service, you must make your
modified source code available to its users (section 13).
