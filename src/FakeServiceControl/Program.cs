using FakeServiceControl;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

// Real ServiceControl listens on :33333 - keep that default unless told otherwise (Docker sets ASPNETCORE_URLS).
if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"))
    && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")))
{
    builder.WebHost.UseUrls("http://localhost:33333");
}

builder.Services.ConfigureHttpJsonOptions(o => Json.Configure(o.SerializerOptions));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp =>
{
    // Resolved lazily so test hosts can override configuration.
    var cfg = sp.GetRequiredService<IConfiguration>();
    var seed = cfg["FakeServiceControl:SeedFile"] ?? Path.Combine(AppContext.BaseDirectory, "Data", "seed.json");
    var retryDelay = TimeSpan.FromSeconds(cfg.GetValue("FakeServiceControl:RetryDelaySeconds", 5));
    return FailedMessageStore.Load(seed, sp.GetRequiredService<TimeProvider>(), retryDelay);
});

var app = builder.Build();

// NOT part of ServiceControl - handy for docker healthchecks.
app.MapGet("/health", () => "ok");

var api = app.MapGroup("/api");

// ---- failed messages ---------------------------------------------------------
api.MapGet("/errors", (
    HttpContext http,
    FailedMessageStore store,
    string? status,
    string? queueaddress,
    string? sort,
    string? direction,
    int? page,
    [FromQuery(Name = "per_page")] int? perPage) =>
{
    var (items, total) = store.Query(
        status, queueaddress, sort ?? "time_of_failure", direction ?? "desc",
        Math.Max(page ?? 1, 1), Math.Clamp(perPage ?? 50, 1, 100));
    http.Response.Headers["X-Total-Count"] = total.ToString();
    return Results.Ok(items.Select(m => m.ToView()));
});

api.MapGet("/errors/summary", (FailedMessageStore store) => Results.Ok(store.Summary()));

api.MapGet("/errors/queues/addresses", (FailedMessageStore store) => Results.Ok(store.QueueAddresses()));

api.MapGet("/errors/{id}", (string id, FailedMessageStore store) =>
    store.Find(id) is { } m ? Results.Ok(m.ToDetail()) : Results.NotFound());

api.MapGet("/messages/{id}/body", (string id, FailedMessageStore store) =>
    store.Find(id) is { } m ? Results.Text(m.Body, "application/json") : Results.NotFound());

api.MapPost("/errors/{id}/retry", (string id, FailedMessageStore store) =>
{
    if (store.Find(id) is null) return Results.NotFound();
    store.Retry([id]);
    return Results.Accepted();
});

api.MapPost("/errors/retry", ([FromBody] string[] ids, FailedMessageStore store) =>
{
    store.Retry(ids);
    return Results.Accepted();
});

// ---- recoverability groups -----------------------------------------------------
api.MapGet("/recoverability/classifiers", () => Results.Ok(FailedMessageStore.Classifiers));

api.MapGet("/recoverability/groups/{classifier}", (string classifier, FailedMessageStore store) =>
    Results.Ok(store.Groups(classifier)));

api.MapGet("/recoverability/groups/{groupId}/errors", (string groupId, FailedMessageStore store) =>
    store.GroupMembers(groupId) is { } members
        ? Results.Ok(members.Select(m => m.ToView()))
        : Results.NotFound());

api.MapPost("/recoverability/groups/{groupId}/errors/retry", (string groupId, FailedMessageStore store) =>
{
    if (store.GroupMembers(groupId) is not { } members) return Results.NotFound();
    store.Retry(members.Select(m => m.Id));
    return Results.Accepted();
});

app.Run();
