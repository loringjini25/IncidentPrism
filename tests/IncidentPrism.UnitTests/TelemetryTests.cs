using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Logs.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Telemetry;
using Xunit;

namespace IncidentPrism.UnitTests;

public sealed class TelemetryTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-13T12:00:00Z");
    private static readonly ProducerBinding Binding = new(new MonitoredService(7, 3, "sample", "upstream", true), "dev");

    [Fact]
    public void SanitizerReplacesUntrustedResourceAndDropsSecrets()
    {
        var payload = new ExportLogsServiceRequest
        {
            ResourceLogs = { new ResourceLogs
            {
                Resource = new Resource { Attributes = { Field("opspilot.scope", "99"), Field("service.name", "impersonated") } },
                ScopeLogs = { new ScopeLogs
                {
                    Scope = new InstrumentationScope { Name = "password=private" },
                    LogRecords = { new LogRecord
                    {
                        TimeUnixNano = (ulong)Now.ToUnixTimeMilliseconds() * 1_000_000,
                        TraceId = ByteString.CopyFrom(Enumerable.Repeat((byte)1, 16).ToArray()),
                        SeverityNumber = (SeverityNumber)17,
                        Body = new AnyValue { StringValue = "password=one; api_key=two; Bearer three; cookie=four" },
                        Attributes = { Field("authorization", "Bearer five"), Field("cookie", "session=six"),
                            Field("db.connection_string", "Password=seven"), Field("api_key", "eight"),
                            Field("exception.message", "password=nine"), Field("exception.type", "System.TimeoutException") }
                    } }
                } }
            } }
        };

        var result = ExportLogsServiceRequest.Parser.ParseFrom(OtlpSanitizer.Sanitize(payload.ToByteArray(), false, Binding, Now));
        var resource = Assert.Single(result.ResourceLogs);
        Assert.Equal("3", resource.Resource.Attributes.Single(item => item.Key == "opspilot.scope").Value.StringValue);
        Assert.Equal("upstream", resource.Resource.Attributes.Single(item => item.Key == "service.name").Value.StringValue);
        var scope = Assert.Single(resource.ScopeLogs);
        Assert.Null(scope.Scope);
        var log = Assert.Single(scope.LogRecords);
        Assert.Equal("Application exception", log.Body.StringValue);
        Assert.Equal("exception.type", Assert.Single(log.Attributes).Key);
        Assert.Equal(16, log.TraceId.Length);
    }

    [Fact]
    public void SanitizerRetainsSpanRelationshipsAndRemovesUnsafeSpanText()
    {
        var time = (ulong)Now.ToUnixTimeMilliseconds() * 1_000_000;
        var span = new Span
        {
            Name = "secret in span title",
            TraceState = "secret=trace-state",
            TraceId = ByteString.CopyFrom(Enumerable.Repeat((byte)1, 16).ToArray()),
            SpanId = ByteString.CopyFrom(Enumerable.Repeat((byte)2, 8).ToArray()),
            ParentSpanId = ByteString.CopyFrom(Enumerable.Repeat((byte)3, 8).ToArray()),
            StartTimeUnixNano = time, EndTimeUnixNano = time + 1000,
            Attributes = { Field("http.request.method", "GET"), Field("url.full", "http://example.invalid/?token=secret") },
            Events = { new Span.Types.Event { Name = "exception", TimeUnixNano = time,
                Attributes = { Field("exception.type", "System.TimeoutException"), Field("exception.stacktrace", "secret") } } }
        };
        var input = new ExportTraceServiceRequest { ResourceSpans = { new ResourceSpans { ScopeSpans = { new ScopeSpans { Spans = { span } } } } } };
        var result = ExportTraceServiceRequest.Parser.ParseFrom(OtlpSanitizer.Sanitize(input.ToByteArray(), true, Binding, Now));
        var sanitized = result.ResourceSpans.Single().ScopeSpans.Single().Spans.Single();
        Assert.Equal(span.ParentSpanId, sanitized.ParentSpanId);
        Assert.Equal(span.TraceId, sanitized.TraceId);
        Assert.Equal("HTTP GET", sanitized.Name);
        Assert.Empty(sanitized.TraceState);
        Assert.DoesNotContain(sanitized.Attributes, item => item.Key == "url.full");
        Assert.Equal("exception.type", Assert.Single(Assert.Single(sanitized.Events).Attributes).Key);
    }

    [Theory]
    [InlineData("http://localhost:4318", true)]
    [InlineData("https://collector.example.invalid", true)]
    [InlineData("http://collector.example.invalid", false)]
    [InlineData("https://user:pass@collector.example.invalid", false)]
    public void TelemetryEndpointValidation(string url, bool valid) => Assert.Equal(valid, SeqSettings.ValidEndpoint(url));

    [Fact]
    public async Task QueriesAuthorizeBeforeAccessingStorageAndEnforceBounds()
    {
        var stub = new TelemetryStub();
        var explorer = new TelemetryExplorer(stub, stub, stub, TimeProvider.System);
        var token = TestContext.Current.CancellationToken;
        var denied = await Assert.ThrowsAsync<RegistryException>(() => explorer.SearchAsync(9, TelemetrySignal.Logs, new(), null, token));
        Assert.Equal(RegistryFailure.NotFound, denied.Failure);
        await Assert.ThrowsAsync<TelemetryValidationException>(() => explorer.SearchAsync(3, TelemetrySignal.Logs, new(Limit: 101), null, token));
        await Assert.ThrowsAsync<TelemetryValidationException>(() => explorer.SearchAsync(3, TelemetrySignal.Logs,
            new(From: Now.AddDays(-2), To: Now), null, token));
        await Assert.ThrowsAsync<TelemetryValidationException>(() => explorer.SearchAsync(3, TelemetrySignal.Spans,
            new(TraceId: "bad"), null, token));
        Assert.Equal(0, stub.Queries);
        await explorer.SearchAsync(3, TelemetrySignal.Logs, new(), null, token);
        Assert.Equal(1, stub.Queries);
        await Assert.ThrowsAsync<RegistryException>(() => explorer.RegisterAsync(3, "demo", "service", token));
    }

    private static KeyValue Field(string key, string value) => new() { Key = key, Value = new AnyValue { StringValue = value } };

    private sealed class TelemetryStub : ICurrentRegistryActor, IServiceRegistry, ITelemetryStore
    {
        public int Queries { get; private set; }
        public Task<RegistryActor?> GetAsync(CancellationToken token) => Task.FromResult<RegistryActor?>(new(1, "Viewer", false));
        public Task<bool> CanReadScopeAsync(RegistryActor actor, long scopeId, CancellationToken token) => Task.FromResult(scopeId == 3);
        public Task<TelemetryPage> SearchAsync(long scopeId, TelemetrySignal signal, TelemetryQuery query, string? eventId, CancellationToken token)
        {
            Queries++;
            return Task.FromResult(new TelemetryPage([], null));
        }
        public Task<IReadOnlyList<MonitoredService>> ListAsync(long scopeId, CancellationToken token) => throw new NotSupportedException();
        public Task<ProducerRegistration> CreateAsync(long actorId, long scopeId, string serviceNamespace, string name, CancellationToken token) => throw new NotSupportedException();
        public Task SetEnabledAsync(long actorId, long scopeId, long serviceId, bool enabled, CancellationToken token) => throw new NotSupportedException();
        public Task<ProducerBinding?> ResolveProducerAsync(string credentialHash, CancellationToken token) => throw new NotSupportedException();
    }
}
