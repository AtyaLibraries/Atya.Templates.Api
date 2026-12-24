using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atya.Application.Idempotency;
using Atya.Application.Mediator;
using Atya.Data.Pagination;
using Atya.Errors.Validation.Abstractions;
using Atya.Errors.Validation.Extensions;
using Atya.Foundation.Results;
using MyApp.Orders;
using Atya.Web.Middleware.Extensions;
using Atya.Web.Middleware.Http;

namespace MyApp;

public static class OrderEndpoints
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";

    public static IEndpointRouteBuilder MapOrders(this IEndpointRouteBuilder app)
    {
        _ = app.MapPost("/orders", CreateAsync);
        _ = app.MapGet("/orders", ListAsync);
        _ = app.MapGet("/orders/{id:guid}", GetAsync);
        _ = app.MapPost("/orders/{id:guid}/fulfil", FulfilAsync);
        return app;
    }

    private static async Task<IResult> CreateAsync(
        CreateOrderRequest body,
        HttpContext http,
        IValidator<CreateOrderRequest> validator,
        IMediator mediator,
        IdempotentExecutor executor,
        CancellationToken cancellationToken)
    {
        var key = ReadKey(http);
        if (key.IsFailure)
        {
            return key.Error.ToHttpResult(http);
        }

        var validation = (await validator.ValidateAsync(body, cancellationToken)).ToResult();
        if (validation.IsFailure)
        {
            return validation.ToHttpResult(http);
        }

        var result = await executor.ExecuteAsync(
            key.Value,
            async token => await mediator.Send(new CreateOrder(body), token),
            new IdempotencyCallOptions { RequestFingerprint = Fingerprint(body) },
            cancellationToken);

        return result.ToHttpResult(http, success: HttpSuccess.Created<OrderDto>(order => $"/orders/{order.Id}"));
    }

    private static async Task<IResult> ListAsync(
        HttpContext http,
        IMediator mediator,
        int? page,
        int? pageSize,
        string? status,
        CancellationToken cancellationToken)
    {
        var request = PageRequest.Create(page ?? 1, pageSize ?? 20);
        if (request.IsFailure)
        {
            return request.ToHttpResult(http);
        }

        OrderStatus? parsed = null;
        if (status is not null)
        {
            if (!Enum.TryParse<OrderStatus>(status, ignoreCase: true, out var value))
            {
                return Result.Failure(new Error("orders.invalid_status", "Status must be 'placed' or 'fulfilled'.", "status", kind: ErrorKind.Validation))
                    .ToHttpResult(http);
            }

            parsed = value;
        }

        return (await mediator.Send(new ListOrders(request.Value, parsed), cancellationToken)).ToHttpResult(http);
    }

    private static async Task<IResult> GetAsync(Guid id, HttpContext http, IMediator mediator, CancellationToken cancellationToken) =>
        (await mediator.Send(new GetOrder(id), cancellationToken)).ToHttpResult(http);

    private static async Task<IResult> FulfilAsync(
        Guid id,
        HttpContext http,
        IMediator mediator,
        IdempotentExecutor executor,
        CancellationToken cancellationToken)
    {
        var key = ReadKey(http);
        if (key.IsFailure)
        {
            return key.Error.ToHttpResult(http);
        }

        var result = await executor.ExecuteAsync(
            key.Value,
            async token => await mediator.Send(new FulfilOrder(id), token),
            new IdempotencyCallOptions { RequestFingerprint = id.ToString("N") },
            cancellationToken);

        return result.ToHttpResult(http);
    }

    private static Result<IdempotencyKey> ReadKey(HttpContext http) =>
        IdempotencyKey.Create(http.Request.Headers[IdempotencyKeyHeader].ToString());

    private static string Fingerprint(CreateOrderRequest body) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(body))));
}
