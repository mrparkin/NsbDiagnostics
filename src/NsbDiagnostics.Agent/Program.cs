using System.Net.Http.Json;
using System.Text.Json;
using NsbDiagnostics.Agent;
using OllamaSharp;
using OpenTelemetry;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

// dotnet run --project src/NsbDiagnostics.Agent -- doctor
// dotnet run --project src/NsbDiagnostics.Agent -- ask "What is causing the most failed messages?"
var command = args.FirstOrDefault() ?? "doctor";
var options = new AgentOptions();

return command switch
{
    "doctor" => await Doctor(options),
    "ask" => await Ask(options, string.Join(' ', args.Skip(1))),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("Usage: doctor | ask \"<question>\"");
    return 2;
}

// Checks every moving part the project depends on and says what to fix.
static async Task<int> Doctor(AgentOptions o)
{
    var failures = 0;
    void Report(bool ok, string label, string detail)
    {
        Console.WriteLine($"{(ok ? "[ ok ]" : "[FAIL]")} {label}: {detail}");
        if (!ok) failures++;
    }

    try
    {
        var ollama = new OllamaApiClient(new Uri(o.OllamaUrl), o.Model);
        if (!await ollama.IsRunningAsync()) throw new InvalidOperationException("no response");
        var local = (await ollama.ListLocalModelsAsync()).Select(m => m.Name).ToList();
        var hasModel = local.Any(n => n.Equals(o.Model, StringComparison.OrdinalIgnoreCase)
                                      || n.StartsWith(o.Model + ":", StringComparison.OrdinalIgnoreCase));
        Report(hasModel, "Ollama", hasModel
            ? $"{o.OllamaUrl}, model '{o.Model}' is pulled"
            : $"running, but '{o.Model}' is not pulled. Run: ollama pull {o.Model}   (pulled: {string.Join(", ", local)})");
    }
    catch (Exception e)
    {
        Report(false, "Ollama", $"{o.OllamaUrl} unreachable ({e.Message}). Install Ollama and make sure it is running.");
    }

    try
    {
        using var http = new HttpClient { BaseAddress = new Uri(o.ServiceControlUrl), Timeout = TimeSpan.FromSeconds(5) };
        var summary = await http.GetFromJsonAsync<JsonElement>("api/errors/summary");
        Report(true, "ServiceControl", $"{o.ServiceControlUrl} {summary}");
    }
    catch (Exception e)
    {
        Report(false, "ServiceControl", $"{o.ServiceControlUrl} unreachable ({e.Message}). Start it: dotnet run --project src/FakeServiceControl");
    }

    try
    {
        await using var runner = await AgentRunner.StartAsync(o);
        Report(true, "MCP server", $"tools: {string.Join(", ", runner.ToolNames)}");
    }
    catch (Exception e)
    {
        Report(false, "MCP server", $"{e.Message}. Did you run `dotnet build` first? (the agent starts the server with --no-build)");
    }

    return failures == 0 ? 0 : 1;
}

static async Task<int> Ask(AgentOptions o, string question)
{
    if (string.IsNullOrWhiteSpace(question)) return Usage();

    // Traces go to the Aspire dashboard (http://localhost:4317, see docker-compose.yml). Harmless if it is not running.
    using var tracing = Sdk.CreateTracerProviderBuilder()
        .ConfigureResource(r => r.AddService("nsb-agent"))
        .AddSource(AgentRunner.TelemetrySource)
        .AddOtlpExporter()
        .Build();

    await using var runner = await AgentRunner.StartAsync(o);
    var result = await runner.AskAsync(question);

    Console.WriteLine($"tools called: {(result.ToolCalls.Count == 0 ? "(none)" : string.Join(" -> ", result.ToolCalls.Select(c => c.Name)))}");
    Console.WriteLine();
    Console.WriteLine(result.Answer);
    return 0;
}
