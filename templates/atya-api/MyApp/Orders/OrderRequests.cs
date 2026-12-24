using Atya.Application.Mediator;
using Atya.Data.Pagination;
using Atya.Diagnostics.Logging.Extensions;
using Atya.Diagnostics.Metrics.Abstractions;
using Atya.Diagnostics.Metrics.Extensions;
using Atya.Diagnostics.Metrics.Tags;
using Atya.Diagnostics.Tracing.Abstractions;
using Atya.Diagnostics.Tracing.Extensions;
using Atya.Foundation.Results;
using System.Diagnostics.Metrics;

namespace MyApp.Orders;

public sealed record CreateOrder(CreateOrderRequest Body) : IRequest<OrderDto>;

public sealed record GetOrder(Guid Id) : IRequest<OrderDto>;

public sealed record ListOrders(PageRequest Page, OrderStatus? Status) : IRequest<PagedResult<OrderDto>>;

public sealed record FulfilOrder(Guid Id) : IRequest<OrderDto>;

public static class OrderErrors
{
    public static Error NotFound(Guid id) =>
        new("orders.not_found", $"Order '{id}' was not found.", ErrorKind.NotFound);
}

/// <summary>Handlers return Results; each runs inside an observed operation (activity + bounded-tag counter).</summary>
public sealed class CreateOrderHandler(
    OrderStore store,
    IActivitySourceAccessor activities,
    IMeterAccessor meters,
    ILogger<CreateOrderHandler> logger)
    : IRequestHandler<CreateOrder, OrderDto>
{
    private readonly Counter<long> _created = meters.CreateCounter<long>("orders.created");

    public ValueTask<Result<OrderDto>> Handle(CreateOrder request, CancellationToken cancellationToken)
    {
        using var activity = activities.StartInternalActivity("orders.create");
        logger.LogOperationStarted("orders.create");
        var order = Order.Place(request.Body.Customer!, request.Body.Sku!, request.Body.Quantity);
        store.Add(order);
        _created.IncrementSuccess(MetricTags.Operation("orders.create"));
        _ = activity?.MarkSuccess();
        logger.LogOperationCompleted("orders.create");
        return ValueTask.FromResult(Result.Success(order.ToDto()));
    }
}

public sealed class GetOrderHandler(OrderStore store) : IRequestHandler<GetOrder, OrderDto>
{
    public ValueTask<Result<OrderDto>> Handle(GetOrder request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            store.Find(request.Id) is { } order
                ? Result.Success(order.ToDto())
                : Result.Failure<OrderDto>(OrderErrors.NotFound(request.Id)));
}

public sealed class ListOrdersHandler(OrderStore store) : IRequestHandler<ListOrders, PagedResult<OrderDto>>
{
    public ValueTask<Result<PagedResult<OrderDto>>> Handle(ListOrders request, CancellationToken cancellationToken)
    {
        var all = store.Query(request.Status);
        var items = all.Skip((int)request.Page.LongOffset).Take(request.Page.PageSize).Select(order => order.ToDto()).ToList();
        return ValueTask.FromResult(PagedResult.Create(items, request.Page, all.Count));
    }
}

public sealed class FulfilOrderHandler(OrderStore store) : IRequestHandler<FulfilOrder, OrderDto>
{
    public ValueTask<Result<OrderDto>> Handle(FulfilOrder request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(
            store.Fulfil(request.Id) is { } order
                ? Result.Success(order.ToDto())
                : Result.Failure<OrderDto>(OrderErrors.NotFound(request.Id)));
}
