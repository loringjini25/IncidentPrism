using System.Net.Http.Headers;
using Google.Protobuf;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using OpsPilot.Api.Telemetry;
using OpsPilot.Api.Health;
using OpsPilot.Application.Telemetry;
using OpsPilot.Infrastructure.Persistence;
using OpsPilot.Infrastructure.Telemetry;

namespace OpsPilot.Api.Controllers;

[ApiController]
[Route("otlp/v1")]
[AllowAnonymous] // Workload credentials are validated here. Browser sessions do not authorize OTLP.
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class OtlpController(IServiceRegistry registry, ProducerLimits limits, IHttpClientFactory clients,
    IOptions<CollectorSettings> settings, TimeProvider clock, OperationsState operations) : ControllerBase
{
    private const int MaxBytes = 256 * 1024;

    [HttpPost("logs")]
    [RequestSizeLimit(MaxBytes)]
    public Task<IActionResult> Logs(CancellationToken token) => ForwardAsync("logs", token);

    [HttpPost("traces")]
    [RequestSizeLimit(MaxBytes)]
    public Task<IActionResult> Traces(CancellationToken token) => ForwardAsync("traces", token);

    private async Task<IActionResult> ForwardAsync(string signal, CancellationToken token)
    {
        using var ingressLease = limits.Ingress.AttemptAcquire();
        if (!ingressLease.IsAcquired) return StatusCode(429);
        using var concurrencyLease = limits.ConcurrentRequests.AttemptAcquire();
        if (!concurrencyLease.IsAcquired) return StatusCode(429);
        if (!AuthenticationHeaderValue.TryParse(Request.Headers.Authorization, out var auth)
            || !auth.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || auth.Parameter is not { Length: 64 } secret || !secret.All(Uri.IsHexDigit))
            return Unauthorized();
        if (!string.Equals(Request.ContentType, "application/x-protobuf", StringComparison.OrdinalIgnoreCase)
            || Request.Headers.ContentEncoding.Count != 0)
            return StatusCode(415);
        if (Request.ContentLength > MaxBytes) return StatusCode(413);

        var relay = settings.Value;
        if (relay.Url is null || relay.Token is null) return Unavailable();
        ProducerBinding? binding;
        try
        {
            binding = await registry.ResolveProducerAsync(ProducerCredential.Hash(secret), token);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is Microsoft.Data.SqlClient.SqlException or InvalidOperationException)
        {
            return Unavailable();
        }
        if (binding is null) return Unauthorized();
        using var serviceLease = limits.PerService.AttemptAcquire(binding.Service.ServiceRegistrationId);
        if (!serviceLease.IsAcquired) return StatusCode(429);

        using var body = new MemoryStream();
        var buffer = new byte[8192];
        try
        {
            int read;
            while ((read = await Request.Body.ReadAsync(buffer, token)) != 0)
            {
                if (body.Length + read > MaxBytes) return StatusCode(413);
                body.Write(buffer, 0, read);
            }
        }
        catch (BadHttpRequestException error) when (error.StatusCode == 413)
        {
            return StatusCode(413);
        }
        byte[] payload;
        try
        {
            payload = OtlpSanitizer.Sanitize(body.GetBuffer().AsSpan(0, (int)body.Length),
                signal == "traces", binding, clock.GetUtcNow());
        }
        catch (InvalidProtocolBufferException)
        {
            return BadRequest();
        }

        using var client = clients.CreateClient("collector");
        using var request = new HttpRequestMessage(HttpMethod.Post, "v1/" + signal);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes("relay:" + relay.Token)));
        request.Content = new ByteArrayContent(payload);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode) return Unavailable();
            operations.Accepted();
            // An empty protobuf message is a valid OTLP export response.
            return File([], "application/x-protobuf");
        }
        catch (Exception error) when (!token.IsCancellationRequested && error is HttpRequestException or OperationCanceledException)
        {
            return Unavailable();
        }
    }

    private IActionResult Unavailable()
    {
        operations.Unavailable();
        return StatusCode(503);
    }
}
