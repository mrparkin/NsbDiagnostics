using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FakeServiceControl;

/// <summary>
/// In-memory stand-in for ServiceControl's failed-message store.
/// Retry behaviour is deliberately realistic: a retried message goes to "retryissued",
/// then after <c>retryDelay</c> it either resolves (transient cause) or fails again
/// (poison message) according to the seed's fixture_retry_outcome.
/// </summary>
public sealed class FailedMessageStore
{
    public const string ExceptionClassifier = "Exception Type and Stack Trace";
    public const string MessageTypeClassifier = "Message Type";
    public static readonly string[] Classifiers = [ExceptionClassifier, MessageTypeClassifier];

    private readonly object _gate = new();
    private readonly List<FailedMessage> _messages;
    private readonly TimeProvider _time;
    private readonly TimeSpan _retryDelay;

    public FailedMessageStore(IEnumerable<FailedMessage> messages, TimeProvider time, TimeSpan retryDelay)
    {
        _messages = messages.ToList();
        _time = time;
        _retryDelay = retryDelay;
    }

    public static FailedMessageStore Load(string seedPath, TimeProvider time, TimeSpan retryDelay)
    {
        var seed = JsonSerializer.Deserialize<SeedFile>(File.ReadAllText(seedPath), Json.Options)
                   ?? throw new InvalidOperationException($"Seed file {seedPath} is empty.");
        var now = time.GetUtcNow().UtcDateTime;

        var messages = seed.Messages.Select(s => new FailedMessage
        {
            Id = s.Id,
            MessageId = s.MessageId,
            ConversationId = s.ConversationId,
            MessageType = s.MessageType,
            SendingEndpoint = s.SendingEndpoint,
            ReceivingEndpoint = s.ReceivingEndpoint,
            QueueAddress = s.QueueAddress,
            TimeSent = now.AddMinutes(-s.SentMinutesAgo),
            Exception = s.Exception,
            Body = s.Body,
            FixtureRetryOutcome = s.FixtureRetryOutcome,
            Status = s.Status,
            Attempts = s.Attempts,
            TimeOfFailure = now.AddMinutes(-s.FailedMinutesAgo),
            LastModified = now.AddMinutes(-s.FailedMinutesAgo),
        });
        return new FailedMessageStore(messages, time, retryDelay);
    }

    // ----- queries ---------------------------------------------------------------

    public (IReadOnlyList<FailedMessage> Items, int Total) Query(
        string? status, string? queueAddress, string sort, string direction, int page, int perPage)
    {
        lock (_gate)
        {
            Settle();
            IEnumerable<FailedMessage> q = _messages;
            if (!string.IsNullOrEmpty(status)) q = q.Where(m => m.Status.Equals(status, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(queueAddress)) q = q.Where(m => m.QueueAddress.Equals(queueAddress, StringComparison.OrdinalIgnoreCase));

            var desc = !direction.Equals("asc", StringComparison.OrdinalIgnoreCase);
            Func<FailedMessage, IComparable> key = sort.ToLowerInvariant() switch
            {
                "time_sent" => m => m.TimeSent,
                "message_type" => m => m.MessageType,
                _ => m => m.TimeOfFailure,
            };
            q = desc ? q.OrderByDescending(key) : q.OrderBy(key);

            var all = q.ToList();
            return (all.Skip((page - 1) * perPage).Take(perPage).ToList(), all.Count);
        }
    }

    public FailedMessage? Find(string id)
    {
        lock (_gate)
        {
            Settle();
            return _messages.FirstOrDefault(m => m.Id == id);
        }
    }

    public ErrorsSummary Summary()
    {
        lock (_gate)
        {
            Settle();
            int Count(string s) => _messages.Count(m => m.Status == s);
            return new ErrorsSummary(Count("unresolved"), Count("archived"), Count("resolved"), Count("retryissued"));
        }
    }

    public IReadOnlyList<QueueAddressView> QueueAddresses()
    {
        lock (_gate)
        {
            Settle();
            return _messages.Where(m => m.Status == "unresolved")
                .GroupBy(m => m.QueueAddress)
                .Select(g => new QueueAddressView(g.Key, g.Count()))
                .OrderByDescending(v => v.FailedMessageCount)
                .ToList();
        }
    }

    // ----- failure groups --------------------------------------------------------

    public IReadOnlyList<FailureGroupView> Groups(string classifier)
    {
        lock (_gate)
        {
            Settle();
            return _messages.Where(m => m.Status == "unresolved")
                .GroupBy(m => Title(classifier, m))
                .Select(g => new FailureGroupView(
                    GroupId(classifier, g.Key), g.Key, classifier, g.Count(),
                    g.Min(m => m.TimeOfFailure), g.Max(m => m.TimeOfFailure), "None", false))
                .OrderByDescending(v => v.Count)
                .ToList();
        }
    }

    /// <summary>Unresolved members of a group, or null if no such group exists.</summary>
    public IReadOnlyList<FailedMessage>? GroupMembers(string groupId)
    {
        lock (_gate)
        {
            Settle();
            foreach (var classifier in Classifiers)
            {
                var members = _messages
                    .Where(m => m.Status == "unresolved" && GroupId(classifier, Title(classifier, m)) == groupId)
                    .OrderByDescending(m => m.TimeOfFailure)
                    .ToList();
                if (members.Count > 0) return members;
            }
            return null;
        }
    }

    private static string Title(string classifier, FailedMessage m) =>
        classifier.Equals(MessageTypeClassifier, StringComparison.OrdinalIgnoreCase)
            ? m.MessageType
            : $"{m.Exception.ExceptionType}: {FirstFrame(m.Exception.StackTrace)}";

    private static string FirstFrame(string stack) =>
        stack.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";

    public static string GroupId(string classifier, string title) =>
        Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes($"{classifier}|{title}")));

    // ----- commands --------------------------------------------------------------

    /// <summary>Marks unresolved messages as retry-issued. Returns how many were queued.</summary>
    public int Retry(IEnumerable<string> ids)
    {
        lock (_gate)
        {
            Settle();
            var set = ids.ToHashSet();
            var now = _time.GetUtcNow();
            var queued = 0;
            foreach (var m in _messages.Where(m => set.Contains(m.Id) && m.Status == "unresolved"))
            {
                m.Status = "retryissued";
                m.RetryIssuedAt = now;
                m.LastModified = now.UtcDateTime;
                queued++;
            }
            return queued;
        }
    }

    // Lazily applies the outcome of retries whose delay has elapsed.
    private void Settle()
    {
        var now = _time.GetUtcNow();
        foreach (var m in _messages.Where(m => m.Status == "retryissued" && m.RetryIssuedAt is { } at && at + _retryDelay <= now))
        {
            if (m.FixtureRetryOutcome == "succeeds")
            {
                m.Status = "resolved";
            }
            else
            {
                m.Status = "unresolved";
                m.Attempts++;
                m.TimeOfFailure = now.UtcDateTime;
            }
            m.LastModified = now.UtcDateTime;
            m.RetryIssuedAt = null;
        }
    }
}
