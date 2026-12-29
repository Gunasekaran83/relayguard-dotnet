using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using RelayGuard;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 65536);
builder.Services.AddOptions<RelayOptions>().BindConfiguration("Relay")
    .Validate(o => o.Valid(), "Set distinct API/signing keys (minimum 24 characters), a valid target URI, and valid retry settings.")
    .ValidateOnStart();
builder.Services.AddSingleton(sp => new QueueStore(sp.GetRequiredService<IOptions<RelayOptions>>().Value.StorePath));
builder.Services.AddHttpClient("webhook", c => c.Timeout = TimeSpan.FromSeconds(8))
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHostedService<DeliveryWorker>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
var app = builder.Build();
var config = app.Services.GetRequiredService<IOptions<RelayOptions>>().Value;

app.Use(async (ctx, next) =>
{
    if (ctx.Request.Path.StartsWithSegments("/api") &&
        !Security.Equal(ctx.Request.Headers["X-Api-Key"].ToString(), config.ApiKey))
    {
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }
    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();

app.MapGet("/health", () => Results.Ok(new { status = "ok", demoReceiver = config.DemoReceiver && Uri.TryCreate(config.Target, UriKind.Absolute, out var target) && target.IsLoopback && target.AbsolutePath == "/demo/receiver" }));
app.MapPost("/api/events", (HttpRequest req, EventSubmission submission, QueueStore store) =>
{
    var key = req.Headers["Idempotency-Key"].ToString();
    if (key.Length is < 1 or > 128 || !Regex.IsMatch(key, "^[A-Za-z0-9._:-]+$"))
        return Results.BadRequest(new { error = "Idempotency-Key must contain 1–128 letters, digits or ._:-" });
    if (string.IsNullOrWhiteSpace(submission.Type) || submission.Type.Length > 80 ||
        !Regex.IsMatch(submission.Type, "^[A-Za-z0-9._:-]+$"))
        return Results.BadRequest(new { error = "Invalid event type." });
    if (submission.Payload.ValueKind is not JsonValueKind.Object)
        return Results.BadRequest(new { error = "Payload must be a JSON object." });
    // Serialize once, so the exact bytes signed by the sender are sent to the receiver.
    var payload = JsonSerializer.Serialize(submission.Payload);
    var result = store.Enqueue(key, submission.Type, payload, DateTimeOffset.UtcNow);
    if (result.Conflict) return Results.Conflict(new { error = "Idempotency key already used for different content." });
    return result.Created
        ? Results.Accepted($"/api/events/{result.Delivery.Id:D}", DeliveryView.From(result.Delivery))
        : Results.Ok(DeliveryView.From(result.Delivery));
});
app.MapGet("/api/events/{id:guid}", (Guid id, QueueStore store) =>
    store.Get(id) is { } item ? Results.Ok(DeliveryView.From(item)) : Results.NotFound());
app.MapGet("/api/events", (int? limit, QueueStore store) =>
    Results.Ok(store.List(Math.Clamp(limit ?? 25, 1, 100)).Select(DeliveryView.From)));

if (config.DemoReceiver)
{
    // Deliberately in-memory to demonstrate receiver deduplication. Never enabled by default.
    var processed = new ConcurrentDictionary<Guid, byte>();
    app.MapPost("/demo/receiver", async (HttpRequest request) =>
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        var timestamp = request.Headers["X-Relay-Timestamp"].ToString();
        var signature = request.Headers["X-Relay-Signature"].ToString();
        var eventType = request.Headers["X-Relay-Event-Type"].ToString();
        if (!Guid.TryParse(request.Headers["X-Relay-Event-Id"], out var id) ||
            !Security.Verify(config.SigningKey, timestamp, id, eventType, body, signature, DateTimeOffset.UtcNow))
            return Results.Unauthorized();
        if (processed.ContainsKey(id)) return Results.Ok(new { duplicate = true });
        using var document = JsonDocument.Parse(body);
        if (document.RootElement.TryGetProperty("failUntilAttempt", out var threshold) &&
            threshold.TryGetInt32(out var n) && int.TryParse(request.Headers["X-Relay-Attempt"], out var attempt) && attempt <= n)
            return Results.StatusCode(503);
        processed.TryAdd(id, 0);
        return Results.Ok(new { received = id });
    });
}
app.Run();
