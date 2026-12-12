using System.Text.Json.Serialization;

namespace Arte.Api.Monitoring;

public sealed record MonitoringSummaryResponse(
    [property: JsonPropertyName("contract_version")] int ContractVersion,
    [property: JsonPropertyName("product_id")] string ProductId,
    [property: JsonPropertyName("product_name")] string ProductName,
    [property: JsonPropertyName("environment")] string Environment,
    [property: JsonPropertyName("calendar")] string Calendar,
    [property: JsonPropertyName("generated_at")] DateTimeOffset GeneratedAt,
    [property: JsonPropertyName("timezone")] string Timezone,
    [property: JsonPropertyName("health")] MonitoringHealth Health,
    [property: JsonPropertyName("metrics")] IReadOnlyList<MonitoringMetric> Metrics);

public sealed record MonitoringHealth(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("message")] string? Message);

public sealed record MonitoringMetric(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("label")] string Label,
    [property: JsonPropertyName("value")] long? Value,
    [property: JsonPropertyName("unit")] string Unit,
    [property: JsonPropertyName("period")] string Period,
    [property: JsonPropertyName("definition")] string Definition,
    [property: JsonPropertyName("updated_at")] DateTimeOffset? UpdatedAt,
    [property: JsonPropertyName("currency")] string? Currency = null,
    [property: JsonPropertyName("state")] string? State = null);
