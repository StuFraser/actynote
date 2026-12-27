# Actynote

Actynote extracts action points from source documents, displays them as notes,
and links each extracted note back to evidence in the source.

## Stack and architecture

- .NET 10; ASP.NET Core API in `web`, Blazor WebAssembly in `blazor`, and PostgreSQL via EF Core and Npgsql.
- Keep `core` dependency-light and browser-compatible: no EF Core, Npgsql or Azure SDKs.
- The Blazor client is publicly downloadable. Never put secrets, API keys or database connection strings in it; access data through the API.
- AI providers and models are configured per user. Keep AI calls behind `IActionExtractor` and use OpenAI-compatible chat completions without provider-specific extraction paths.
- Production AI endpoints must use public HTTPS addresses and cannot redirect. Development permits local endpoints.
- Source text is normalised at ingest and remains immutable. Models return segment IDs and verbatim quotes, not offsets; `core/Extraction/QuoteResolver` resolves offsets.
- Extraction returns HTTP 202 and runs in an in-process background task; the client polls `GET /api/runs/{id}`. Interrupted runs must be retried. Startup recovery assumes one API instance.
- Keep export targets as separate implementations of the common interface.

## Configuration and development

- Supply connection details through configuration or environment variables, never hardcode them. Local development values belong in the ignored `local.settings.json`; use `local.settings.sample.json` as the template.
- Important settings include `ConnectionStrings__Postgres`, `Cors__Origins__0`, `Encryption__Key`, and the optional Trello client credentials. See the README for configuration and deployment details.
- The frontend API base URL is configured in `blazor/wwwroot/appsettings.json`.
- Restore EF tools: `dotnet tool restore`.
- Apply migrations: `dotnet ef database update --project data/Actynote.Data.csproj --startup-project web/Actynote.Web.csproj`.
- Add a migration: `dotnet ef migrations add <Name> --project data/Actynote.Data.csproj --startup-project web/Actynote.Web.csproj`.
- Run the API: `cd web && dotnet run --urls http://localhost:5080`.
- Run the frontend: `cd blazor && dotnet watch`.
