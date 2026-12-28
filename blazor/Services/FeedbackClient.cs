using System.Net.Http.Json;

namespace Actynote.Blazor.Services;

public sealed class FeedbackClient(HttpClient http)
{
    public async Task SubmitAsync(string category, string message, string website)
    {
        using var response = await http.PostAsJsonAsync("feedback", new { category, message, website });
        response.EnsureSuccessStatusCode();
    }
}
