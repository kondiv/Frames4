using Microsoft.Extensions.Diagnostics.HealthChecks;

public class DegradationFlag
{
    public bool IsDegraded { get; set; }
}

public class ReadinessHealthCheck : IHealthCheck
{
    private readonly DegradationFlag _flag;

    public ReadinessHealthCheck(DegradationFlag flag)
    {
        _flag = flag;
    }

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        if (_flag.IsDegraded)
            return Task.FromResult(HealthCheckResult.Unhealthy("Critical degradation: unable to process requests"));
        return Task.FromResult(HealthCheckResult.Healthy("Ready"));
    }
}