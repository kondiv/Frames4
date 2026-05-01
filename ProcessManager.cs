using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;

public class ProcessManager
{
    private readonly ConcurrentDictionary<string, ProcessInstance> _processes = new();

    public bool TryGet(string key, out ProcessInstance? process) =>
        _processes.TryGetValue(key, out process);

    public ProcessState? GetState(string key)
    {
        if (_processes.TryGetValue(key, out var p))
            return p.State;
        return null;
    }

    public async Task<EventResult> HandleEventAsync(
        string processKey,
        ProcessEventRequest request,
        string correlationId,
        MetricsService metrics)
    {
        var process = _processes.GetOrAdd(processKey, _ => new ProcessInstance());
        var stopwatch = Stopwatch.StartNew();

        lock (process)
        {
            if (!process.ProcessedEventKeys.Add(request.IdempotencyKey))
            {
                metrics.IncrementDuplicate();
                Console.WriteLine($"[{correlationId}] Дубликат события {request.EventType} для {processKey}");
                return EventResult.IdempotentDuplicate;
            }

            var (newState, result, compensationEvent) = ApplyTransition(process.State, request);
            if (result == EventResult.InvalidTransition)
            {
                metrics.IncrementError();
                Console.WriteLine($"[{correlationId}] Ошибка перехода: {process.State} + {request.EventType}");
                return EventResult.InvalidTransition;
            }

            var oldState = process.State;
            process.State = newState;
            process.History.Add(new TransitionRecord(oldState, newState, request.EventType, DateTime.UtcNow, correlationId));

            stopwatch.Stop();
            metrics.RecordLatency(request.EventType, stopwatch.ElapsedMilliseconds);

            if (result == EventResult.Success)
                metrics.IncrementSuccess();
            else if (result == EventResult.CompensationTriggered)
                metrics.IncrementCompensation();

            Console.WriteLine($"[{correlationId}] Переход: {oldState} -> {newState} ({request.EventType})");
            return result;
        }
    }

    private (ProcessState newState, EventResult result, string? compensationEvent)
        ApplyTransition(ProcessState current, ProcessEventRequest request)
    {
        bool forceFail = false;
        if (request.Payload != null && request.Payload.TryGetValue("fail", out var failObj))
        {
            if (failObj is JsonElement jsonElement)
            {
                forceFail = jsonElement.ValueKind == JsonValueKind.True;
            }
            else if (failObj is bool b)
            {
                forceFail = b;
            }
        }

        return (current, request.EventType) switch
        {
            (ProcessState.Created, "ValidateRoom") =>
                (ProcessState.Step1_Validated, EventResult.Success, null),

            (ProcessState.Step1_Validated, "ReserveRoom") =>
                (ProcessState.Step2_RoomReserved, EventResult.Success, null),

            (ProcessState.Step2_RoomReserved, "NotifyParticipants") =>
                forceFail
                    ? (ProcessState.Compensating, EventResult.CompensationTriggered, "CancelReservation")
                    : (ProcessState.Step3_Notified, EventResult.Success, null),

            (ProcessState.Compensating, "CancelReservation") =>
                (ProcessState.Cancelled, EventResult.Success, null),

            (ProcessState.Step3_Notified, "ConfirmBooking") =>
                (ProcessState.Completed, EventResult.Success, null),

            _ => (current, EventResult.InvalidTransition, null)
        };
    }
}

public class ProcessInstance
{
    public ProcessState State { get; set; } = ProcessState.Created;
    public HashSet<string> ProcessedEventKeys { get; init; } = new();
    public List<TransitionRecord> History { get; init; } = new();
}

public record TransitionRecord(
    ProcessState From,
    ProcessState To,
    string EventType,
    DateTime Timestamp,
    string CorrelationId);