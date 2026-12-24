# MyApp

An ASP.NET Core 10 minimal API on the published Atya packages, created with `dotnet new atya-api`. It is the Atya reference "Orders" API: read `MyApp/ApiApp.cs` first, which fixes the composition order (observability and OpenTelemetry, web middleware with ProblemDetails, validation, idempotency, health), then `MyApp/OrderEndpoints.cs`.

```powershell
dotnet run --project MyApp
dotnet test
```

- `POST /orders` (needs an `Idempotency-Key` header), `GET /orders`, `GET /orders/{id}`, `POST /orders/{id}/fulfil`, `/health/live`, `/health/ready`.
- Errors are RFC 9457 ProblemDetails; a 5xx never carries exception text, and every response carries a correlation id.
- The in-memory order store and idempotency store are single-process samples: replace them with your own store before production.
- `MyApp.Tests` holds the scenarios of the reference API (idempotency, validation round trips through `Atya.Http.Client`, 5xx secrecy, not found, cancellation, health, correlation). The test host adds the failure-provoking endpoints through the `configurePipeline` hook of `ApiApp.Create`; the application itself never ships them.
- Package versions are pinned centrally in `Directory.Packages.props` and restored in locked mode (`packages.lock.json`); the SDK is pinned in `global.json`.
