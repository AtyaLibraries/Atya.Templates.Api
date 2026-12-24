using System.Diagnostics;
using System.Diagnostics.Metrics;
using MyApp;
using MyApp.Orders;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace MyApp.Tests.Support;

/// <summary>The reference API running in-process on a TestServer, with the real composition and failure-provoking endpoints added.</summary>
public sealed class TestApi : IAsyncDisposable
{
    private readonly WebApplication _app;

    private TestApi(WebApplication app, CapturingLoggerProvider logs, List<Activity> spans, List<Metric> metrics, bool kestrel)
    {
        _app = app;
        Logs = logs;
        Spans = spans;
        Metrics = metrics;
        if (kestrel)
        {
            BaseAddress = new Uri(app.Urls.First());
            Client = new HttpClient { BaseAddress = BaseAddress };
        }
        else
        {
            Server = app.GetTestServer();
            Client = app.GetTestClient();
            BaseAddress = Server.BaseAddress;
        }
    }

    public const string Secret = "Server=prod-db-7;Password=hunter2-s3cret";

    public CapturingLoggerProvider Logs { get; }

    public List<Activity> Spans { get; }

    public List<Metric> Metrics { get; }

    /// <summary>The in-process server; null when the API listens on a real loopback port.</summary>
    public TestServer? Server { get; }

    public Uri BaseAddress { get; }

    public HttpClient Client { get; }

    public OrderStore Orders => _app.Services.GetRequiredService<OrderStore>();

    public ReadinessGate Readiness => _app.Services.GetRequiredService<ReadinessGate>();

    /// <summary>Set by <c>/__test/slow</c> when its request token is cancelled.</summary>
    public TaskCompletionSource<bool> SlowEndpointCancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task<TestApi> StartAsync(Action<WebApplicationBuilder>? configureBuilder = null, bool kestrel = false)
    {
        var logs = new CapturingLoggerProvider();
        var spans = new List<Activity>();
        var metrics = new List<Metric>();
        TestApi? holder = null;

        var app = ApiApp.Create(
            [],
            builder =>
            {
                _ = kestrel ? builder.WebHost.UseUrls("http://127.0.0.1:0") : builder.WebHost.UseTestServer();
                _ = builder.Logging.ClearProviders().AddProvider(logs);
                _ = builder.Services.AddOpenTelemetry()
                    .WithTracing(tracing => tracing.AddInMemoryExporter(spans))
                    .WithMetrics(meters => meters.AddInMemoryExporter(metrics));
                configureBuilder?.Invoke(builder);
            },
            app => TestEndpoints.Map(app, () => holder!));

        await app.StartAsync();
        holder = new TestApi(app, logs, spans, metrics, kestrel);
        return holder;
    }

    public void Flush()
    {
        _ = _app.Services.GetRequiredService<TracerProvider>().ForceFlush(5000);
        _ = _app.Services.GetRequiredService<MeterProvider>().ForceFlush(5000);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
