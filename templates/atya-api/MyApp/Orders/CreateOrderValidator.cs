using Atya.Errors.Validation.Abstractions;
using Atya.Errors.Validation.Extensions;
using Atya.Errors.Validation.Models;

namespace MyApp.Orders;

/// <summary>Request validation as failure Results (Atya.Errors.Validation).</summary>
public sealed class CreateOrderValidator : IValidator<CreateOrderRequest>
{
    public const int MaxQuantity = 1000;

    public ValueTask<ValidationResult> ValidateAsync(CreateOrderRequest instance, CancellationToken cancellationToken = default)
    {
        var failures = new List<ValidationFailure>();

        if (string.IsNullOrWhiteSpace(instance.Customer))
        {
            failures.Add(ValidationFailureFactory.Required("customer"));
        }

        if (string.IsNullOrWhiteSpace(instance.Sku))
        {
            failures.Add(ValidationFailureFactory.Required("sku"));
        }

        if (instance.Quantity is < 1 or > MaxQuantity)
        {
            failures.Add(ValidationFailureFactory.OutOfRange("quantity", $"Quantity must be between 1 and {MaxQuantity}."));
        }

        return ValueTask.FromResult(failures.Count == 0 ? ValidationResult.Success : ValidationResult.FromFailures(failures));
    }
}
