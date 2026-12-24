using Atya.Application.Idempotency;
using Atya.Hosting.BackgroundServices;
using Atya.Http.Client;
using Atya.Messaging.Abstractions;
using Atya.Messaging.InMemory;
using Atya.Messaging.Outbox;
using Atya.Web.HealthChecks;
using Atya.Web.HealthChecks.Extensions;
using Microsoft.Extensions.Options;

namespace MyApp;

/// <summary>
/// The "Fulfilment" reference worker: poll the API, enqueue in the outbox, relay to the in-process bus, handle with
/// idempotency, call the API back. Each process owns its in-memory stores (they are single-process by design).
/// </summary>
public static class WorkerApp
{
    public const string ServiceName = "MyApp";
    public const string AcceptedContract = "orders.accepted";

    /// <summary>
    /// Builds the host. <paramref name="configureBuilder"/> is an extension point for hosts that embed the worker (the
    /// test host points the HTTP client at an in-process API and tunes intervals); the golden worker passes none.
    /// </summary>
    public static IHost Create(string[] args, Action<HostApplicationBuilder>? configureBuilder = null)
    {
        var builder = Host.CreateApplicationBuilder(args);
        var services = builder.Services;

        services.AddAtyaOpenTelemetry(options =>
        {
            options.Observation.ServiceName = ServiceName;
            options.Observation.ServiceVersion = "1.0.0";
            options.Instrumentations.HttpClient.Enabled = true;
            options.Instrumentations.Runtime.Enabled = true;
        });

        services.AddOptions<WorkerOptions>().Bind(builder.Configuration.GetSection(WorkerOptions.SectionName));
        _ = services.AddAtyaHttpClient()
            .ConfigureHttpClient((sp, client) => client.BaseAddress = sp.GetRequiredService<IOptions<WorkerOptions>>().Value.ApiBaseAddress);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<OrdersApiClient>();
        services.AddSingleton<EnqueuedOrders>();

        // Idempotency: dedupe by message id (in-memory store).
        services.AddSingleton<IIdempotencyStore>(sp => new InMemoryIdempotencyStore(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton(sp => new IdempotentExecutor(
            sp.GetRequiredService<IIdempotencyStore>(),
            sp.GetRequiredService<TimeProvider>(),
            new IdempotencyExecutorOptions { CompletionPolicy = IdempotencyCompletionPolicy.SuccessOnly },
            sp.GetRequiredService<ILogger<IdempotentExecutor>>()));

        // Messaging: contract registry, in-memory outbox store, publisher, in-process bus, relay.
        services.AddSingleton(new OutboxContractRegistry().Register<OrderAccepted>(AcceptedContract, schemaVersion: 1));
        services.AddSingleton<InMemoryOutboxStore>(sp => new InMemoryOutboxStore(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IOutboxStore>(sp => sp.GetRequiredService<InMemoryOutboxStore>());
        services.AddSingleton(sp => new OutboxMessageSerializer(sp.GetRequiredService<OutboxContractRegistry>()));
        services.AddSingleton(sp => new OutboxPublisher<OrderAccepted>(
            sp.GetRequiredService<IOutboxStore>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<OutboxMessageSerializer>()));
        services.AddSingleton<InMemoryMessageBus<OrderAccepted>>();
        services.AddSingleton<IMessagePublisher, BusTransport>();
        services.AddSingleton(new OutboxRelayOptions());
        services.AddScoped(sp => new OutboxRelay(
            sp.GetRequiredService<IOutboxStore>(),
            sp.GetRequiredService<IMessagePublisher>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetRequiredService<OutboxContractRegistry>(),
            sp.GetRequiredService<OutboxRelayOptions>()));
        services.AddSingleton<IMessageConsumer<OrderAccepted>, OrderAcceptedConsumer>();
        services.AddHostedService<BusSubscriber>();

        // Periodic workers with validated per-worker options.
        services.AddAtyaBackgroundService<OrderPollerService>(options => options.Interval = TimeSpan.FromSeconds(5));
        services.AddAtyaScopedBackgroundService<OutboxRelayService>(options => options.Interval = TimeSpan.FromSeconds(2));

        // Health checks as services: a worker has no HTTP listener, so the host (or an orchestrator probe) reads them.
        services.AddAtyaWebHealthChecks(health =>
            _ = health.AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: [AtyaHealthCheckTags.Live, AtyaHealthCheckTags.Ready]));

        configureBuilder?.Invoke(builder);
        return builder.Build();
    }
}
