# Upgrading a generated application

A template is a starting point, not a dependency. Once `dotnet new atya-api` or `dotnet new atya-microservice` has run, the code is yours and nothing in it is linked back to the template package. There are two separate things to keep current: the **packages** your application uses, and the **shape** of the template (new conventions, new tests).

## 1. Packages (the common case)

Your application pins every Atya and third-party package in `Directory.Packages.props` and restores in locked mode.

1. Let Renovate (or `dotnet list package --outdated`) propose a bump in `Directory.Packages.props`.
2. Regenerate the lock files with `dotnet restore --force-evaluate`, review the `packages.lock.json` diff and commit it.
3. Build with warnings as errors and run the tests. The generated scenarios (idempotency, validation round trip, 5xx secrecy, health, correlation, worker retries) are the compatibility check for an Atya package upgrade.
4. Read the changelog of each Atya package you bumped. A major version is a breaking change by the fleet's SemVer rules.

The SDK is pinned in `global.json`; bump it deliberately and let `rollForward` accept newer patch bands.

## 2. The template itself

The template version that created your project is not written into it, so record it yourself when you generate (for example in your first commit message). To see what a newer template changed:

```powershell
dotnet new update            # or: dotnet new install Atya.Templates.Api::<version>
dotnet new atya-api -n <YourName> -o ../fresh
git diff --no-index <your-repo> ../fresh
```

Generate with **the same project name**, so renames do not drown the diff, then take over the changes you want by hand. Do not expect a mechanical merge: you will have changed the files.

`CHANGELOG.md` in this repository lists, for each template release, the files and behaviours that changed. The generated application is kept equivalent to the Atya reference applications (`reference/` in `AtyaLibraries/Atya`), whose scenario tests are the specification.

## 3. What the template never does

It never rewrites your project, never phones home, and never changes the pins of an application that already exists.
