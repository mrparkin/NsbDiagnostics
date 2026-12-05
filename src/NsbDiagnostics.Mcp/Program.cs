using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NsbDiagnostics.Mcp;

var builder = Host.CreateApplicationBuilder(args);

// With the stdio transport, STDOUT IS THE PROTOCOL CHANNEL. Anything else written
// there corrupts the session, so every log line must go to stderr.
builder.Logging.ClearProviders();
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

var serviceControlUrl = Environment.GetEnvironmentVariable("SERVICECONTROL_URL") ?? "http://localhost:33333";

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpClient<ServiceControlClient>(http =>
{
    http.BaseAddress = new Uri(serviceControlUrl.TrimEnd('/') + "/api/");
    http.Timeout = TimeSpan.FromSeconds(15);
});

builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithToolsFromAssembly();

await builder.Build().RunAsync();
