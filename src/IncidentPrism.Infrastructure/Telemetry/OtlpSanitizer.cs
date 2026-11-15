using Google.Protobuf;
using OpenTelemetry.Proto.Collector.Logs.V1;
using OpenTelemetry.Proto.Collector.Trace.V1;
using OpenTelemetry.Proto.Common.V1;
using OpenTelemetry.Proto.Logs.V1;
using OpenTelemetry.Proto.Resource.V1;
using OpenTelemetry.Proto.Trace.V1;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Infrastructure.Telemetry;

public static class OtlpSanitizer
{
    // This path accepts typed, persisted rows from the worker's fenced registry binding.
    // The public OTLP gateway never copies these SQL-specific attributes from a caller.
    public static byte[] SqlLogs(IReadOnlyList<SqlLogExport> batch)
    {
        if (batch.Count is < 1 or > 100) throw new TelemetryValidationException("Invalid SQL log export batch.");
        var first = batch[0];
        var resource = new ResourceLogs { Resource = TrustedResource(first.Binding) };
        var scope = new ScopeLogs();
        foreach (var item in batch)
        {
            if (!item.Binding.Service.Enabled || item.Binding != first.Binding || item.SourceId != first.SourceId)
                throw new TelemetryValidationException("Invalid SQL log export binding.");
            var log = new LogRecord
            {
                TimeUnixNano = Nanos(item.Timestamp),
                SeverityNumber = (SeverityNumber)(item.Row.Level switch { SqlLogLevel.Error => 17, SqlLogLevel.Information => 9, _ => 0 }),
                SeverityText = item.Row.Level.ToString(),
                Body = new AnyValue { StringValue = "SQL Server application log" }
            };
            log.Attributes.Add(Text(SqlLogIdentity.SourceProperty, item.SourceId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            log.Attributes.Add(Text(SqlLogIdentity.LogIdProperty, item.Row.LogId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            log.Attributes.Add(Text(SqlLogIdentity.EventProperty, item.Row.Classification));
            scope.LogRecords.Add(log);
        }
        resource.ScopeLogs.Add(scope);
        var request = new ExportLogsServiceRequest();
        request.ResourceLogs.Add(resource);
        return request.ToByteArray();
    }

    // Construct new messages so unknown protobuf fields cannot cross the trust boundary.
    public static byte[] Sanitize(ReadOnlySpan<byte> body, bool traces, ProducerBinding binding, DateTimeOffset now)
    {
        var earliest = Nanos(now.AddDays(-1));
        var latest = Nanos(now.AddMinutes(5));
        return traces ? Traces(body, binding, earliest, latest) : Logs(body, binding, earliest, latest);
    }

    private static byte[] Logs(ReadOnlySpan<byte> body, ProducerBinding binding, ulong earliest, ulong latest)
    {
        var input = ExportLogsServiceRequest.Parser.ParseFrom(body);
        var output = new ExportLogsServiceRequest();
        var resource = new ResourceLogs { Resource = TrustedResource(binding) };
        var scope = new ScopeLogs();
        var count = 0;
        foreach (var original in input.ResourceLogs.SelectMany(resource => resource.ScopeLogs).SelectMany(scope => scope.LogRecords))
        {
            if (++count > 256) throw new TelemetryValidationException("An OTLP batch supports at most 256 records.");
            var time = original.TimeUnixNano == 0 ? original.ObservedTimeUnixNano : original.TimeUnixNano;
            if (time < earliest || time > latest) continue;
            var severity = Math.Clamp((int)original.SeverityNumber, 1, 24);
            var log = new LogRecord
            {
                TimeUnixNano = time, SeverityNumber = (SeverityNumber)severity,
                SeverityText = severity switch
                {
                    >= 21 => "Fatal", >= 17 => "Error", >= 13 => "Warning", >= 9 => "Information", >= 5 => "Debug", _ => "Verbose"
                },
                TraceId = ValidId(original.TraceId, 16), SpanId = ValidId(original.SpanId, 8),
                Flags = original.Flags & 1,
                Body = new AnyValue { StringValue = "Application log" }
            };
            CopyAllowed(original.Attributes, log.Attributes);
            CopyDetection(original.Attributes, log.Attributes);
            if (log.Attributes.Any(item => item.Key == "exception.type"))
                log.Body.StringValue = "Application exception";
            scope.LogRecords.Add(log);
        }
        if (scope.LogRecords.Count == 0) throw new TelemetryValidationException("No log records have acceptable timestamps.");
        resource.ScopeLogs.Add(scope);
        output.ResourceLogs.Add(resource);
        return output.ToByteArray();
    }

    private static byte[] Traces(ReadOnlySpan<byte> body, ProducerBinding binding, ulong earliest, ulong latest)
    {
        var input = ExportTraceServiceRequest.Parser.ParseFrom(body);
        var output = new ExportTraceServiceRequest();
        var resource = new ResourceSpans { Resource = TrustedResource(binding) };
        var scope = new ScopeSpans();
        var count = 0;
        foreach (var original in input.ResourceSpans.SelectMany(resource => resource.ScopeSpans).SelectMany(scope => scope.Spans))
        {
            if (++count > 256) throw new TelemetryValidationException("An OTLP batch supports at most 256 records.");
            if (original.StartTimeUnixNano < earliest || original.EndTimeUnixNano > latest
                || original.EndTimeUnixNano < original.StartTimeUnixNano) continue;
            var traceId = ValidId(original.TraceId, 16);
            var spanId = ValidId(original.SpanId, 8);
            if (traceId.IsEmpty || spanId.IsEmpty) continue;

            var span = new Span
            {
                TraceId = traceId, SpanId = spanId, ParentSpanId = ValidId(original.ParentSpanId, 8),
                StartTimeUnixNano = original.StartTimeUnixNano, EndTimeUnixNano = original.EndTimeUnixNano,
                Kind = Enum.IsDefined(original.Kind) ? original.Kind : Span.Types.SpanKind.Unspecified,
                Status = new Status { Code = Enum.IsDefined(original.Status?.Code ?? 0) ? original.Status?.Code ?? 0 : 0 }
            };
            CopyAllowed(original.Attributes, span.Attributes);
            var method = span.Attributes.FirstOrDefault(item => item.Key == "http.request.method")?.Value.StringValue;
            span.Name = method is null ? "Operation" : $"HTTP {method}";
            span.Attributes.Add(Text("opspilot.span.status", span.Status.Code.ToString()));
            foreach (var originalEvent in original.Events.Where(item => item.Name == "exception").Take(4))
            {
                if (originalEvent.TimeUnixNano < span.StartTimeUnixNano || originalEvent.TimeUnixNano > span.EndTimeUnixNano) continue;
                var spanEvent = new Span.Types.Event { Name = "exception", TimeUnixNano = originalEvent.TimeUnixNano };
                CopyAllowed(originalEvent.Attributes, spanEvent.Attributes);
                foreach (var property in spanEvent.Attributes.Where(item => item.Key == "exception.type"))
                {
                    if (!span.Attributes.Any(item => item.Key == "exception.type")) span.Attributes.Add(property.Clone());
                }
                span.Events.Add(spanEvent);
            }
            scope.Spans.Add(span);
        }
        if (scope.Spans.Count == 0) throw new TelemetryValidationException("No spans have acceptable identifiers and timestamps.");
        resource.ScopeSpans.Add(scope);
        output.ResourceSpans.Add(resource);
        return output.ToByteArray();
    }

    private static void CopyAllowed(IEnumerable<KeyValue> input, ICollection<KeyValue> output)
    {
        foreach (var item in input)
        {
            var value = item.Value;
            if (value is null || output.Any(existing => existing.Key == item.Key)) continue;
            switch (item.Key)
            {
                case "http.request.method" when value.StringValue is "GET" or "POST" or "PUT" or "DELETE" or "PATCH" or "HEAD" or "OPTIONS":
                    output.Add(Text(item.Key, value.StringValue));
                    break;
                case "http.response.status_code" when value.IntValue is >= 100 and <= 599:
                    output.Add(new KeyValue { Key = item.Key, Value = new AnyValue { IntValue = value.IntValue } });
                    break;
                case "exception.type" when value.StringValue is
                    "System.InvalidOperationException" or "System.TimeoutException" or "System.Threading.Tasks.TaskCanceledException"
                    or "System.Net.Http.HttpRequestException" or "Microsoft.Data.SqlClient.SqlException":
                    output.Add(Text(item.Key, value.StringValue));
                    break;
                case "exception.type":
                    output.Add(Text(item.Key, "OtherException"));
                    break;
                case "scenario" when value.StringValue is "success" or "failure" or "timeout" or "database" or "connection":
                    output.Add(Text(item.Key, value.StringValue));
                    break;
            }
        }
    }

    private static void CopyDetection(IEnumerable<KeyValue> input, ICollection<KeyValue> output)
    {
        var failure = input.FirstOrDefault(item => item.Key == "opspilot.failure")?.Value?.StringValue;
        if (failure is not ("http-500" or "sql-timeout" or "database-connection")) return;
        output.Add(Text("opspilot.failure", failure));
        // Bounded operation aliases avoid exporting route parameters or arbitrary dependency names.
        var operation = input.FirstOrDefault(item => item.Key == "opspilot.operation")?.Value?.StringValue;
        output.Add(Text("opspilot.operation", operation is "work" or "primary-db" or "report-db" ? operation : "unspecified"));
    }

    private static Resource TrustedResource(ProducerBinding binding) => new()
    {
        Attributes =
        {
            Text("service.name", binding.Service.Name),
            Text("service.namespace", binding.Service.Namespace),
            Text("deployment.environment.name", binding.EnvironmentCode),
            Text("opspilot.scope", binding.Service.ScopeId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            Text("opspilot.service", binding.Service.ServiceRegistrationId.ToString(System.Globalization.CultureInfo.InvariantCulture))
        }
    };

    private static KeyValue Text(string key, string value) => new() { Key = key, Value = new AnyValue { StringValue = value } };

    private static ByteString ValidId(ByteString value, int length) =>
        value.Length == length && value.Any(item => item != 0) ? value : ByteString.Empty;

    private static ulong Nanos(DateTimeOffset value) => (ulong)value.ToUnixTimeMilliseconds() * 1_000_000;
}
