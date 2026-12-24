using Atya.Foundation.Guards;
using Atya.Foundation.Primitives.StronglyTypedIds;

namespace MyApp.Orders;

/// <summary>A strongly typed order identifier (Atya.Foundation.Primitives).</summary>
public sealed record OrderId : StronglyTypedId<Guid>
{
    public OrderId(Guid value)
        : base(Guard.AgainstEmpty(value))
    {
    }

    public static OrderId New() => new(Guid.NewGuid());
}

public enum OrderStatus
{
    Placed,
    Fulfilled,
}

/// <summary>The order aggregate. Domain constructors validate with Atya.Foundation.Guards.</summary>
public sealed record Order(OrderId Id, string Customer, string Sku, int Quantity, OrderStatus Status)
{
    public static Order Place(string customer, string sku, int quantity) =>
        new(
            OrderId.New(),
            Guard.AgainstNullOrWhiteSpace(customer),
            Guard.AgainstNullOrWhiteSpace(sku),
            Guard.AgainstZeroOrNegative(quantity),
            OrderStatus.Placed);

    public OrderDto ToDto() => new(Id.Value, Customer, Sku, Quantity, Status.ToString().ToLowerInvariant());
}

/// <summary>The wire shape of an order.</summary>
public sealed record OrderDto(Guid Id, string Customer, string Sku, int Quantity, string Status);

/// <summary>The body of <c>POST /orders</c>.</summary>
public sealed record CreateOrderRequest(string? Customer, string? Sku, int Quantity);
