# Atya.Templates.Api

The `atya-api` and `atya-microservice` templates (one package, `Atya.Templates.Api`), extracted from the golden reference applications in [AtyaLibraries/Atya `reference/`](https://github.com/AtyaLibraries/Atya/tree/main/reference) and specified by [`ATYA-API-TEMPLATE.md`](https://github.com/AtyaLibraries/platform) in the platform repository. See `PACKAGE_README.md` for usage.

## How the templates stay equivalent to the reference

The application code and the scenario tests in `templates/` are **not edited by hand**: `eng/Sync-FromReference.ps1` copies them from the reference applications with the project names replaced by the `MyApp` placeholder. CI runs `eng/Sync-FromReference.ps1 -Check` against a checkout of the reference, so a change to the reference that is not synced here fails the build. The microservice's tests run against a stub of the API (`StubOrdersApi`, hand-written) instead of the reference API.

## Validation

`template-smoke-test.ps1` packs the template the way the central publisher does, installs it into a throw-away hive and, for each variant (both templates, with and without tests, and a project name that needs safe-name handling), generates an app, checks that no placeholder is left, restores in **locked mode**, builds with warnings as errors and runs the generated tests. CI runs it on ubuntu and windows.

## Security baseline (ATYA-119, folded into ATYA-079)

The generated API carries the reference API's tests as its acceptance criteria: a 5xx never leaks exception text or secrets and carries a correlation id, health responses are minimal and readiness fails with 503 while liveness stays up, idempotency replays and rejects a different payload, and validation round-trips through the Atya client. The generated workflows pin every action to a commit SHA.

## Release

Tag `v<SemVer>` on `main`, then run the central publisher (`gh workflow run publish.yml --repo AtyaLibraries/publisher -f repository=AtyaLibraries/Atya.Templates.Api -f ref=v<SemVer> -f solution=Atya.Templates.Api.csproj -f package_project=Atya.Templates.Api.csproj`). The package is content only (`symbols: none`).
