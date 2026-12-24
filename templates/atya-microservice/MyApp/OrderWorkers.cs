using Atya.Application.Idempotency;
using Atya.Diagnostics.Logging.Extensions;
using Atya.Diagnostics.Metrics.Abstractions;
using Atya.Diagnostics.Metrics.Extensions;
using Atya.Diagnostics.Metrics.Tags;
using Atya.Diagnostics.Tracing.Abstractions;
using Atya.Diagnostics.Tracing.Correlation;
using Atya.Diagnostics.Tracing.Extensions;
using Atya.Hosting.BackgroundServices;
using Atya.Messaging.Abstractions;
using Atya.Messaging.InMemory;
using Atya.Messaging.Outbox;
using Microsoft.Extensions.Options;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace MyApp;

/// <summary>Orders that already have an outbox row, so a poll does not enqueue the same order twice.</summary>
public sealed class EnqueuedOrders
{
    private readonly ConcurrentDictionary<Guid, byte> _ids = new();

    public bool TryAdd(Guid id) => _ids.TryAdd(id, 0);

    public void Remove(Guid id) => _ = _ids.TryRemove(id, out _);
}

/// <summary>Periodic poller: reads placed orders from the API and enqueues <see cref="OrderAccepted"/> in the outbox.</summary>
public sealed class OrderPollerService(
    ILogger<OrderPollerService> logger,
    IOptionsMonitor<PeriodicBackgroundServiceOptions> options,
    TimeProvider timeProvider,
    OrdersApiClient api,
    OutboxPublisher<OrderAccepted> outbox,
    EnqueuedOrders enqueued,
    IOptions<WorkerOptions> workerOptions,
    IActivitySourceAccessor activities,
    IMeterAccessor meters)
    : PeriodicBackgroundService(logger, options, timeProvider)
{
    private readonly Counter<long> _accepted = meters.CreateCounter<long>("orders.accepted");

    protected override async Task ExecuteIterationAsync(CancellationToken cancellationToken)
    {
        var correlationId = CorrelationIdPolicy.Generate();
        using var correlation = CorrelationContext.Push(correlationId);
        using var activity = activities.StartInternalActivity("orders.poll");

        var page = await api.ListPlacedAsync(workerOptions.Value.PollPageSize, cancellationToken);
        if (page.IsFailure)
        {
            // A downstream failure is data, not a crash: log it and try again on the next tick.
            logger.LogResourceNotFound("orders-api", page.Error.Code);
            _ = activity?.MarkSuccess();
            return;
        }

        foreach (var order in page.Value.Items)
        {
            if (!enqueued.TryAdd(order.Id))
            {
                continue;
            }

            try
            {
                await outbox.PublishAsync(
                    new OrderAccepted(order.Id),
                    new MessagePublishOptions($"order-accepted-{order.Id:N}", correlationId),
                    cancellationToken);
                _accepted.IncrementSuccess(MetricTags.Operation("orders.accept"));
            }
            catch
            {
                enqueued.Remove(order.Id);
                throw;
            }
        }
    }
}

/// <summary>Periodic relay host: one scope and one relay pass per tick (the Outbox hosting recipe).</summary>
public sealed class OutboxRelayService(
    ILogger<OutboxRelayService> logger,
    IServiceScopeFactory scopeFactory,
    IOptionsMonitor<PeriodicBackgroundServiceOptions> options,
    TimeProvider timeProvider)
    : ScopedPeriodicBackgroundService(logger, scopeFactory, options, timeProvider)
{
    protected override async Task ExecuteIterationAsync(IServiceProvider scopedServices, CancellationToken cancellationToken)
    {
        var relay = scopedServices.GetRequiredService<OutboxRelay>();
        var result = await relay.PublishPendingAsync(cancellationToken);
        if (result.AttemptedCount > 0)
        {
            logger.LogOperationCompleted("outbox.relay", $"attempted={result.AttemptedCount} published={result.PublishedCount} failed={result.FailedCount}");
        }
    }
}

/// <summary>Forwards relay output to the in-process bus. The relay's transport is replaceable; the bus is the reference one.</summary>
public sealed class BusTransport(InMemoryMessageBus<OrderAccepted> bus) : IMessagePublisher
{
    public ValueTask PublishAsync(Type messageType, object message, MessagePublishOptions? options = null, CancellationToken cancellationToken = default) =>
        bus.PublishAsync((OrderAccepted)message, options, cancellationToken);
}

/// <summary>
/// Handles <see cref="OrderAccepted"/>: dedupes on the message id through Idempotency, then fulfils the order with the
/// message id as the API idempotency key. A failure is thrown so the relay records it and backs off.
/// </summary>
public sealed class OrderAcceptedConsumer(
    IdempotentExecutor executor,
    OrdersApiClient api,
    ILogger<OrderAcceptedConsumer> logger)
    : IMessageConsumer<OrderAccepted>
{
    public async ValueTask ConsumeAsync(MessageEnvelope<OrderAccepted> envelope, CancellationToken cancellationToken = default)
    {
        var key = IdempotencyKey.Create(envelope.MessageId);
        if (key.IsFailure)
        {
            throw new InvalidOperationException(key.Error.Code);
        }

        var result = await executor.ExecuteAsync(
            key.Value,
            async token =>
            {
                var response = await api.FulfilAsync(envelope.Message.OrderId, envelope.MessageId, token);
                return response.IsSuccess
                    ? Atya.Foundation.Results.Result.Success(true)
                    : Atya.Foundation.Results.Result.Failure<bool>(response.Error);
            },
            cancellationToken: cancellationToken);

        if (result.IsFailure)
        {
            logger.LogOperationFailed(new InvalidOperationException(result.Error.Code), "orders.fulfil", envelope.Message.OrderId);
            throw new InvalidOperationException($"Fulfilment failed: {result.Error.Code}");
        }
    }
}

/// <summary>Subscribes the consumer to the bus when the host starts.</summary>
public sealed class BusSubscriber(InMemoryMessageBus<OrderAccepted> bus, IMessageConsumer<OrderAccepted> consumer) : IHostedService
{
    private IMessageSubscription? _subscription;

    public async Task StartAsync(CancellationToken cancellationToken) =>
        _subscription = await bus.SubscribeAsync(consumer, cancellationToken);

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_subscription is not null)
        {
            await _subscription.UnsubscribeAsync(cancellationToken);
        }
    }
}
