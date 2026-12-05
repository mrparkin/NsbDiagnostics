using System.Text.Json;
using NsbDiagnostics.Agent;
using Xunit;

namespace NsbDiagnostics.Evals;

public sealed record GoldenQuestion(
    string Id,
    string Question,
    string[] ExpectedTools,
    string[] ExpectedFacts,
    string[] ForbiddenTools,
    bool Enabled = true,
    string? Note = null);

/// <summary>
/// Runs golden questions against the real agent (Ollama + MCP server + fake ServiceControl).
/// Skipped automatically unless Ollama and the fake are both running, so `dotnet test` stays green
/// on a bare machine. Local models are nondeterministic: the assertion is a pass RATE, not 100%.
///
/// Start with deterministic checks (right tool called, forbidden tool not called, key fact present).
/// Next step for you: add an LLM-as-judge for answer quality.
/// </summary>
public class LiveEvalTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task Golden_questions_meet_pass_rate()
    {
        var options = new AgentOptions();
        Assert.SkipUnless(await Reachable($"{options.OllamaUrl}/api/tags"), $"Ollama not reachable at {options.OllamaUrl}");
        Assert.SkipUnless(await Reachable($"{options.ServiceControlUrl}/health"),
            "Fake ServiceControl not running: dotnet run --project src/FakeServiceControl");

        var questions = LoadQuestions().Where(q => q.Enabled).ToList();
        var minPassRate = double.Parse(Environment.GetEnvironmentVariable("EVAL_MIN_PASS_RATE") ?? "0.66");

        await using var agent = await AgentRunner.StartAsync(options);
        var passed = 0;
        var failures = new List<string>();

        foreach (var q in questions)
        {
            var result = await agent.AskAsync(q.Question);
            var called = result.ToolCalls.Select(c => c.Name).ToList();

            var problems = new List<string>();
            problems.AddRange(q.ExpectedTools.Except(called).Select(t => $"did not call '{t}'"));
            problems.AddRange(q.ForbiddenTools.Intersect(called).Select(t => $"called forbidden '{t}'"));
            problems.AddRange(q.ExpectedFacts
                .Where(f => !result.Answer.Contains(f, StringComparison.OrdinalIgnoreCase))
                .Select(f => $"answer is missing '{f}'"));

            output.WriteLine($"{(problems.Count == 0 ? "PASS" : "FAIL")} {q.Id}: tools=[{string.Join(", ", called)}]");
            if (problems.Count == 0) passed++;
            else failures.Add($"{q.Id}: {string.Join("; ", problems)}\n   answer: {result.Answer}");
        }

        var rate = questions.Count == 0 ? 1.0 : (double)passed / questions.Count;
        output.WriteLine($"pass rate {rate:P0} ({passed}/{questions.Count}), minimum {minPassRate:P0}");
        Assert.True(rate >= minPassRate, "Eval pass rate below minimum:\n" + string.Join("\n", failures));
    }

    private static IEnumerable<GoldenQuestion> LoadQuestions()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "golden-questions.json");
        return JsonSerializer.Deserialize<List<GoldenQuestion>>(File.ReadAllText(path), JsonOptions) ?? [];
    }

    private static async Task<bool> Reachable(string url)
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            return (await http.GetAsync(url)).IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
