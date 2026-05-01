using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.Text.Json.Serialization;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSingleton<ProcessManager>();
builder.Services.AddSingleton<MetricsService>();
builder.Services.AddSingleton<DegradationFlag>();

builder.Services.AddHealthChecks()
    .AddCheck("liveness", () => HealthCheckResult.Healthy("Alive"), tags: new[] { "live" })
    .AddCheck<ReadinessHealthCheck>("readiness", tags: new[] { "ready" });

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = check => check.Tags.Contains("live") });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });

app.MapGet("/metrics", (MetricsService metrics) => Results.Ok(metrics.GetSnapshot()));

app.MapPost("/admin/degrade", (DegradationFlag flag) =>
{
    flag.IsDegraded = true;
    return Results.Ok("System is now DEGRADED");
});

app.MapGet("/api/process/{processKey}", (string processKey, ProcessManager manager) =>
{
    if (manager.TryGet(processKey, out var process))
        return Results.Ok(new { process.State, History = process.History });
    return Results.NotFound();
});

app.MapPost("/api/process/{processKey}/event", async (
    string processKey,
    [FromBody] ProcessEventRequest request,
    ProcessManager manager,
    ILogger<Program> logger,
    MetricsService metrics) =>
{
    if (string.IsNullOrWhiteSpace(request.EventType))
        return Results.BadRequest(new { Error = "eventType обязателен" });
    if (string.IsNullOrWhiteSpace(request.IdempotencyKey))
        return Results.BadRequest(new { Error = "idempotencyKey обязателен" });

    var correlationId = request.CorrelationId ?? Guid.NewGuid().ToString();
    using (logger.BeginScope("CorrelationId: {CorrelationId}", correlationId))
    {
        logger.LogInformation("Событие {EventType} для процесса {ProcessKey} ({IdempotencyKey})",
            request.EventType, processKey, request.IdempotencyKey);

        var result = await manager.HandleEventAsync(processKey, request, correlationId, metrics);
        return result switch
        {
            EventResult.Success => Results.Ok(new { Message = "Событие обработано", CorrelationId = correlationId }),
            EventResult.IdempotentDuplicate => Results.Ok(new { Message = "Событие уже обработано (идемпотентность)", CorrelationId = correlationId }),
            EventResult.InvalidTransition => Results.BadRequest(new { Error = $"Недопустимый переход: из состояния {manager.GetState(processKey)} по событию {request.EventType}", CorrelationId = correlationId }),
            EventResult.CompensationTriggered => Results.Ok(new { Message = "Сработала компенсация предыдущего шага", CorrelationId = correlationId }),
            _ => Results.StatusCode(500)
        };
    }
});

app.Run();

public record ProcessEventRequest
{
    [JsonPropertyName("eventType")]
    public string EventType { get; init; } = string.Empty;

    [JsonPropertyName("idempotencyKey")]
    public string IdempotencyKey { get; init; } = string.Empty;

    [JsonPropertyName("correlationId")]
    public string? CorrelationId { get; init; }

    [JsonPropertyName("payload")]
    public Dictionary<string, object>? Payload { get; init; }
}

public enum ProcessState { Created, Step1_Validated, Step2_RoomReserved, Step3_Notified, Completed, Compensating, Cancelled }
public enum EventResult { Success, IdempotentDuplicate, InvalidTransition, CompensationTriggered }