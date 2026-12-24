# Atya API and Microservice Templates

Two `dotnet new` templates in one package, extracted from the [Atya reference applications](https://github.com/AtyaLibraries/Atya/tree/main/reference) and kept equivalent to them by a contract test.

```powershell
dotnet new install Atya.Templates.Api
```

| Template | Command | What you get |
|---|---|---|
| Atya API | `dotnet new atya-api -n MyApp` | An ASP.NET Core 10 minimal API: RFC 9457 errors with 5xx redaction, correlation, request validation as `Result`s, idempotent commands, paging, `/health/live` and `/health/ready`, OpenTelemetry, and a test project |
| Atya microservice | `dotnet new atya-microservice -n MyApp` | A worker service: a periodic poller, an outbox with a relay, an in-process bus for development, an idempotent consumer, `Atya.Http.Client` calls back to an API, validated per-worker options, and a test project |

| Option | Default | Meaning |
|---|---|---|
| `--tests` | `true` | Adds the test project (xUnit v3) |
| `--skip-restore` | `false` | Do not restore after creating |

How to keep an application current after generation: [docs/UPGRADING.md](https://github.com/AtyaLibraries/Atya.Templates.Api/blob/main/docs/UPGRADING.md).

Generated apps reference exact, central package versions (`Directory.Packages.props`) and a pinned SDK (`global.json`); Renovate proposes the bumps. You need the .NET 10 SDK (10.0.404 or later). MIT licence.
