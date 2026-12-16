using Microsoft.AspNetCore.Http;

namespace Actynote.Web.Controllers;

internal static class ApiHttp
{
    public static async Task<T?> ReadBody<T>(HttpRequest request, CancellationToken ct) where T : class
    {
        try { return await request.ReadFromJsonAsync<T>(ct); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }
}
