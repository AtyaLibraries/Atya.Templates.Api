#!/usr/bin/env pwsh
<#
.SYNOPSIS
  Packs the template package the way the central publisher does, installs it into a throw-away hive, generates every variant and
  checks it: names and placeholders, a locked restore, a build with warnings as errors and the generated tests.
.PARAMETER ValidateOnly
  Packs and generates, checks files and names, but restores nothing.
.PARAMETER ReferenceRoot
  A `reference` folder of a checkout of AtyaLibraries/Atya. When given, also runs the equivalence check (eng/Sync-FromReference.ps1 -Check).
#>
[CmdletBinding()]
param(
    [switch] $ValidateOnly,
    [string] $ReferenceRoot,
    [switch] $KeepOutput
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$root = $PSScriptRoot
$scratch = Join-Path ([IO.Path]::GetTempPath()) "atya-templates-api-smoke-$([guid]::NewGuid().ToString('N').Substring(0, 8))"
$hive = Join-Path $scratch 'hive'
$packages = Join-Path $scratch 'pack'

function Invoke-Dotnet {
    & dotnet @args | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "dotnet $($args -join ' ') failed with exit code $LASTEXITCODE." }
}

function Assert-True([bool] $Condition, [string] $Message) {
    if (-not $Condition) { throw $Message }
}

try {
    if ($ReferenceRoot) {
        & (Join-Path $root 'eng/Sync-FromReference.ps1') -ReferenceRoot $ReferenceRoot -Check
        if (-not $?) { throw 'The equivalence check failed.' }
    }

    Invoke-Dotnet pack (Join-Path $root 'Atya.Templates.Api.csproj') --configuration Release --output $packages
    $package = Get-ChildItem -Path $packages -Filter 'Atya.Templates.Api.*.nupkg' | Select-Object -First 1
    Assert-True ($null -ne $package) 'The template package was not produced.'

    # A content-only package: no assemblies.
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($package.FullName)
    try {
        $binaries = @($zip.Entries | Where-Object { $_.FullName -match '\.(dll|exe|so|dylib)$' } | ForEach-Object { $_.FullName })
        Assert-True ($binaries.Count -eq 0) "The package must be content only, found: $($binaries -join ', ')"
    }
    finally { $zip.Dispose() }

    Invoke-Dotnet new install $package.FullName --debug:custom-hive $hive

    $variants = @(
        @{ Template = 'atya-api'; Name = 'Orders.Api'; Tests = $true },
        @{ Template = 'atya-api'; Name = 'Plain-Api'; Tests = $false },
        @{ Template = 'atya-microservice'; Name = 'Orders.Worker'; Tests = $true },
        @{ Template = 'atya-microservice'; Name = 'Plain-Worker'; Tests = $false }
    )

    foreach ($variant in $variants) {
        $safe = $variant.Name -replace '-', '_'
        $output = Join-Path $scratch "apps/$($variant.Name)"
        Write-Host "::group::$($variant.Template) $($variant.Name) (tests=$($variant.Tests))"
        Invoke-Dotnet new $variant.Template --name $variant.Name --output $output --tests "$($variant.Tests)".ToLowerInvariant() --skip-restore --no-update-check --debug:custom-hive $hive

        # No placeholder is left, in file names or in file contents.
        $files = @(Get-ChildItem -Path $output -Recurse -File)
        Assert-True (@($files | Where-Object { $_.FullName.Substring($output.Length) -match 'MyApp' }).Count -eq 0) 'A file or folder name still contains the placeholder MyApp.'
        Assert-True (@($files | Where-Object { (Get-Content -Raw -LiteralPath $_.FullName) -match 'MyApp' }).Count -eq 0) 'A file still contains the placeholder MyApp.'
        Assert-True (Test-Path (Join-Path $output "$safe/$safe.csproj")) "Missing $safe/$safe.csproj."
        Assert-True ((Test-Path (Join-Path $output "$safe.Tests/$safe.Tests.csproj")) -eq $variant.Tests) 'The test project does not match --tests.'
        Assert-True (Test-Path (Join-Path $output '.github/workflows/ci.yml')) 'The generated workflow is missing.'

        # Every action in the generated workflow is pinned to a commit.
        $unpinned = @(Select-String -Path (Join-Path $output '.github/workflows/*.yml') -Pattern '^\s*-?\s*uses:\s*(\S+)' |
            Where-Object { $_.Matches[0].Groups[1].Value -notmatch '@[0-9a-f]{40}$' })
        Assert-True ($unpinned.Count -eq 0) 'A generated workflow uses an action that is not pinned to a commit SHA.'

        if (-not $ValidateOnly) {
            # The SDK pin in global.json is the one CI uses; a runner with a newer feature band satisfies it through rollForward.
            Push-Location $output
            try {
                $solution = "$safe.slnx"
                Invoke-Dotnet restore $solution --locked-mode
                Invoke-Dotnet build $solution --configuration Release --no-restore
                if ($variant.Tests) { Invoke-Dotnet test $solution --configuration Release --no-build }
            }
            finally { Pop-Location }
        }

        Write-Host '::endgroup::'
    }

    Write-Host 'All template variants passed.'
}
finally {
    if (-not $KeepOutput -and (Test-Path $scratch)) { Remove-Item -Recurse -Force $scratch -ErrorAction SilentlyContinue }
}
