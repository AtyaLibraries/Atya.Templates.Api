# MyApp

A .NET 10 worker service on the published Atya packages, created with `dotnet new atya-microservice`. It is the Atya reference "Fulfilment" worker: read `MyApp/WorkerApp.cs` first.

```powershell
dotnet run --project MyApp
dotnet test
```

- A periodic poller (`OrderPollerService`) reads work from an API through `Atya.Http.Client` and enqueues it in the outbox; a second periodic service (`OutboxRelayService`) runs the relay, one scope per pass, into the in-process development bus; the consumer deduplicates on the message id and calls the API back with it as the idempotency key.
- Set `Worker:ApiBaseAddress` to the API's address. The in-memory outbox, bus and idempotency store are single-process development implementations: replace the bus with a real transport and the stores with durable ones before production.
- A downstream failure is a failure `Result`, logged and retried on the next tick; a poison message ends as `Failed` after `MaxAttempts` and the worker stays healthy. Per-worker options are validated when the host starts.
- `MyApp.Tests` holds the worker scenarios of the reference application against a stub of the API (`StubOrdersApi`): end to end, duplicate delivery, a poison message, lifecycle and a failing downstream.
- Package versions are pinned centrally in `Directory.Packages.props` and restored in locked mode (`packages.lock.json`); the SDK is pinned in `global.json`.
