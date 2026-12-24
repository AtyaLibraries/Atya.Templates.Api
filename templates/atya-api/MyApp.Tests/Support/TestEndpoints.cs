using Atya.Errors.Exceptions;
using Atya.Errors.Exceptions.Models;
using Atya.Foundation.Results;
using Atya.Web.Middleware.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace MyApp.Tests.Support;

/// <summary>
/// Endpoints that exist only in the test host, to provoke failures through the reference application's real pipeline.
/// The golden application never ships them.
/// </summary>
public static class TestEndpoints
{
    /// <summary>The golden validation failures (ValidationWireSchema.GoldenJson): three entries on <c>email</c> and <c>age</c>.</summary>
    public static readonly (string Target, string Code, string Message)[] GoldenFailures =
    [
        ("email", "atya.contract.email_required", "Email is required."),
        ("email", "atya.contract.email_malformed", "Email is malformed."),
        ("age", "atya.contract.age_not_positive", "Age must be positive."),
    ];

    public static void Map(WebApplication app, Func<TestApi> host)
    {
        _ = app.MapGet("/__test/validation-result", (HttpContext http) =>
            Result.Failure(new Error(
                "atya.contract.validation_failed",
                "Validation failed.",
                target: null,
                // The parent is deliberately not validation-kind: a validation-kind parent is itself emitted under the empty target.
                details: GoldenFailures.Select(f => new Error(f.Code, f.Message, f.Target, kind: ErrorKind.Validation)).ToArray(),
                kind: ErrorKind.Failure)).ToHttpResult(http));

        _ = app.MapGet("/__test/validation-exception", IResult () =>
        {
            throw new ValidationException(
                "Validation failed.",
                GoldenFailures.Select(f => new ValidationExceptionItem(f.Target, f.Message, f.Code)).ToArray());
        });

        _ = app.MapGet("/__test/boom", IResult () =>
            throw new InvalidOperationException(
                "Connection failed: " + TestApi.Secret,
                new InvalidOperationException("inner detail " + TestApi.Secret)));

        _ = app.MapGet("/__test/unexpected", (HttpContext http) =>
            Result.Failure(new Error("orders.internal", "Database exploded: " + TestApi.Secret, ErrorKind.Unexpected)).ToHttpResult(http));

        _ = app.MapGet("/__test/slow", async (HttpContext http) =>
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, http.RequestAborted);
            }
            catch (OperationCanceledException)
            {
                host().SlowEndpointCancelled.TrySetResult(true);
                throw;
            }

            return Results.Ok();
        });
    }
}
