using Actynote.Web.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace Actynote.Web.Controllers;

public sealed record FeedbackRequest(string? Category, string? Message, string? Website);

[ApiController]
[Route("api/feedback")]
[EnableRateLimiting("feedback")]
public sealed class FeedbackController(IGitHubDiscussionsService discussions, ILogger<FeedbackController> logger) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(16000)]
    public async Task<IActionResult> Submit(FeedbackRequest request, CancellationToken ct)
    {
        if (request.Category is not ("Ideas" or "Feedback") || string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 4000)
            return BadRequest("Choose a category and enter a message of up to 4,000 characters.");
        if (!string.IsNullOrWhiteSpace(request.Website)) return Ok(new { discussionUrl = "" });
        try
        {
            var url = await discussions.CreateDiscussionAsync(request.Category, request.Message.Trim(), ct);
            return Ok(new { discussionUrl = url });
        }
        catch (Exception ex) when (ex is GitHubDiscussionsException or HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not submit feedback to GitHub Discussions");
            return StatusCode(502, "Feedback could not be sent right now. Please try again later.");
        }
    }
}
