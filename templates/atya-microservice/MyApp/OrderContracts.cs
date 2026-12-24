namespace MyApp;

/// <summary>The message the worker publishes through the outbox. Contract name: <c>orders.accepted@1</c>.</summary>
public sealed record OrderAccepted(Guid OrderId);

/// <summary>The worker's view of an order returned by the API.</summary>
public sealed record OrderView(Guid Id, string Customer, string Sku, int Quantity, string Status);

/// <summary>The worker's view of one page of orders.</summary>
public sealed record OrdersPage(IReadOnlyList<OrderView> Items, int PageNumber, int PageSize, int TotalCount);

public sealed class WorkerOptions
{
    public const string SectionName = "Worker";

    /// <summary>Base address of the Orders API.</summary>
    public Uri ApiBaseAddress { get; set; } = new("http://localhost:5080");

    /// <summary>Maximum orders read per poll.</summary>
    public int PollPageSize { get; set; } = 50;
}
