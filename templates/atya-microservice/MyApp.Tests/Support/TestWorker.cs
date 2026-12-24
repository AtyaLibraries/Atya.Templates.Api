using Atya.Hosting.BackgroundServices;
using Atya.Messaging.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MyApp.Tests.Support;

/// <summary>The worker as a real host whose HTTP client talks to a <see cref="StubOrdersApi"/>, with fast intervals and fast relay backoff.</summary>
public sealed class TestWorker : IAsyncDisposable
{
    private TestWorker(IHost host, CapturingLoggerProvider logs)
    {
        Host = host;
        Logs = logs;
    }

    public IHost Host { get; }

    public CapturingLoggerProvider Logs { get; }

    public InMemoryOutboxStore Outbox => Host.Services.GetRequiredService<InMemoryOutboxStore>();

    public static async Task<TestWorker> StartAsync(
        StubOrdersApi api,
        Action<HostApplicationBuilder>? configure = null,
        int maxAttempts = 5,
        bool start = true)
    {
        var logs = new CapturingLoggerProvider();
        var host = WorkerApp.Create(
            [],
            builder =>
            {
                var services = builder.Services;
                _ = builder.Logging.ClearProviders().AddProvider(logs);
                _ = services.ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => api));
                _ = services.Configure<WorkerOptions>(options => options.ApiBaseAddress = new Uri("http://stub.test/"));
                foreach (var name in new[] { PeriodicBackgroundServiceOptionNames.For<OrderPollerService>(), PeriodicBackgroundServiceOptionNames.For<OutboxRelayService>() })
                {
                    _ = services.Configure<PeriodicBackgroundServiceOptions>(name, options =>
                    {
                        options.Interval = TimeSpan.FromMilliseconds(40);
                        options.FailureDelay = TimeSpan.FromMilliseconds(40);
                        options.MaxConsecutiveFailures = null;
                    });
                }

                var relay = new OutboxRelayOptions { MaxAttempts = maxAttempts };
                relay.Backoff.Initial = TimeSpan.FromMilliseconds(10);
                relay.Backoff.Max = TimeSpan.FromMilliseconds(50);
                relay.Backoff.JitterFactor = 0;
                _ = services.AddSingleton(relay);
                configure?.Invoke(builder);
            });

        var worker = new TestWorker(host, logs);
        if (start)
        {
            await host.StartAsync();
        }

        return worker;
    }

    public async ValueTask DisposeAsync()
    {
        if (Host.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStarted.IsCancellationRequested)
        {
            await Host.StopAsync();
        }

        Host.Dispose();
    }
}
