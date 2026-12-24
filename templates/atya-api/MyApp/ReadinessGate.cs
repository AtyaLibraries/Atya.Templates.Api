using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MyApp;

/// <summary>An application dependency whose state decides readiness. The test host flips it to prove the 503 path.</summary>
public sealed class ReadinessGate
{
    private volatile bool _ready = true;

    public bool IsReady
    {
        get => _ready;
        set => _ready = value;
    }
}

public sealed class OrdersDependencyHealthCheck(ReadinessGate gate) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        Task.FromResult(
            gate.IsReady
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("orders dependency is down: host=db-internal-01"));
}
