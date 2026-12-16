using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using Actynote.Core.Export;
using Actynote.Core.Integrations;

namespace Actynote.Application.Export;

/// <summary>Sends one selected action item to a user's HTTPS endpoint as a signed JSON delivery.</summary>
public sealed class WebhookTarget(IHttpClientFactory httpFactory) : IExportTarget
{
    public const string HttpClientName = "webhook";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public IntegrationPlatform Platform => IntegrationPlatform.Webhook;
    public string? ScopeLabel => null;

    public Task<PushOptionsDto> GetOptionsAsync(TargetConnection connection, string? scope, CancellationToken ct) =>
        Task.FromResult(new PushOptionsDto([new PushOption("action_item.exported", "Action item (signed JSON)")], "action_item.exported", null));

    public async Task<PushOutcome> PushAsync(TargetConnection connection, ExportItem item, PushChoices choices, CancellationToken ct)
    {
        var endpoint = connection.Setting("url");
        var signingSecret = connection.Secret("signingSecret");
        if (!ValidEndpoint(endpoint) || signingSecret.Length < 32)
            throw new ExportAuthException("The webhook connection is incomplete or invalid. Edit it and check the endpoint URL and signing secret.");

        var deliveryId = Guid.CreateVersion7().ToString("N");
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var payload = new
        {
            id = deliveryId,
            type = "action_item.exported",
            version = 1,
            created_at = DateTimeOffset.UtcNow,
            data = new
            {
                workspace = new { code = item.WorkspaceCode, title = item.WorkspaceTitle, created_at = item.WorkspaceDate },
                action_item = new
                {
                    code = item.NoteCode,
                    title = item.Title,
                    summary = item.Summary,
                    owner = item.Owner,
                    due = item.Due,
                    category = item.CategoryName,
                    source_quote = item.SourceQuote,
                },
            },
        };
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, JsonOptions);
        var signed = new byte[timestamp.Length + 1 + body.Length];
        System.Text.Encoding.ASCII.GetBytes(timestamp, signed);
        signed[timestamp.Length] = (byte)'.';
        body.CopyTo(signed.AsSpan(timestamp.Length + 1));
        var signature = Convert.ToHexString(HMACSHA256.HashData(System.Text.Encoding.UTF8.GetBytes(signingSecret), signed)).ToLowerInvariant();

        try
        {
            var http = httpFactory.CreateClient(HttpClientName);
            http.Timeout = TimeSpan.FromSeconds(20);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new ByteArrayContent(body),
            };
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            request.Headers.TryAddWithoutValidation("X-Actynote-Event", "action_item.exported");
            request.Headers.TryAddWithoutValidation("X-Actynote-Delivery", deliveryId);
            request.Headers.TryAddWithoutValidation("Idempotency-Key", deliveryId);
            request.Headers.TryAddWithoutValidation("X-Actynote-Timestamp", timestamp);
            request.Headers.TryAddWithoutValidation("X-Actynote-Signature", $"v1={signature}");

            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                return new(item.NoteId, false, null, null, $"Webhook endpoint responded with HTTP {(int)response.StatusCode}.");
            return new(item.NoteId, true, deliveryId, null, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or SocketException or TaskCanceledException)
        {
            return new(item.NoteId, false, null, null, "Couldn't reach the webhook endpoint. Check its URL and try again.");
        }
    }

    /// <summary>DNS is checked when a connection is opened, and the socket connects to that checked address to prevent rebinding.</summary>
    public static SocketsHttpHandler CreateHandler() => new()
    {
        AllowAutoRedirect = false,
        UseProxy = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
        ConnectCallback = ConnectPublicAddressAsync,
    };

    private static bool ValidEndpoint(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.IsNullOrEmpty(uri.UserInfo)
        && string.IsNullOrEmpty(uri.Query)
        && string.IsNullOrEmpty(uri.Fragment);

    private static async ValueTask<Stream> ConnectPublicAddressAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal)
            ? [literal]
            : await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0 || addresses.Any(a => !IsPublicAddress(a)))
            throw new HttpRequestException("Webhook host resolves to a non-public network address.");

        Exception? lastError = null;
        foreach (var address in addresses)
        {
            var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(new IPEndPoint(address, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException)
            {
                socket.Dispose();
                if (ex is OperationCanceledException) throw;
                lastError = ex;
            }
        }
        throw new HttpRequestException("Couldn't connect to the webhook host.", lastError);
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            return !address.Equals(IPAddress.IPv6Any) && !address.Equals(IPAddress.IPv6Loopback) && !address.IsIPv6LinkLocal
                && !address.IsIPv6SiteLocal && !address.IsIPv6Multicast
                && (bytes[0] & 0xe0) == 0x20 // global unicast 2000::/3 only
                && (bytes[0] & 0xfe) != 0xfc // unique-local fc00::/7
                && !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0d && bytes[3] == 0xb8) // documentation range
                && !(bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x00 && bytes[3] == 0x00) // Teredo
                && !(bytes[0] == 0x20 && bytes[1] == 0x02); // 6to4 embeds an IPv4 address
        }

        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224
            && !(b[0] == 100 && b[1] is >= 64 and <= 127) // shared address space 100.64.0.0/10
            && !(b[0] == 169 && b[1] == 254) // link-local and cloud metadata
            && !(b[0] == 172 && b[1] is >= 16 and <= 31)
            && !(b[0] == 192 && b[1] == 168)
            && !(b[0] == 192 && b[1] == 0 && b[2] == 0)
            && !(b[0] == 192 && b[1] == 0 && b[2] == 2)
            && !(b[0] == 198 && b[1] is 18 or 19)
            && !(b[0] == 198 && b[1] == 51 && b[2] == 100)
            && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
    }
}
