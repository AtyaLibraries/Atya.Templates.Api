using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Atya.Foundation.Results;
using Atya.Governance.Testing.Contracts;
using Atya.Http.Client;
using MyApp;
using MyApp.Orders;
using MyApp.Tests.Support;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MyApp.Tests;

/// <summary>Scenarios A1-A8: the Orders API composed from published packages, observed over real HTTP on a TestServer.</summary>
public sealed class ApiScenarios
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpRequestMessage Post(string key, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/orders") { Content = JsonContent.Create(body) };
        request.Headers.Add(OrderEndpoints.IdempotencyKeyHeader, key);
        return request;
    }

    private static AtyaHttpClient ClientFor(HttpClient http) =>
        new(http, Options.Create(new AtyaHttpClientOptions()), NullLogger<AtyaHttpClient>.Instance);

    [Fact]
    public async Task A1_Idempotent_Create_Replays_The_Same_Response_And_Rejects_A_Different_Payload()
    {
        await using var api = await TestApi.StartAsync();
        var body = new { customer = "Ada", sku = "SKU-1", quantity = 2 };

        using var first = await api.Client.SendAsync(Post("key-a1", body), Ct);
        using var replay = await api.Client.SendAsync(Post("key-a1", body), Ct);
        using var different = await api.Client.SendAsync(Post("key-a1", new { customer = "Ada", sku = "SKU-1", quantity = 3 }), Ct);

        first.StatusCode.Should().Be(HttpStatusCode.Created);
        first.Headers.Location.Should().NotBeNull();
        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        (await replay.Content.ReadAsStringAsync(Ct)).Should().Be(await first.Content.ReadAsStringAsync(Ct));
        api.Orders.CreatedCount.Should().Be(1, "the handler runs once for the same key");
        different.StatusCode.Should().Be(HttpStatusCode.Conflict);
        using var problem = JsonDocument.Parse(await different.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("atya.application.idempotency.payload_mismatch");
        api.Orders.CreatedCount.Should().Be(1);
    }

    [Fact]
    public async Task A1_Create_Without_An_Idempotency_Key_Is_A_Validation_Problem()
    {
        await using var api = await TestApi.StartAsync();

        using var response = await api.Client.PostAsJsonAsync("/orders", new { customer = "Ada", sku = "SKU-1", quantity = 1 }, Ct);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        api.Orders.CreatedCount.Should().Be(0);
    }

    [Fact]
    public async Task A2_Validation_Via_A_Failure_Result_Conforms_To_The_Golden_Wire_Shape_And_The_Client_Rebuilds_Every_Detail()
    {
        await using var api = await TestApi.StartAsync();

        using var raw = await api.Client.GetAsync("/__test/validation-result", Ct);
        var body = await raw.Content.ReadAsStringAsync(Ct);
        var viaClient = await ClientFor(api.Client).SendAsync(new HttpRequestMessage(HttpMethod.Get, "/__test/validation-result"), Ct);

        raw.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity, "a non-validation-kind parent maps as a failure; the contract is the errors member");
        ValidationWireSchema.AssertConforms(body);
        AssertGoldenDetails(viaClient);
    }

    [Fact]
    public async Task A2_An_Invalid_Create_Body_Reaches_The_Client_As_A_Failure_Result_With_Every_Field_Error()
    {
        await using var api = await TestApi.StartAsync();
        var invalid = new CreateOrderRequest(" ", null, 0);
        var expected = (await new CreateOrderValidator().ValidateAsync(invalid, Ct)).Errors;
        using var request = Post("key-a2", invalid);

        var result = await ClientFor(api.Client).SendAsync(request, Ct);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Validation);
        expected.Should().HaveCount(3);
        // ValidationResult.ToResult() makes a validation-kind parent, and the wire carries that parent as one targetless
        // summary entry next to the field entries (documented in ValidationWireContractTests). Every field error is present.
        result.Error.Details.Where(d => d.Target is not null).Select(d => (d.Target, d.Code, d.Message))
            .Should().BeEquivalentTo(expected.Select(e => (e.PropertyName, e.ErrorCode, e.Message)));
        result.Error.Details.Where(d => d.Target is null).Should().ContainSingle().Which.Code.Should().Be("atya.errors.validation.failed");
        result.Error.Details.Should().OnlyContain(d => d.Kind == ErrorKind.Validation);
        using var raw = await api.Client.SendAsync(Post("key-a2-raw", invalid), Ct);
        raw.StatusCode.Should().Be(HttpStatusCode.BadRequest, "a validation-kind failure maps to 400");
        ValidationWireSchemaShape.AssertObjectKeyedByTarget(await raw.Content.ReadAsStringAsync(Ct), ["", "customer", "sku", "quantity"]);
    }

    [Fact]
    public async Task A3_Validation_Via_A_Thrown_ValidationException_Gives_The_Client_The_Same_Details()
    {
        await using var api = await TestApi.StartAsync();

        using var raw = await api.Client.GetAsync("/__test/validation-exception", Ct);
        var viaClient = await ClientFor(api.Client).SendAsync(new HttpRequestMessage(HttpMethod.Get, "/__test/validation-exception"), Ct);

        raw.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        // The wire shape of this path is owned by ATYA-148's characterization test (and ATYA-052); the client round trip is asserted here.
        AssertGoldenDetails(viaClient);
    }

    [Fact]
    public async Task A4_A_5xx_Never_Leaks_Exception_Text_Or_Secrets_And_Carries_The_Correlation_Id()
    {
        await using var api = await TestApi.StartAsync();

        foreach (var path in new[] { "/__test/boom", "/__test/unexpected" })
        {
            using var response = await api.Client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);

            ((int)response.StatusCode).Should().Be(500, path);
            text.Should().NotContain("hunter2", path).And.NotContain("prod-db-7").And.NotContain("InvalidOperationException")
                .And.NotContain("exploded").And.NotContain("Connection failed").And.NotContain("   at ");
            using var problem = JsonDocument.Parse(text);
            problem.RootElement.GetProperty("status").GetInt32().Should().Be(500);
            problem.RootElement.TryGetProperty("traceId", out _).Should().BeTrue(path);
            problem.RootElement.TryGetProperty("correlationId", out var correlation).Should().BeTrue(path);
            correlation.GetString().Should().Be(response.Headers.GetValues("X-Correlation-ID").Single());
        }

        api.Logs.Logs.Where(l => l.Level < LogLevel.Error).Select(l => l.Message).Should().NotContain(m => m.Contains("hunter2"));
    }

    [Fact]
    public async Task A5_A_Missing_Order_Is_A_404_Problem_With_A_Stable_Code()
    {
        await using var api = await TestApi.StartAsync();

        using var response = await api.Client.GetAsync($"/orders/{Guid.NewGuid()}", Ct);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("type").GetString().Should().Be("urn:atya:problem-type:not-found");
        problem.RootElement.GetProperty("errorCode").GetString().Should().Be("orders.not_found");
    }

    [Fact]
    public async Task A6_Client_Cancellation_Cancels_The_Handler_Without_An_Error_Log()
    {
        await using var api = await TestApi.StartAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var call = api.Client.GetAsync("/__test/slow", cancellation.Token);
        await cancellation.CancelAsync();
        var act = async () => await call;

        await act.Should().ThrowAsync<OperationCanceledException>();
        (await api.SlowEndpointCancelled.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct)).Should().BeTrue("the handler's token is cancelled");
        api.Logs.Logs.Should().NotContain(l => l.Level >= LogLevel.Error, "a client abort is not a server error");
    }

    [Fact]
    public async Task A7_Health_Is_Minimal_And_Readiness_Fails_With_503_While_Liveness_Stays_Up()
    {
        await using var api = await TestApi.StartAsync();

        using var live = await api.Client.GetAsync("/health/live", Ct);
        using var ready = await api.Client.GetAsync("/health/ready", Ct);
        api.Readiness.IsReady = false;
        using var notReady = await api.Client.GetAsync("/health/ready", Ct);
        using var stillLive = await api.Client.GetAsync("/health/live", Ct);

        live.StatusCode.Should().Be(HttpStatusCode.OK);
        ready.StatusCode.Should().Be(HttpStatusCode.OK);
        (await live.Content.ReadAsStringAsync(Ct)).Should().Be("""{"status":"Healthy"}""");
        notReady.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var unhealthy = await notReady.Content.ReadAsStringAsync(Ct);
        unhealthy.Should().Be("""{"status":"Unhealthy"}""");
        unhealthy.Should().NotContain("db-internal").And.NotContain("orders-dependency");
        stillLive.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A8_Correlation_Honours_A_Valid_Id_And_Replaces_An_Invalid_One()
    {
        await using var api = await TestApi.StartAsync();
        using var honoured = new HttpRequestMessage(HttpMethod.Get, $"/orders/{Guid.NewGuid()}");
        honoured.Headers.Add("X-Correlation-ID", "caller-corr-123");
        using var oversized = new HttpRequestMessage(HttpMethod.Get, $"/orders/{Guid.NewGuid()}");
        oversized.Headers.Add("X-Correlation-ID", new string('x', 500));

        using var honouredResponse = await api.Client.SendAsync(honoured, Ct);
        using var oversizedResponse = await api.Client.SendAsync(oversized, Ct);

        honouredResponse.Headers.GetValues("X-Correlation-ID").Should().ContainSingle().Which.Should().Be("caller-corr-123");
        using var problem = JsonDocument.Parse(await honouredResponse.Content.ReadAsStringAsync(Ct));
        problem.RootElement.GetProperty("correlationId").GetString().Should().Be("caller-corr-123");
        var replaced = oversizedResponse.Headers.GetValues("X-Correlation-ID").Single();
        replaced.Should().NotBe(new string('x', 500)).And.MatchRegex("^[A-Za-z0-9._:-]{1,128}$");

        // The id is in the log scope of the handler's own log records.
        using var create = await api.Client.SendAsync(WithCorrelation(Post("key-a8", new { customer = "Ada", sku = "S", quantity = 1 }), "scope-corr-9"), Ct);
        api.Logs.Logs.Where(l => l.Message.Contains("orders.create")).Should()
            .Contain(l => l.Scope.Any(s => s.Key == "CorrelationId" && Equals(s.Value, "scope-corr-9")));
    }

    private static HttpRequestMessage WithCorrelation(HttpRequestMessage request, string id)
    {
        request.Headers.Add("X-Correlation-ID", id);
        return request;
    }

    private static void AssertGoldenDetails(Result result)
    {
        result.IsFailure.Should().BeTrue();
        result.Error.Details.Should().HaveCount(TestEndpoints.GoldenFailures.Length);
        result.Error.Details.Select(d => (d.Target, d.Code, d.Message)).Should().BeEquivalentTo(TestEndpoints.GoldenFailures);
        result.Error.Details.Should().OnlyContain(d => d.Kind == ErrorKind.Validation);
    }
}

internal static class ValidationWireSchemaShape
{
    /// <summary>The Result path writes <c>errors</c> as an object keyed by target; each value is an array of entries.</summary>
    public static void AssertObjectKeyedByTarget(string problemJson, string[] targets)
    {
        using var document = JsonDocument.Parse(problemJson);
        var errors = document.RootElement.GetProperty("errors");
        errors.ValueKind.Should().Be(JsonValueKind.Object);
        errors.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(targets);
    }
}
