using System.Net.Http.Json;
using Atya.Foundation.Results;
using Atya.Http.Client;

namespace MyApp;

/// <summary>The worker's calls to the Orders API. Every outcome is a Result; HTTP failures are never exceptions.</summary>
public sealed class OrdersApiClient(AtyaHttpClient client)
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    public async Task<Result<OrdersPage>> ListPlacedAsync(int pageSize, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/orders?status=placed&page=1&pageSize={pageSize}");
        return await client.SendJsonAsync<OrdersPage>(request, cancellationToken);
    }

    public async Task<Result> FulfilAsync(Guid orderId, string idempotencyKey, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/orders/{orderId}/fulfil");
        request.Headers.TryAddWithoutValidation(IdempotencyKeyHeader, idempotencyKey);
        return await client.SendAsync(request, cancellationToken);
    }
}
