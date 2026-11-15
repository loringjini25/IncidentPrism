using System.ClientModel;
using System.ClientModel.Primitives;
using System.Text.Json;
using OpenAI.Responses;
using IncidentPrism.Application.Analysis;

namespace IncidentPrism.Infrastructure.Analysis;

// SDK 2.15.0 marks its Responses surface experimental. Keep it confined to this adapter.
#pragma warning disable OPENAI001
public sealed partial class OpenAiAnalysisProvider : IAnalysisProvider, IInvestigationProvider
{
    private readonly AnalysisSettings settings;
    private readonly ResponsesClient? client;
    private static readonly JsonElement Schema = JsonSerializer.Deserialize<JsonElement>(AnalysisOutput.Schema());

    public OpenAiAnalysisProvider(AnalysisSettings settings, string? apiKey) : this(settings, apiKey, null) { }

    internal OpenAiAnalysisProvider(AnalysisSettings settings, string? apiKey, PipelineTransport? transport)
    {
        this.settings = settings;
        if (settings.Enabled && settings.IsValid && settings.AllowBillableCalls && settings.HasApprovedBudget &&
            settings.Model is { Length: > 0 and <= 100 } model &&
            model.All(item => char.IsAsciiLetterOrDigit(item) || item is '-' or '_' or '.') &&
            !string.IsNullOrWhiteSpace(apiKey))
        {
            var options = new ResponsesClientOptions
            {
                RetryPolicy = new ClientRetryPolicy(0),
                ClientLoggingOptions = new() { EnableLogging = false },
                EnableDistributedTracing = false,
                NetworkTimeout = TimeSpan.FromSeconds(settings.TimeoutSeconds)
            };
            if (transport is not null) options.Transport = transport;
            client = new ResponsesClient(new ApiKeyCredential(apiKey), options);
        }
    }

    public bool Available => client is not null;

    public async Task<ProviderReply> AnalyzeAsync(AnalysisPacket packet, CancellationToken token)
    {
        if (client is null) return new(null, "provider_unavailable");
        if (packet.Citations.Any(item => item.Kind == "Knowledge" || item.Knowledge is not null))
            return new(null, "knowledge_egress_denied");
        var input = AnalysisPrivacy.ModelInput(packet);
        if (input.Length > settings.InputTokens - 3000) return new(null, "token_limit");

        // The SDK's protocol method uses the official Responses contract and lets us test the exact wire shape.
        using var body = BinaryContent.Create(BinaryData.FromObjectAsJson(new
        {
            model = settings.Model,
            instructions = AnalysisOutput.Instructions,
            input = System.Text.Encoding.UTF8.GetString(input),
            store = false,
            truncation = "disabled",
            max_output_tokens = settings.OutputTokens,
            text = new { format = new { type = "json_schema", name = "incident_report_v1", schema = Schema, strict = true } }
        }));
        try
        {
            var response = await client.CreateResponseAsync(body, new RequestOptions { CancellationToken = token });
            using var document = JsonDocument.Parse(response.GetRawResponse().Content);
            return ReadResponse(document.RootElement);
        }
        catch (ClientResultException error)
        {
            return new(null, error.Status switch
            {
                401 or 403 => "provider_configuration",
                429 => "provider_rate_limited",
                >= 500 or 408 or 0 => "provider_outcome_unknown",
                _ => "provider_rejected"
            });
        }
        catch (HttpRequestException) { return new(null, "provider_outcome_unknown"); }
        catch (JsonException) { return new(null, "invalid_provider_response"); }
    }

    public static ProviderReply ReadResponse(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) return new(null, "invalid_provider_response");
        int? input = null, output = null;
        if (root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
        {
            input = Number(usage, "input_tokens");
            output = Number(usage, "output_tokens");
        }
        if (!root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String || status.GetString() != "completed")
            return new(null, "provider_incomplete", input, output);
        if (!root.TryGetProperty("output", out var items) || items.ValueKind != JsonValueKind.Array)
            return new(null, "invalid_provider_response", input, output);

        string? json = null;
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("content", out var parts) ||
                parts.ValueKind != JsonValueKind.Array) continue;
            foreach (var part in parts.EnumerateArray())
            {
                if (part.ValueKind != JsonValueKind.Object || !part.TryGetProperty("type", out var kind) ||
                    kind.ValueKind != JsonValueKind.String) continue;
                if (kind.GetString() == "refusal") return new(null, "provider_refused", input, output);
                if (kind.GetString() != "output_text") continue;
                if (json is not null || !part.TryGetProperty("text", out var value) || value.ValueKind != JsonValueKind.String)
                    return new(null, "invalid_provider_response", input, output);
                json = value.GetString();
            }
        }
        if (input is null || output is null) return new(null, "invalid_provider_response", input, output);
        return new(json, json is null ? "invalid_provider_response" : null, input, output);
    }

    private static int? Number(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var item) && item.ValueKind == JsonValueKind.Number &&
        item.TryGetInt32(out var value) && value >= 0 ? value : null;
}
#pragma warning restore OPENAI001
