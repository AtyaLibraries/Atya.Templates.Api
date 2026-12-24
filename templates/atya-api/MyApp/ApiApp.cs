using Atya.Application.Idempotency;
using Atya.Application.Mediator;
using Atya.Errors.Validation.Abstractions;
using Atya.Foundation.Serialization;
using MyApp.Orders;
using Atya.Web.HealthChecks;
using Atya.Web.HealthChecks.Extensions;
using Atya.Web.Middleware.Extensions;
using Microsoft.AspNetCore.Http.Json;

namespace MyApp;

/// <summary>
/// The "Orders" reference API. The composition order below is the one the ATYA API template spec records:
/// observability, OpenTelemetry, web middleware (which owns ProblemDetails), mediator, health.
/// </summary>
public static class ApiApp
{
    public const string ServiceName = "MyApp";

    /// <summary>
    /// Builds the application. The two optional callbacks are extension points for hosts that embed the API (the test
    /// host adds endpoints that provoke failures); the golden application itself passes none.
    /// </summary>
    public static WebApplication Create(
        string[] args,
        Action<WebApplicationBuilder>? configureBuilder = null,
        Action<WebApplication>? configurePipeline = null)
    {
        var builder = WebApplication.CreateBuilder(args);

        // 1-2. Logging, tracing, metrics and observation are composed by the OpenTelemetry package, which also wires the
        //      SDK, the instrumentations and the exporters from configuration.
        builder.Services.AddAtyaOpenTelemetry(options =>
        {
            options.Observation.ServiceName = ServiceName;
            options.Observation.ServiceVersion = "1.0.0";
            options.Instrumentations.AspNetCore.Enabled = true;
            options.Instrumentations.HttpClient.Enabled = true;
            options.Instrumentations.Runtime.Enabled = true;
        });

        // 3-4. ProblemDetails and the web middleware (correlation boundary, exception mapping, Result mapping).
        builder.Services.AddAtyaWebMiddleware();

        // One JsonSerializerOptions for HTTP bodies (Atya.Foundation.Serialization).
        builder.Services.Configure<JsonOptions>(options => options.SerializerOptions.ApplyAtyaDefaults());

        // 5. Application services: mediator (generated registration), validation, idempotency, the in-memory store.
        builder.Services.AddAtyaMediator();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<OrderStore>();
        builder.Services.AddSingleton<IValidator<CreateOrderRequest>, CreateOrderValidator>();
        builder.Services.AddSingleton<IIdempotencyStore>(sp => new InMemoryIdempotencyStore(sp.GetRequiredService<TimeProvider>()));
        builder.Services.AddSingleton(sp => new IdempotentExecutor(
            sp.GetRequiredService<IIdempotencyStore>(),
            sp.GetRequiredService<TimeProvider>(),
            new IdempotencyExecutorOptions { CompletionPolicy = IdempotencyCompletionPolicy.SuccessOnly },
            sp.GetRequiredService<ILogger<IdempotentExecutor>>()));

        // 6. Health: live is "the process answers", ready includes one application dependency check.
        builder.Services.AddSingleton<ReadinessGate>();
        builder.Services.AddAtyaWebHealthChecks(health =>
        {
            _ = health.AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: [AtyaHealthCheckTags.Live]);
            _ = health.AddCheck<OrdersDependencyHealthCheck>("orders-dependency", tags: [AtyaHealthCheckTags.Ready]);
        });

        configureBuilder?.Invoke(builder);

        var app = builder.Build();
        app.UseAtyaWebMiddleware();
        _ = app.MapOrders();
        _ = app.MapAtyaWebHealthChecks();

        configurePipeline?.Invoke(app);
        return app;
    }
}
