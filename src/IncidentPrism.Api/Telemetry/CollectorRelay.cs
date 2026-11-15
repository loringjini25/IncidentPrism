using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;
using IncidentPrism.Api.Health;

namespace IncidentPrism.Api.Telemetry;

public sealed class CollectorRelay(IHttpClientFactory clients, IOptions<CollectorSettings> settings, OperationsState operations)
{
    public bool Configured => settings.Value.Url is not null && settings.Value.Token is not null;

    public async Task<bool> SendAsync(string signal, byte[] payload, CancellationToken token)
    {
        if (Configured)
        {
            using var client = clients.CreateClient("collector");
            using var request = new HttpRequestMessage(HttpMethod.Post, "v1/" + signal);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.ASCII.GetBytes("relay:" + settings.Value.Token)));
            request.Content = new ByteArrayContent(payload);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
                if (response.IsSuccessStatusCode)
                {
                    operations.Accepted();
                    return true;
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or OperationCanceledException) { }
        }
        operations.Unavailable();
        return false;
    }
}
