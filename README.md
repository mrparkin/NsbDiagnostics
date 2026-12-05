# NServiceBus failure diagnostics MCP server

A C# MCP server that lets an LLM investigate NServiceBus failures through the ServiceControl HTTP API
("why is this queue backing up?"), plus a local-model agent and an eval harness to measure it.
Runs entirely on one machine: no cloud, no Particular licence (a fake ServiceControl ships with a seeded incident).

```
Ollama model <-> NsbDiagnostics.Agent <--stdio/MCP--> NsbDiagnostics.Mcp --HTTP--> FakeServiceControl (or a real ServiceControl)
                        |
                        +--> OpenTelemetry --> Aspire dashboard (http://localhost:18888)
```

## One-time machine setup

| Need | Windows (winget) | macOS (brew) | Linux |
|---|---|---|---|
| .NET 10 SDK | `winget install Microsoft.DotNet.SDK.10` | `brew install --cask dotnet-sdk` | `sudo apt install dotnet-sdk-10.0` (Ubuntu 24.04+) |
| Docker (optional, for the dashboard) | `winget install Docker.DockerDesktop` | `brew install --cask docker` | Docker Engine |
| Ollama | `winget install Ollama.Ollama` | `brew install ollama` | `curl -fsSL https://ollama.com/install.sh \| sh` |
| IDE | Visual Studio 2026 Community | Rider or VS Code + C# Dev Kit | Rider or VS Code + C# Dev Kit |

Then pull a model that fits your hardware (run `scripts/env-check.sh` or `scripts/env-check.ps1` to see RAM and VRAM):

```
ollama pull qwen3:8b     # ~5 GB, comfortable on 8 GB VRAM
ollama pull qwen3:4b     # CPU-only or small GPUs
```

Use any model with the "tools" tag in Ollama's library; set it with `OLLAMA_MODEL=<name>`.

## Run it

```bash
dotnet build NsbDiagnostics.slnx

dotnet run --project src/FakeServiceControl                  # terminal 1  (http://localhost:33333)
dotnet run --project src/NsbDiagnostics.Agent -- doctor      # terminal 2  checks Ollama, the fake, and the MCP server
dotnet run --project src/NsbDiagnostics.Agent -- ask "What is causing the most failed messages right now?"

docker compose up -d aspire-dashboard                        # optional: traces at http://localhost:18888
dotnet test                                                  # fixture tests always run; live evals skip unless Ollama + the fake are up
```

Rebuild before running the agent: it launches the MCP server with `--no-build`.

To try the server from a real MCP client (a frontier model is a useful contrast with your local one), register it as a
stdio server with command `dotnet run --project <repo>/src/NsbDiagnostics.Mcp --no-build --no-launch-profile`.

## Layout

| Path | What |
|---|---|
| `src/FakeServiceControl` | ASP.NET Core minimal API shaped like ServiceControl, backed by `Data/seed.json` |
| `src/NsbDiagnostics.Mcp` | The MCP server (stdio). One worked tool: `list_failure_groups` |
| `src/NsbDiagnostics.Agent` | Console app: Ollama + MCP client. `doctor` and `ask` commands. `AgentRunner` is reused by the evals |
| `tests/NsbDiagnostics.Evals` | Fixture contract tests + live golden-question evals |
| `docs/SCENARIO.md` | The seeded incident and its answer key (read after your first attempt) |
| `tools/generate_seed.py` | Regenerates the seed deterministically |

## Exercises, in order

1. **Tools.** Add, one at a time, re-running the golden questions after each: `get_group_details` (affected endpoints,
   message types, one sample exception message), `list_failed_messages` (paged, hard cap on rows), `get_failed_message`
   (trimmed stack trace, body), then the mutating `retry_group` / `retry_failed_message`. Mark read-only tools
   `ReadOnly = true`; mark retries `Destructive`/non-idempotent, and make the description say when NOT to use them.
2. **Agent loop.** Replace `UseFunctionInvocation()` in `AgentRunner` with your own loop (call model, read
   `FunctionCallContent`, run the tool, append `FunctionResultContent`, repeat, with a max-iterations guard).
   Compare behaviour and tokens against the baseline in the Aspire traces.
3. **Evals.** Enable the disabled golden questions as you build the tools they need. Then add an LLM-as-judge for
   answer quality and track pass rate per model (`OLLAMA_MODEL=...`).
4. **Ship it.** Dockerise the MCP server (stateless HTTP transport), add a GitHub Actions or Azure DevOps pipeline
   that runs the fixture tests, deploy to a local `kind` cluster with Helm.

## Tool design notes for small local models

- The tool description is the model's only documentation: what it returns, when to use it, what to call next.
- Return less than you think: trim stack traces, cap rows, pre-compute derived values (minutes ago, counts) instead of timestamps.
- Few, sharp tools beat many overlapping ones. Past ~8 tools an 8B model starts picking wrongly.
- Mutating tools need the strongest wording and, in production, a confirmation step. Never let a read-only question reach a retry.
- Stdout is the stdio protocol channel: log to stderr only.

## Fidelity to the real ServiceControl (read before you claim it works against the real thing)

I could not find a published endpoint reference for the ServiceControl HTTP API (the docs say it is exposed to ServicePulse),
so the endpoint paths and JSON field names here are modelled from memory of that API, **not copied from a spec**. Before relying on
them, check against a dev/test instance you own:

```bash
curl "http://<servicecontrol-host>:33333/api/errors?per_page=1"
curl "http://<servicecontrol-host>:33333/api/recoverability/groups/Exception%20Type%20and%20Stack%20Trace"
```

Compare the keys with `Models.cs` and fix any drift. Likely suspects: the detail shape of `GET /api/errors/{id}`, group id hashing,
the `/api/messages/{id}/body` route and the retry endpoints. Set `SERVICECONTROL_URL` to point the MCP server at the real one.

**Do not commit real data.** Anything captured from a work system (message bodies, endpoint names, stack traces with internal paths)
belongs to your employer or their client. Keep the repo's data fictional, as `seed.json` is.

## Build status of this scaffold

- `FakeServiceControl`: built and smoke-tested (read endpoints, retry behaviour, 404s).
- `NsbDiagnostics.Mcp`, `NsbDiagnostics.Agent`, `NsbDiagnostics.Evals`: written but **not compiled** (the package feed was unreachable
  where they were written). Package versions are floating (`2.*`, `10.*`, ...). Expect to fix a few API-name differences on first build
  (MCP SDK 2.x, OllamaSharp 5.x, xunit v3), then run `dotnet list package` and pin.
- `Dockerfile` and `docker-compose.yml`: not run.
