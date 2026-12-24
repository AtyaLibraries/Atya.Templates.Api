using Atya.Hosting.BackgroundServices;
using Atya.Messaging.Abstractions;
using Atya.Messaging.InMemory;
using Atya.Messaging.Outbox;
using MyApp.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System.Diagnostics;

namespace MyApp.Tests;

/// <summary>
/// The worker scenarios of the Atya reference applications (W1-W5) against a <see cref="StubOrdersApi"/>: end to end, duplicate delivery,
/// a poison message, lifecycle and a failing downstream.
/// </summary>
public sealed class WorkerScenarios
{
    [Fact]
    public async Task W1_A_Placed_Order_Is_Polled_Relayed_Handled_And_Fulfilled_Exactly_Once()
    {
        var api = new StubOrdersApi();
        var id = api.Place();
        await using var worker = await TestWorker.StartAsync(api);

        await Polling.UntilAsync(() => api.Status(id) == "fulfilled", "the order is fulfilled");
        await Polling.UntilAsync(() => worker.Outbox.Messages.Any(m => m.Status == OutboxMessageStatus.Published), "the outbox row is published");

        api.FulfilledCount.Should().Be(1);
        var row = worker.Outbox.Messages.Single(m => m.ContractName == WorkerApp.AcceptedContract);
        row.Status.Should().Be(OutboxMessageStatus.Published);
        row.MessageId.Should().Be($"order-accepted-{id:N}");
        api.FulfilRequestCount.Should().Be(1);
    }

    [Fact]
    public async Task W2_A_Duplicate_Delivery_Has_One_Side_Effect()
    {
        var api = new StubOrdersApi();
        var id = api.Place();
        await using var worker = await TestWorker.StartAsync(api, builder =>
            builder.Services.AddSingleton<IMessagePublisher>(sp => new DuplicatingTransport(sp.GetRequiredService<InMemoryMessageBus<OrderAccepted>>())));

        await Polling.UntilAsync(() => api.Status(id) == "fulfilled", "the order is fulfilled");
        await Polling.UntilAsync(() => worker.Outbox.Messages.Any(m => m.Status == OutboxMessageStatus.Published), "the outbox row is published");

        worker.Host.Services.GetRequiredService<InMemoryMessageBus<OrderAccepted>>().PublishedMessages.Should().HaveCount(2, "the envelope was delivered twice");
        api.FulfilledCount.Should().Be(1);
        api.FulfilRequestCount.Should().Be(1, "the consumer deduplicates on the message id");
    }

    [Fact]
    public async Task W3_A_Poison_Message_Backs_Off_Then_Fails_Terminally_While_The_Worker_Stays_Healthy()
    {
        var api = new StubOrdersApi();
        var id = api.Place();
        var failing = new FailingConsumer();
        await using var worker = await TestWorker.StartAsync(
            api,
            builder => builder.Services.AddSingleton<IMessageConsumer<OrderAccepted>>(failing),
            maxAttempts: 3);

        await Polling.UntilAsync(() => worker.Outbox.Messages.Any(m => m.Status == OutboxMessageStatus.Failed), "the row is terminally failed");

        var row = worker.Outbox.Messages.Single();
        row.AttemptCount.Should().Be(3);
        failing.Calls.Should().Be(3);
        api.Status(id).Should().Be("placed");
        (await worker.Host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(TestContext.Current.CancellationToken))
            .Status.Should().Be(HealthStatus.Healthy);
    }

    [Fact]
    public async Task W4_Invalid_Worker_Options_Fail_Host_Start_And_Stop_Completes_Promptly()
    {
        var api = new StubOrdersApi();
        await using (var invalid = await TestWorker.StartAsync(
                         api,
                         builder => builder.Services.Configure<PeriodicBackgroundServiceOptions>(
                             PeriodicBackgroundServiceOptionNames.For<OrderPollerService>(),
                             options => options.Interval = TimeSpan.Zero),
                         start: false))
        {
            var start = async () => await invalid.Host.StartAsync(TestContext.Current.CancellationToken);

            var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
            failure.Message.Should().Contain("Interval").And.Contain(nameof(OrderPollerService));
        }

        await using var worker = await TestWorker.StartAsync(api);
        await Polling.UntilAsync(() => api.Requests.Count > 0, "the poller ticked at least once");

        var stopwatch = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        await worker.Host.StopAsync(timeout.Token);

        stopwatch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task W5_A_Failing_API_Is_Retried_Without_Crashing_The_Worker()
    {
        var api = new StubOrdersApi();
        var id = api.Place();
        api.FailNextFulfilCalls(2);
        await using var worker = await TestWorker.StartAsync(api);

        await Polling.UntilAsync(() => api.Status(id) == "fulfilled", "the order is fulfilled after the API recovers");
        await Polling.UntilAsync(() => worker.Outbox.Messages.Any(m => m.Status == OutboxMessageStatus.Published), "the row is published");

        worker.Outbox.Messages.Single().AttemptCount.Should().BeGreaterThan(1, "the first attempts failed and the relay retried");
        api.FulfilledCount.Should().Be(1);
        (await worker.Host.Services.GetRequiredService<HealthCheckService>().CheckHealthAsync(TestContext.Current.CancellationToken))
            .Status.Should().Be(HealthStatus.Healthy);
    }

    private sealed class DuplicatingTransport(InMemoryMessageBus<OrderAccepted> bus) : IMessagePublisher
    {
        public async ValueTask PublishAsync(Type messageType, object message, MessagePublishOptions? options = null, CancellationToken cancellationToken = default)
        {
            await bus.PublishAsync((OrderAccepted)message, options, cancellationToken);
            await bus.PublishAsync((OrderAccepted)message, options, cancellationToken);
        }
    }

    private sealed class FailingConsumer : IMessageConsumer<OrderAccepted>
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public ValueTask ConsumeAsync(MessageEnvelope<OrderAccepted> envelope, CancellationToken cancellationToken = default)
        {
            _ = Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("handler always fails");
        }
    }
}
