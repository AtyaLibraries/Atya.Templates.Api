using System.Collections.Concurrent;

namespace MyApp.Orders;

/// <summary>
/// The in-memory order store. It is single-process on purpose: the reference composition does not depend on a
/// durable provider (ATYA-153). The counters let the scenarios prove that a handler ran exactly once.
/// </summary>
public sealed class OrderStore
{
    private readonly ConcurrentDictionary<Guid, Order> _orders = new();
    private int _created;
    private int _fulfilled;

    public int CreatedCount => Volatile.Read(ref _created);

    public int FulfilledCount => Volatile.Read(ref _fulfilled);

    public void Add(Order order)
    {
        _orders[order.Id.Value] = order;
        _ = Interlocked.Increment(ref _created);
    }

    public Order? Find(Guid id) => _orders.TryGetValue(id, out var order) ? order : null;

    public IReadOnlyList<Order> Query(OrderStatus? status) =>
        _orders.Values
            .Where(order => status is null || order.Status == status)
            .OrderBy(order => order.Id.Value)
            .ToList();

    public Order? Fulfil(Guid id)
    {
        while (_orders.TryGetValue(id, out var current))
        {
            if (current.Status == OrderStatus.Fulfilled)
            {
                return current;
            }

            var updated = current with { Status = OrderStatus.Fulfilled };
            if (_orders.TryUpdate(id, updated, current))
            {
                _ = Interlocked.Increment(ref _fulfilled);
                return updated;
            }
        }

        return null;
    }
}
