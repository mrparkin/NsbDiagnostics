using System.Text.Json;
using System.Text.Json.Serialization;

namespace FakeServiceControl;

/// <summary>Lets tests use WebApplicationFactory&lt;AssemblyMarker&gt; without clashing with other projects' Program classes.</summary>
public sealed class AssemblyMarker;

// ---------------------------------------------------------------------------
// JSON conventions: ServiceControl speaks snake_case. Header dictionary keys
// (e.g. "NServiceBus.MessageId") must be left exactly as they are.
// ---------------------------------------------------------------------------
public static class Json
{
    public static void Configure(JsonSerializerOptions o)
    {
        o.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        o.DictionaryKeyPolicy = null;
    }

    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions();
        Configure(o);
        return o;
    }
}

// ----- shapes shared by the seed file and the API --------------------------
public sealed record ExceptionInfo(string ExceptionType, string Message, string Source, string StackTrace);

public sealed record EndpointDetails(string Name, string HostId, string Host);

// ----- seed file (internal to this fixture, NOT a ServiceControl shape) ------
public sealed record SeedFile(List<SeedMessage> Messages);

public sealed record SeedMessage(
    string Id,
    string MessageId,
    string ConversationId,
    string MessageType,
    EndpointDetails SendingEndpoint,
    EndpointDetails ReceivingEndpoint,
    string QueueAddress,
    double SentMinutesAgo,
    double FailedMinutesAgo,
    string Status,
    int Attempts,
    ExceptionInfo Exception,
    string Body,
    string FixtureRetryOutcome); // "succeeds" | "fails" - hidden from the API on purpose

// ----- API views (ServiceControl-shaped; see README "Fidelity") --------------
public sealed record FailedMessageView(
    string Id,
    string MessageType,
    DateTime TimeSent,
    bool IsSystemMessage,
    ExceptionInfo Exception,
    string MessageId,
    int NumberOfProcessingAttempts,
    string Status,
    EndpointDetails SendingEndpoint,
    EndpointDetails ReceivingEndpoint,
    string QueueAddress,
    DateTime TimeOfFailure,
    DateTime LastModified,
    bool Edited,
    string EditOf,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<ProcessingAttempt>? ProcessingAttempts = null);

public sealed record ProcessingAttempt(
    DateTime AttemptedAt,
    string MessageId,
    Dictionary<string, string> Headers,
    string BodyUrl,
    FailureDetails FailureDetails);

public sealed record FailureDetails(DateTime TimeOfFailure, ExceptionInfo Exception, string Address);

public sealed record FailureGroupView(
    string Id,
    string Title,
    string Type,
    int Count,
    DateTime First,
    DateTime Last,
    string OperationStatus,
    bool NeedUserAcknowledgement);

public sealed record ErrorsSummary(
    int Unresolved,
    int Archived,
    int Resolved,
    [property: JsonPropertyName("retryissued")] int RetryIssued);

public sealed record QueueAddressView(string Address, int FailedMessageCount);

// ----- runtime entity ----------------------------------------------------------
public sealed class FailedMessage
{
    public required string Id { get; init; }
    public required string MessageId { get; init; }
    public required string ConversationId { get; init; }
    public required string MessageType { get; init; }
    public required EndpointDetails SendingEndpoint { get; init; }
    public required EndpointDetails ReceivingEndpoint { get; init; }
    public required string QueueAddress { get; init; }
    public required DateTime TimeSent { get; init; }
    public required ExceptionInfo Exception { get; init; }
    public required string Body { get; init; }
    public required string FixtureRetryOutcome { get; init; }

    public string Status { get; set; } = "unresolved";
    public int Attempts { get; set; } = 1;
    public DateTime TimeOfFailure { get; set; }
    public DateTime LastModified { get; set; }
    public DateTimeOffset? RetryIssuedAt { get; set; }

    public FailedMessageView ToView() => new(
        Id, MessageType, TimeSent, false, Exception, MessageId, Attempts, Status,
        SendingEndpoint, ReceivingEndpoint, QueueAddress, TimeOfFailure, LastModified, false, "");

    public FailedMessageView ToDetail() => ToView() with
    {
        ProcessingAttempts =
        [
            new ProcessingAttempt(
                TimeOfFailure,
                MessageId,
                BuildHeaders(),
                $"/api/messages/{Id}/body",
                new FailureDetails(TimeOfFailure, Exception, QueueAddress))
        ]
    };

    private Dictionary<string, string> BuildHeaders() => new()
    {
        ["NServiceBus.MessageId"] = MessageId,
        ["NServiceBus.CorrelationId"] = MessageId,
        ["NServiceBus.ConversationId"] = ConversationId,
        ["NServiceBus.MessageIntent"] = "Send",
        ["NServiceBus.Version"] = "9.2.3",
        ["NServiceBus.TimeSent"] = TimeSent.ToString("yyyy-MM-dd HH:mm:ss:ffffff 'Z'"),
        ["NServiceBus.EnclosedMessageTypes"] = $"{MessageType}, {MessageType.Split('.')[0]}.Messages, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null",
        ["NServiceBus.ContentType"] = "application/json",
        ["NServiceBus.OriginatingEndpoint"] = SendingEndpoint.Name,
        ["NServiceBus.OriginatingHostId"] = SendingEndpoint.HostId,
        ["NServiceBus.ProcessingEndpoint"] = ReceivingEndpoint.Name,
        ["NServiceBus.FailedQ"] = QueueAddress,
        ["NServiceBus.Retries"] = "3",
        ["NServiceBus.ExceptionInfo.ExceptionType"] = Exception.ExceptionType,
        ["NServiceBus.ExceptionInfo.Message"] = Exception.Message,
        ["NServiceBus.ExceptionInfo.Source"] = Exception.Source,
        ["NServiceBus.ExceptionInfo.StackTrace"] = Exception.StackTrace,
    };
}
