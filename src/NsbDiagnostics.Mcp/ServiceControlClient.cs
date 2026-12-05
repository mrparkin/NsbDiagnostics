using System.Net.Http.Json;
using System.Text.Json;

namespace NsbDiagnostics.Mcp;

/// <summary>
/// Thin typed client over the ServiceControl HTTP API. Works against both a real
/// ServiceControl instance and FakeServiceControl. Add methods here as you add tools
/// (failed messages in a group, single failed message, retry, ...).
/// </summary>
public sealed class ServiceControlClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public const string ExceptionClassifier = "Exception Type and Stack Trace";

    public async Task<IReadOnlyList<FailureGroup>> GetFailureGroupsAsync(
        string classifier = ExceptionClassifier, CancellationToken cancellationToken = default)
    {
        var path = $"recoverability/groups/{Uri.EscapeDataString(classifier)}";
        return await http.GetFromJsonAsync<List<FailureGroup>>(path, Json, cancellationToken) ?? [];
    }
}

public sealed record FailureGroup(string Id, string Title, string Type, int Count, DateTime First, DateTime Last);
