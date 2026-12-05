using System.ComponentModel;
using ModelContextProtocol.Server;

namespace NsbDiagnostics.Mcp.Tools;

/// <summary>
/// One worked example of a well-shaped tool. The rest are yours to build - see README "Exercises".
/// </summary>
[McpServerToolType]
public sealed class FailureTools(ServiceControlClient serviceControl, TimeProvider time)
{
    // The description is the model's ONLY documentation for this tool. Say what it returns,
    // when to use it, and what to call next. Small local models lean on this heavily.
    [McpServerTool(Name = "list_failure_groups", ReadOnly = true)]
    [Description(
        "Lists groups of unresolved failed messages in ServiceControl, largest first. " +
        "Each group is one distinct failure cause (exception type + first stack frame). " +
        "Use this first when asked why messages are failing or what is going wrong. " +
        "Times are pre-computed as minutes so you do not need to do date arithmetic.")]
    public async Task<IReadOnlyList<FailureGroupSummary>> ListFailureGroups(
        [Description("Maximum number of groups to return, largest first. Default 10, maximum 25.")]
        int top = 10,
        CancellationToken cancellationToken = default)
    {
        top = Math.Clamp(top, 1, 25);
        var groups = await serviceControl.GetFailureGroupsAsync(cancellationToken: cancellationToken);
        var now = time.GetUtcNow().UtcDateTime;

        return groups
            .OrderByDescending(g => g.Count)
            .Take(top)
            .Select(g => new FailureGroupSummary(
                g.Id,
                g.Title,
                g.Count,
                MinutesBetween(g.First, now),
                MinutesBetween(g.Last, now)))
            .ToList();
    }

    private static int MinutesBetween(DateTime then, DateTime now) =>
        (int)Math.Round((now - then.ToUniversalTime()).TotalMinutes);
}

/// <summary>
/// Keep tool output small and self-explanatory: a 8B local model has a few thousand tokens
/// of useful attention. Names carry units; ISO timestamps are traded for derived minutes.
/// </summary>
public sealed record FailureGroupSummary(
    string GroupId,
    string Cause,
    int FailedMessageCount,
    int MinutesSinceFirstFailure,
    int MinutesSinceLastFailure);
