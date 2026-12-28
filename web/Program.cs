using Actynote.Application.Ai;
using Actynote.Application.Auth;
using Actynote.Application.Export;
using Actynote.Application.Services;
using Actynote.Data;
using Actynote.Data.Security;
using Actynote.Web.Controllers;
using Actynote.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.OpenApi.Models;

var builder = WebApplication.CreateBuilder(args);

// Load the ignored local settings file for development. Environment variables and user secrets still override it.
var localSettings = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "local.settings.json"));
if (File.Exists(localSettings))
{
    using var settings = System.Text.Json.JsonDocument.Parse(File.ReadAllText(localSettings));
    if (settings.RootElement.TryGetProperty("Values", out var values))
        builder.Configuration.AddInMemoryCollection(values.EnumerateObject()
            .Where(p => p.Value.ValueKind == System.Text.Json.JsonValueKind.String)
            .Select(p => new KeyValuePair<string, string?>(p.Name.Replace("__", ":"), p.Value.GetString())));
    builder.Configuration.AddEnvironmentVariables();
}

var auth = builder.Configuration.GetSection(AuthOptions.Section).Get<AuthOptions>() ?? new AuthOptions();
if (auth.Validate(builder.Environment.IsDevelopment()) is { Count: > 0 } authProblems)
    throw new InvalidOperationException("Authentication is not configured safely: " + string.Join(" ", authProblems));
if (auth.Mode == AuthMode.Dev)
    builder.Services.AddSingleton<IRequestAuthenticator, DevAuthenticator>();
else
{
    builder.Services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(_ =>
        new ConfigurationManager<OpenIdConnectConfiguration>(auth.ResolvedAuthority + "/.well-known/openid-configuration",
            new OpenIdConnectConfigurationRetriever(), new HttpDocumentRetriever()));
    builder.Services.AddSingleton<IRequestAuthenticator, JwtAuthenticator>();
}
builder.Services.Configure<AuthOptions>(builder.Configuration.GetSection(AuthOptions.Section));
builder.Services.AddScoped<UserProvisioner>();

var connectionString = builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings__Postgres is not configured.");
builder.Services.AddDbContext<ActynoteDbContext>(o => o.UseNpgsql(connectionString));
builder.Services.AddSingleton(new SecretProtector(builder.Configuration["Encryption:Key"] ?? builder.Configuration["Encryption__Key"]));
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("GitHub", c =>
{
    c.BaseAddress = new Uri("https://api.github.com/");
    c.DefaultRequestHeaders.UserAgent.ParseAdd("Actynote-Feedback");
}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<IGitHubDiscussionsService, GitHubDiscussionsService>();
builder.Services.AddRateLimiter(options => options.AddFixedWindowLimiter("feedback", limiter =>
{
    limiter.PermitLimit = 10;
    limiter.Window = TimeSpan.FromMinutes(1);
    limiter.QueueLimit = 0;
}));
if (builder.Environment.IsDevelopment())
    builder.Services.AddHttpClient("ai").ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
else
{
    builder.Services.AddTransient<AiEndpointPolicy>();
    builder.Services.AddHttpClient("ai")
        .AddHttpMessageHandler<AiEndpointPolicy>()
        .ConfigurePrimaryHttpMessageHandler(() => WebhookTarget.CreateHandler());
}
builder.Services.AddHttpClient(AzureDevOpsTarget.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient(WebhookTarget.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => WebhookTarget.CreateHandler());
builder.Services.AddSingleton<IExportTarget, AzureDevOpsTarget>();
builder.Services.Configure<TrelloOptions>(builder.Configuration.GetSection(TrelloOptions.Section));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<TrelloOAuthClient>();
builder.Services.AddSingleton<IExportTarget, TrelloTarget>();
builder.Services.AddSingleton<IExportTarget, GitHubTarget>();
builder.Services.AddSingleton<IExportTarget, JiraTarget>();
builder.Services.Configure<PlannerOptions>(builder.Configuration.GetSection(PlannerOptions.Section));
builder.Services.AddSingleton<PlannerOAuthClient>();
builder.Services.AddSingleton<IExportTarget, PlannerTarget>();
builder.Services.AddSingleton<IExportTarget, WebhookTarget>();
builder.Services.AddScoped<AiConfigResolver>();
builder.Services.AddSingleton<ActionExtractorFactory>();
builder.Services.AddScoped<WorkspaceService>();
builder.Services.AddSingleton<SourceFileExtractor>();
builder.Services.AddScoped<ExtractionRunner>();
builder.Services.AddSingleton<ExtractionTaskManager>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ExtractionTaskManager>());
builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "Actynote API", Version = "v1" });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        Description = "Enter an Entra access token for the Actynote API."
    });
    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }] = Array.Empty<string>()
    });
});

var origins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>()
    ?? (builder.Environment.IsDevelopment() ? ["http://localhost:5189"] : []);
builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();
app.Use(async (context, next) =>
{
    if (context.Request.Path == "/" && (HttpMethods.IsGet(context.Request.Method) || HttpMethods.IsHead(context.Request.Method)))
    {
        context.Response.Redirect($"{context.Request.PathBase}/swagger");
        return;
    }
    await next();
});
app.UseSwagger();
app.UseSwaggerUI();
app.UseCors();
app.UseRateLimiter();
app.UseMiddleware<ApiAuthenticationMiddleware>();
app.MapControllers();
app.Run();

public sealed class ApiAuthenticationMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IRequestAuthenticator authenticator, UserProvisioner users, ActynoteDbContext db)
    {
        if (context.Request.Path.Equals("/api/feedback", StringComparison.OrdinalIgnoreCase) && HttpMethods.IsPost(context.Request.Method))
        {
            await next(context);
            return;
        }
        var result = await authenticator.AuthenticateAsync(context.Request.Headers.Authorization.ToString(), context.RequestAborted);
        if (!result.Succeeded)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.Headers.WWWAuthenticate = "Bearer";
            return;
        }
        db.CurrentUserId = await users.EnsureUserAsync(result.User!, context.RequestAborted);
        await next(context);
    }
}

