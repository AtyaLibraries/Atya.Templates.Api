# Changelog

## 0.1.0 (unreleased)

First version (published as `0.1.0-preview.1`). Upgrading: see `docs/UPGRADING.md`.

- `dotnet new atya-api`: the reference Orders API (composition order, ProblemDetails with 5xx redaction, correlation, validation, idempotency, paging, health, OpenTelemetry) and its test project.
- `dotnet new atya-microservice`: the reference Fulfilment worker (poller, outbox and relay, in-process bus, idempotent consumer, `Atya.Http.Client`) and its test project.
- Exact package versions in `Directory.Packages.props`, locked restore, pinned SDK, SHA-pinned generated workflows.
