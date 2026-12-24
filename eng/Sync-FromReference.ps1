<#
.SYNOPSIS
  Regenerates the template sources that are derived from the golden reference applications (Atya reference/).

.DESCRIPTION
  The API template's application code and tests, and the microservice template's worker code, are copied from
  AtyaLibraries/Atya `reference/` with the project names replaced by the template's `MyApp` placeholder. Nothing in the copied files is
  edited by hand: change the reference, run this script, commit the result. `-Check` regenerates into a temporary folder and fails when
  the committed template differs, which is the contract test that keeps the generated output equivalent to the reference.

.PARAMETER ReferenceRoot
  The `reference` folder of a checkout of AtyaLibraries/Atya.

.PARAMETER Check
  Do not write: compare and fail on any difference.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ReferenceRoot,
    [switch] $Check
)

$ErrorActionPreference = 'Stop'
$ReferenceRoot = (Resolve-Path -LiteralPath $ReferenceRoot).Path
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$target = if ($Check) { Join-Path ([IO.Path]::GetTempPath()) ("atya-templates-api-sync-" + [guid]::NewGuid().ToString('N')) } else { $repoRoot }

function Convert-Text([string] $Text, [string] $Kind) {
    $t = $Text.Replace("`r`n", "`n")
    if ($Kind -eq 'api') {
        $t = $t.Replace('Atya.Reference.Api.Orders', 'MyApp.Orders').Replace('Atya.Reference.Api', 'MyApp')
        $t = $t.Replace('Atya.Reference.Tests', 'MyApp.Tests').Replace('ReferenceApi', 'ApiApp')
    } else {
        $t = $t.Replace('Atya.Reference.Worker', 'MyApp').Replace('Atya.Reference.Tests', 'MyApp.Tests').Replace('ReferenceWorker', 'WorkerApp')
    }
    return $t
}

function Copy-Mapped([string] $Source, [string] $Destination, [string] $Kind) {
    $text = Convert-Text (Get-Content -Raw -LiteralPath (Join-Path $ReferenceRoot $Source)) $Kind
    $path = Join-Path $target $Destination
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    [IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))
}

$api = 'templates/atya-api'
foreach ($file in 'OrderEndpoints.cs', 'ReadinessGate.cs', 'ReferenceApi.cs', 'Program.cs', 'Orders/Order.cs', 'Orders/OrderStore.cs', 'Orders/CreateOrderValidator.cs', 'Orders/OrderRequests.cs') {
    $name = $file.Replace('ReferenceApi', 'ApiApp')
    Copy-Mapped "src/Atya.Reference.Api/$file" "$api/MyApp/$name" 'api'
}
Copy-Mapped 'src/Atya.Reference.Api/Atya.Reference.Api.csproj' "$api/MyApp/MyApp.csproj" 'api'
Copy-Mapped 'tests/Atya.Reference.Tests/ApiScenarios.cs' "$api/MyApp.Tests/ApiScenarios.cs" 'api'
foreach ($file in 'Capture.cs', 'Polling.cs', 'TestApi.cs', 'TestEndpoints.cs') {
    Copy-Mapped "tests/Atya.Reference.Tests/Support/$file" "$api/MyApp.Tests/Support/$file" 'api'
}

$service = 'templates/atya-microservice'
foreach ($file in 'OrderContracts.cs', 'OrdersApiClient.cs', 'OrderWorkers.cs', 'ReferenceWorker.cs', 'Program.cs') {
    $name = $file.Replace('ReferenceWorker', 'WorkerApp')
    Copy-Mapped "src/Atya.Reference.Worker/$file" "$service/MyApp/$name" 'worker'
}
Copy-Mapped 'src/Atya.Reference.Worker/Atya.Reference.Worker.csproj' "$service/MyApp/MyApp.csproj" 'worker'
Copy-Mapped 'tests/Atya.Reference.Tests/Support/Capture.cs' "$service/MyApp.Tests/Support/Capture.cs" 'worker'
Copy-Mapped 'tests/Atya.Reference.Tests/Support/Polling.cs' "$service/MyApp.Tests/Support/Polling.cs" 'worker'

# The central package versions: the template pins exactly what the reference applications are verified against.
$props = Get-Content -Raw -LiteralPath (Join-Path $ReferenceRoot 'Directory.Packages.props')
foreach ($destination in "$api/Directory.Packages.props", "$service/Directory.Packages.props") {
    $path = Join-Path $target $destination
    New-Item -ItemType Directory -Force -Path (Split-Path $path) | Out-Null
    $text = $props.Replace("`r`n", "`n")
    $text = [regex]::Replace($text, '(?s)\s*<!-- Candidate leg only.*?-->\s*<Import Project="Directory.Packages.Candidate.props"[^>]*/>', '')
    $text = [regex]::Replace($text, '(?s)<!--\s*The adopter view:.*?-->', '<!-- Exact package versions, verified together by the Atya reference applications. Renovate proposes the bumps. -->')
    [IO.File]::WriteAllText($path, $text, [Text.UTF8Encoding]::new($false))
}

if ($Check) {
    $differences = @()
    foreach ($file in Get-ChildItem -Path $target -Recurse -File) {
        $relative = [IO.Path]::GetRelativePath($target, $file.FullName)
        $committed = Join-Path $repoRoot $relative
        if (-not (Test-Path -LiteralPath $committed)) { $differences += "missing: $relative"; continue }
        $a = (Get-Content -Raw -LiteralPath $file.FullName).Replace("`r`n", "`n")
        $b = (Get-Content -Raw -LiteralPath $committed).Replace("`r`n", "`n")
        if ($a -cne $b) { $differences += "different: $relative" }
    }
    Remove-Item -Recurse -Force $target
    if ($differences.Count -gt 0) { $differences | ForEach-Object { Write-Host $_ }; throw 'The template differs from the reference applications. Run eng/Sync-FromReference.ps1.' }
    Write-Host 'The template matches the reference applications.'
}
else { Write-Host 'Synced from the reference applications.' }
