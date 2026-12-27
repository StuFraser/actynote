using Actynote.Application.Export;
using Actynote.Web.Services;

namespace Actynote.Core.Tests;

public class AiEndpointSecurityTests
{
    [Theory]
    [InlineData("http://example.com/v1/models")]
    [InlineData("https://user:password@example.com/v1/models")]
    public async Task Production_policy_rejects_insecure_or_credentialed_urls(string url)
    {
        using var client = new HttpClient(new AiEndpointPolicy { InnerHandler = new NeverSendHandler() });
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));
    }

    [Theory]
    [InlineData("https://127.0.0.1/v1/models")]
    [InlineData("https://10.0.0.1/v1/models")]
    [InlineData("https://169.254.169.254/v1/models")]
    [InlineData("https://[::1]/v1/models")]
    [InlineData("https://localhost/v1/models")]
    public async Task Production_handler_rejects_private_destinations_at_connection_time(string url)
    {
        using var client = new HttpClient(new AiEndpointPolicy { InnerHandler = WebhookTarget.CreateHandler() });
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));
    }

    [Fact]
    public void Production_handler_does_not_follow_redirects_or_use_proxy()
    {
        using var handler = WebhookTarget.CreateHandler();
        Assert.False(handler.AllowAutoRedirect);
        Assert.False(handler.UseProxy);
    }

    private sealed class NeverSendHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The request should have been rejected before reaching the transport.");
    }
}
