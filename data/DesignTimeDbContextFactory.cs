using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Actynote.Data;

/// <summary>
/// Used by `dotnet ef` for design-time database access.
/// Connection string lookup, first match wins: environment variable, then the local settings file.
/// </summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ActynoteDbContext>
{
    private const string Key = "ConnectionStrings__Postgres";

    public ActynoteDbContext CreateDbContext(string[] args)
    {
        var cs = Environment.GetEnvironmentVariable(Key)
                 ?? ReadFromLocalSettings()
                 ?? throw new InvalidOperationException(
                     $"No Postgres connection string found. Set {Key} in local.settings.json " +
                     $"(copy local.settings.sample.json) or as an environment variable.");

        var options = new DbContextOptionsBuilder<ActynoteDbContext>().UseNpgsql(cs).Options;
        return new ActynoteDbContext(options);
    }

    private static string? ReadFromLocalSettings()
    {
        var path = FindLocalSettings();
        if (path is null) return null;
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path),
            new System.Text.Json.JsonDocumentOptions { CommentHandling = System.Text.Json.JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return doc.RootElement.TryGetProperty("Values", out var values)
               && values.TryGetProperty(Key, out var value)
               && value.ValueKind == System.Text.Json.JsonValueKind.String
            ? value.GetString()
            : null;
    }

    /// <summary>Walks up from the working directory and the tool's base directory looking for local.settings.json.</summary>
    private static string? FindLocalSettings()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "local.settings.json");
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
