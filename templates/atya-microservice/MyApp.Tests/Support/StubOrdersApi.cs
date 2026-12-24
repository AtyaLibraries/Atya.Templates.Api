using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace MyApp.Tests.Support;

/// <summary>
/// An in-memory stand-in for the Orders API the worker talks to: it lists placed orders and fulfils them, deduplicating on the
/// <c>Idempotency-Key</c> header as the real API does. Replace it with your own API's contract (or a recorded handler) when you adapt the
/// worker.
/// </summary>
public sealed class StubOrdersApi : HttpMessageHandler
{
    private readonly ConcurrentDictionary<Guid, string> _orders = new();
    private readonly ConcurrentDictionary<string, byte> _keys = new();
    private readonly ConcurrentQueue<(HttpMethod Method, string Path)> _requests = new();
    private int _fulfilled;
    private int _failuresLeft;

    public int FulfilledCount => Volatile.Read(ref _fulfilled);

    public IReadOnlyList<(HttpMethod Method, string Path)> Requests => _requests.ToArray();

    public int FulfilRequestCount => _requests.Count(request => request.Method == HttpMethod.Post && request.Path.EndsWith("/fulfil", StringComparison.Ordinal));

    /// <summary>Makes the next <paramref name="count"/> fulfil calls answer 503.</summary>
    public void FailNextFulfilCalls(int count) => Volatile.Write(ref _failuresLeft, count);

    public Guid Place()
    {
        var id = Guid.NewGuid();
        _orders[id] = "placed";
        return id;
    }

    public string? Status(Guid id) => _orders.TryGetValue(id, out var status) ? status : null;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.PathAndQuery;
        _requests.Enqueue((request.Method, path));

        if (request.Method == HttpMethod.Get && path.StartsWith("/orders?", StringComparison.Ordinal))
        {
            var items = _orders.Where(pair => pair.Value == "placed")
                .Select(pair => new { id = pair.Key, customer = "stub", sku = "SKU", quantity = 1, status = pair.Value })
                .ToArray();
            return Task.FromResult(Json(HttpStatusCode.OK, new { items, pageNumber = 1, pageSize = 50, totalCount = items.Length }));
        }

        if (request.Method == HttpMethod.Post && path.EndsWith("/fulfil", StringComparison.Ordinal))
        {
            if (Interlocked.Decrement(ref _failuresLeft) >= 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            }

            Interlocked.Exchange(ref _failuresLeft, 0);
            var id = Guid.Parse(path.Split('/')[2]);
            if (!_orders.ContainsKey(id))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var key = request.Headers.TryGetValues("Idempotency-Key", out var values) ? values.Single() : string.Empty;
            if (_keys.TryAdd(key, 0))
            {
                _orders[id] = "fulfilled";
                Interlocked.Increment(ref _fulfilled);
            }

            return Task.FromResult(Json(HttpStatusCode.OK, new { id, customer = "stub", sku = "SKU", quantity = 1, status = "fulfilled" }));
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
}
