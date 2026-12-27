namespace Actynote.Web.Services;

/// <summary>Production AI requests must use HTTPS; the underlying handler checks the connected address.</summary>
public sealed class AiEndpointPolicy : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not { Scheme: "https", UserInfo.Length: 0 })
            throw new HttpRequestException("AI endpoints must use HTTPS without URL credentials.");
        return base.SendAsync(request, cancellationToken);
    }
}
