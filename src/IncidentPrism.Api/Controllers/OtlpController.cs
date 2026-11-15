using System.Net.Http.Headers;
using Google.Protobuf;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using IncidentPrism.Api.Telemetry;
using IncidentPrism.Api.Health;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Persistence;
using IncidentPrism.Infrastructure.Telemetry;

namespace IncidentPrism.Api.Controllers;

[ApiController]
[Route("otlp/v1")]
[AllowAnonymous] // Workload credentials are validated here. Browser sessions do not authorize OTLP.
[ApiExplorerSettings(IgnoreApi = true)]
public sealed class OtlpController(IServiceRegistry registry, ProducerLimits limits, CollectorRelay relay,
    TimeProvider clock, OperationsState operations) : ControllerBase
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

        if (!relay.Configured) return Unavailable();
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

        // An empty protobuf message is a valid OTLP export response.
        return await relay.SendAsync(signal, payload, token) ? File([], "application/x-protobuf") : StatusCode(503);
    }

    private IActionResult Unavailable()
    {
        operations.Unavailable();
        return StatusCode(503);
    }
}
