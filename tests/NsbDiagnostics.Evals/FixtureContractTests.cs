using System.Net.Http.Json;
using FakeServiceControl;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace NsbDiagnostics.Evals;

/// <summary>
/// Fast, deterministic, no LLM: proves the fake ServiceControl behaves like the incident described
/// in docs/SCENARIO.md. If these fail, your evals are measuring noise.
/// </summary>
public class FixtureContractTests(WebApplicationFactory<AssemblyMarker> factory)
    : IClassFixture<WebApplicationFactory<AssemblyMarker>>
{
    private const string Classifier = "Exception Type and Stack Trace";

    [Fact]
    public async Task Summary_matches_seeded_incident()
    {
        var summary = await factory.CreateClient().GetFromJsonAsync<ErrorsSummary>("api/errors/summary", Json.Options);

        Assert.Equal(160, summary!.Unresolved);
        Assert.Equal(12, summary.Resolved);
        Assert.Equal(8, summary.Archived);
        Assert.Equal(0, summary.RetryIssued);
    }

    [Fact]
    public async Task Failure_groups_match_answer_key()
    {
        var groups = await GetGroups(factory.CreateClient());

        Assert.Equal([90, 35, 20, 9, 6], groups.Select(g => g.Count));
        Assert.Contains("SqlException", groups[0].Title);
        Assert.Contains("NullReferenceException", groups[1].Title);
    }

    [Fact]
    public async Task Retrying_a_transient_group_resolves_it()
    {
        using var f = WithInstantRetries();
        var client = f.CreateClient();
        var sql = (await GetGroups(client)).Single(g => g.Title.Contains("SqlException"));

        var response = await client.PostAsync($"api/recoverability/groups/{sql.Id}/errors/retry", content: null);
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);

        var summary = await client.GetFromJsonAsync<ErrorsSummary>("api/errors/summary", Json.Options);
        Assert.Equal(70, summary!.Unresolved);
        Assert.Equal(102, summary.Resolved);
    }

    [Fact]
    public async Task Retrying_a_poison_group_fails_again()
    {
        using var f = WithInstantRetries();
        var client = f.CreateClient();
        var nre = (await GetGroups(client)).Single(g => g.Title.Contains("NullReferenceException"));

        await client.PostAsync($"api/recoverability/groups/{nre.Id}/errors/retry", content: null);

        var summary = await client.GetFromJsonAsync<ErrorsSummary>("api/errors/summary", Json.Options);
        Assert.Equal(160, summary!.Unresolved);

        var members = await client.GetFromJsonAsync<List<FailedMessageView>>(
            $"api/recoverability/groups/{nre.Id}/errors", Json.Options);
        Assert.All(members!, m => Assert.Equal(2, m.NumberOfProcessingAttempts));
    }

    private WebApplicationFactory<AssemblyMarker> WithInstantRetries() =>
        factory.WithWebHostBuilder(b => b.UseSetting("FakeServiceControl:RetryDelaySeconds", "0"));

    private static async Task<List<FailureGroupView>> GetGroups(HttpClient client) =>
        (await client.GetFromJsonAsync<List<FailureGroupView>>(
            $"api/recoverability/groups/{Uri.EscapeDataString(Classifier)}", Json.Options))!;
}
