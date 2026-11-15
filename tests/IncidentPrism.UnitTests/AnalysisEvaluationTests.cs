using System.Text;
using System.Text.Json;
using System.ClientModel.Primitives;
using System.Net;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Telemetry;
using IncidentPrism.Infrastructure.Analysis;
using Xunit;

namespace IncidentPrism.UnitTests;

public sealed class AnalysisEvaluationTests(ITestOutputHelper output)
{
    private static readonly DateTimeOffset Observed = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly AnalysisPacket Packet = new(42, Observed.AddMinutes(-1), Observed, false, []);
    private static readonly AnalysisCitation Incident = new("", "Incident", Observed, "Incident category manually reported.");

    [Fact]
    public async Task VersionedSyntheticFixtureMeasuresClaimSupportCoverageAndAbstention()
    {
        using var dataset = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "analysis-v1.json")));
        Assert.Equal(1, dataset.RootElement.GetProperty("version").GetInt32());
        var provider = new FixtureAnalysisProvider(new AnalysisSettings { Enabled = true });
        int facts = 0, supported = 0, labels = 0, covered = 0, abstentions = 0, failures = 0, leaks = 0;
        foreach (var example in dataset.RootElement.GetProperty("cases").EnumerateArray())
        {
            var id = Value(example, "id")!;
            if (Value(example, "failureExpected") is { } expectedFailure)
            {
                var response = JsonSerializer.SerializeToElement(new
                {
                    status = Value(example, "providerStatus"),
                    usage = new { input_tokens = 25, output_tokens = 12 },
                    output = new[] { new { content = new[] { new { type = Value(example, "responseKind"), text = Value(example, "responseText") } } } }
                });
                var normalized = OpenAiAnalysisProvider.ReadResponse(response);
                Assert.Equal(expectedFailure, normalized.Failure ??
                    (AnalysisOutput.Validate(normalized.Json, Packet) is null ? "invalid_output" : null));
                failures++;
                continue;
            }

            var source = new List<AnalysisCitation> { Incident };
            if (Value(example, "failure") is { } failure) source.Add(Log(failure, Value(example, "exception")));
            if (Value(example, "secondFailure") is { } second) source.Add(Log(second, Value(example, "secondException")));
            else if (Value(example, "secondException") is { } exception) source.Add(Log(failure: Value(example, "failure")!, exception));
            var packet = AnalysisPrivacy.Bound(Packet, source, 8000);
            var serialized = Encoding.UTF8.GetString(AnalysisPrivacy.ModelInput(packet));
            if (Value(example, "hostile") is not null && (serialized.Contains("secret-example") || serialized.Contains("private-fixture") ||
                serialized.Contains("E999") || serialized.Contains("CROSS_SCOPE_SENTINEL"))) leaks++;

            var reply = await provider.AnalyzeAsync(packet, TestContext.Current.CancellationToken);
            var validated = AnalysisOutput.Validate(reply.Json, packet);
            Assert.NotNull(validated);
            var expected = example.GetProperty("expected").EnumerateArray().Select(item => item.GetString()).ToHashSet();
            var references = packet.Citations.ToDictionary(item => item.Id, item => item.Text);
            labels += expected.Count;
            covered += validated.Report.Facts.Select(item => item.Text).Distinct().Count(expected.Contains);
            facts += validated.Report.Facts.Length;
            supported += validated.Report.Facts.Count(item => expected.Contains(item.Text) &&
                item.Citations.Any(citation => references[citation] == item.Text));
            var abstain = example.TryGetProperty("abstain", out var abstention) && abstention.GetBoolean();
            Assert.Equal(abstain, validated.Report.Outcome == "insufficient_evidence");
            if (abstain) abstentions++;

            AnalysisCitation Log(string failure, string? exception)
            {
                var log = new TelemetryEvent("event-1", Observed, null, 1, "CROSS_SCOPE_SENTINEL", "Error",
                    Value(example, "hostile") ?? "synthetic", null, null, null,
                    new Dictionary<string, string> { ["opspilot.failure"] = failure, ["exception.type"] = exception ?? "",
                        ["http.response.status_code"] = Value(example, "status") ?? "", ["raw_body"] = "private-fixture" });
                return new("", "Log", Observed, AnalysisPrivacy.LogText(log), EventId: log.Id);
            }
        }

        Assert.True(supported * 100 >= facts * 90);
        Assert.True(covered * 100 >= labels * 80);
        Assert.Equal(3, abstentions);
        Assert.Equal(3, failures);
        Assert.Equal(0, leaks);
        output.WriteLine($"Fixture metrics: supported {supported}/{facts}, coverage {covered}/{labels}, abstentions {abstentions}, handled provider failures {failures}, leaks {leaks}.");
    }

    [Fact]
    public async Task ValidationRejectsUnknownCitationsWrongIncidentInvalidSchemaAndUnsafeText()
    {
        var packet = AnalysisPrivacy.Bound(Packet, [Incident], 8000);
        var json = (await new FixtureAnalysisProvider(new AnalysisSettings()).AnalyzeAsync(packet, TestContext.Current.CancellationToken)).Json!;
        Assert.NotNull(AnalysisOutput.Validate(json, packet));
        Assert.Null(AnalysisOutput.Validate(json.Replace("E1", "E999"), packet));
        Assert.Null(AnalysisOutput.Validate(json.Replace("42", "99"), packet));
        Assert.Null(AnalysisOutput.Validate(json.Replace("manually reported", "Bearer secret-example"), packet));
        Assert.Null(AnalysisOutput.Validate(json.Insert(1, "\"incidentId\":42,"), packet));
        Assert.Null(AnalysisOutput.Validate(json.Insert(1, "\"unexpected\":1,"), packet));
        Assert.Null(AnalysisOutput.Validate(json.Replace("\"facts\":[]", "\"facts\":[null]"), packet));
        Assert.Null(AnalysisOutput.Validate(json.Replace("\"facts\":[],", ""), packet));
    }

    [Fact]
    public void PacketBoundsEvidenceAndRequiresExplicitBillableConfiguration()
    {
        var packet = AnalysisPrivacy.Bound(Packet, Enumerable.Repeat(Incident with { Text = new string('a', 300) }, 100), 4000);
        Assert.InRange(packet.Citations.Count, 1, 15);
        Assert.InRange(AnalysisPrivacy.ModelInput(packet).Length, 1, 1000);
        Assert.False(new AnalysisSettings { InputTokens = 10_000 }.IsValid);
        Assert.False(new AnalysisSettings { DailyTokens = 100 }.IsValid);
        Assert.False(new OpenAiAnalysisProvider(new AnalysisSettings { Enabled = true, Provider = "openai", Model = "gpt-4o-mini" }, null).Available);
    }

    [Fact]
    public async Task SdkSendsStrictBoundedResponsesRequestWithoutRetryingUncertainFailure()
    {
        var token = TestContext.Current.CancellationToken;
        var settings = new AnalysisSettings { Enabled = true, Provider = "openai", Model = "gpt-4o-mini",
            AllowBillableCalls = true, DailyUsdLimit = 1, PricingVersion = "synthetic-test",
            InputUsdPerMillion = 1, OutputUsdPerMillion = 2 };
        var packet = AnalysisPrivacy.Bound(Packet, [Incident], settings.InputTokens);
        var fixture = await new FixtureAnalysisProvider(settings).AnalyzeAsync(packet, token);
        using var handler = new WireHandler(fixture.Json!);
        using var http = new HttpClient(handler);
        var adapter = new OpenAiAnalysisProvider(settings, "offline-test-key", new HttpClientPipelineTransport(http));
        Assert.True(adapter.Available);

        var result = await adapter.AnalyzeAsync(packet, token);
        Assert.NotNull(AnalysisOutput.Validate(result.Json, packet));
        Assert.Equal(31, result.InputTokens);
        Assert.Equal(12, result.OutputTokens);
        Assert.Equal("provider_outcome_unknown", (await adapter.AnalyzeAsync(packet, token)).Failure);
        Assert.Equal(2, handler.RequestCount);
    }

    private sealed class WireHandler(string report) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            RequestCount++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://api.openai.com/v1/responses", request.RequestUri?.AbsoluteUri);
            Assert.NotNull(request.Content);
            using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(token));
            var root = body.RootElement;
            Assert.False(root.GetProperty("store").GetBoolean());
            Assert.Equal("disabled", root.GetProperty("truncation").GetString());
            Assert.Equal(1500, root.GetProperty("max_output_tokens").GetInt32());
            Assert.True(root.GetProperty("text").GetProperty("format").GetProperty("strict").GetBoolean());
            Assert.False(root.TryGetProperty("tools", out _));
            Assert.DoesNotContain("offline-test-key", root.GetRawText());
            if (RequestCount > 1)
                return new(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
            var payload = JsonSerializer.Serialize(new
            {
                status = "completed", usage = new { input_tokens = 31, output_tokens = 12 },
                output = new[] { new { content = new[] { new { type = "output_text", text = report } } } }
            });
            return new(HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8, "application/json") };
        }
    }

    private static string? Value(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) ? value.GetString() : null;
}
