using System.Text.Json;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;
using OllamaSharp;

namespace NsbDiagnostics.Agent;

public sealed record AgentOptions
{
    public string OllamaUrl { get; init; } = Env("OLLAMA_URL", "http://localhost:11434");

    // Pick a model that fits your VRAM and carries the "tools" tag in Ollama's library.
    public string Model { get; init; } = Env("OLLAMA_MODEL", "qwen3:4b");

    public string ServiceControlUrl { get; init; } = Env("SERVICECONTROL_URL", "http://localhost:33333");

    public string McpProjectPath { get; init; } = FindMcpProject();

    private static string Env(string name, string fallback) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v ? v : fallback;

    private static string FindMcpProject()
    {
        const string relative = "src/NsbDiagnostics.Mcp/NsbDiagnostics.Mcp.csproj";
        if (Environment.GetEnvironmentVariable("NSB_MCP_PROJECT") is { Length: > 0 } overridePath) return overridePath;

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, relative);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException($"Could not find {relative}. Set NSB_MCP_PROJECT to its full path.");
    }
}

public sealed record ToolCallRecord(string Name, string Arguments);

public sealed record AgentResult(string Answer, IReadOnlyList<ToolCallRecord> ToolCalls);

/// <summary>
/// Connects an Ollama model to the MCP server and answers one question.
///
/// BASELINE: tool calling is handled by FunctionInvokingChatClient (UseFunctionInvocation).
/// EXERCISE: replace that with your own loop - call the model, inspect FunctionCallContent,
/// invoke the matching tool, append a FunctionResultContent message, repeat until the model
/// answers or you hit a max-iterations guard. Keep this baseline to compare behaviour.
/// </summary>
public sealed class AgentRunner : IAsyncDisposable
{
    public const string TelemetrySource = "nsb-agent";

    public const string SystemPrompt =
        "You are an on-call assistant for an NServiceBus system. " +
        "Investigate using the provided tools; do not guess. " +
        "Quote counts and times from tool output. Be concise. " +
        "Never retry or change anything unless the user explicitly asks you to.";

    private readonly IChatClient _chat;
    private readonly McpClient _mcp;
    private readonly IList<McpClientTool> _tools;

    private AgentRunner(IChatClient chat, McpClient mcp, IList<McpClientTool> tools)
    {
        _chat = chat;
        _mcp = mcp;
        _tools = tools;
    }

    public IReadOnlyList<string> ToolNames => _tools.Select(t => t.Name).ToList();

    public static async Task<AgentRunner> StartAsync(AgentOptions options, CancellationToken cancellationToken = default)
    {
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "nsb-diagnostics",
            Command = "dotnet",
            Arguments = ["run", "--project", options.McpProjectPath, "--no-build", "--no-launch-profile"],
            EnvironmentVariables = new Dictionary<string, string?> { ["SERVICECONTROL_URL"] = options.ServiceControlUrl },
        });

        var mcp = await McpClient.CreateAsync(transport, cancellationToken: cancellationToken);
        var tools = await mcp.ListToolsAsync(cancellationToken: cancellationToken);

        IChatClient chat = new ChatClientBuilder(new OllamaApiClient(new Uri(options.OllamaUrl), options.Model))
            .UseFunctionInvocation()
            .UseOpenTelemetry(sourceName: TelemetrySource, configure: c => c.EnableSensitiveData = true)
            .Build();

        return new AgentRunner(chat, mcp, tools);
    }

    public async Task<AgentResult> AskAsync(string question, CancellationToken cancellationToken = default)
    {
        List<ChatMessage> messages =
        [
            new(ChatRole.System, SystemPrompt),
            new(ChatRole.User, question),
        ];
        var chatOptions = new ChatOptions { Tools = [.. _tools], Temperature = 0 };

        var response = await _chat.GetResponseAsync(messages, chatOptions, cancellationToken);

        // The response carries the intermediate tool-call messages too, which is what evals assert on.
        var calls = response.Messages
            .SelectMany(m => m.Contents)
            .OfType<FunctionCallContent>()
            .Select(c => new ToolCallRecord(c.Name, JsonSerializer.Serialize(c.Arguments)))
            .ToList();

        return new AgentResult(response.Text, calls);
    }

    public async ValueTask DisposeAsync()
    {
        _chat.Dispose();
        await _mcp.DisposeAsync();
    }
}
