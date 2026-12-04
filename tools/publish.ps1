# Build the local self-contained application. Does not publish to a remote service.
# Restore the locked solution first. Existing generated output can be refreshed.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
Push-Location $root
try {
    # Keep the WinUI executable and resources together below the portable launcher.
    $outputRelative = 'artifacts/app/win-x64'
    if (Test-Path -LiteralPath (Join-Path $root "$outputRelative/app") -PathType Container) { $outputRelative += '/app' }
    & (Join-Path $PSScriptRoot 'dotnet.ps1') publish src/DiskScope.App/DiskScope.App.csproj -c Release --no-restore -o $outputRelative "-p:OutputPath=../../$outputRelative/" '-p:EnableUiVerification=false' '-p:DebugType=None' '-p:DebugSymbols=false'
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    & (Join-Path $PSScriptRoot 'collect-licenses.ps1')
    $output = Join-Path $root $outputRelative
    foreach ($name in @('LICENSE', 'BINARY-TERMS.txt', 'THIRD-PARTY-NOTICES.md')) { Copy-Item -LiteralPath (Join-Path $root $name) -Destination $output }
    Copy-Item -LiteralPath (Join-Path $root 'licenses') -Destination $output -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $root 'docs/portable-readme.txt') -Destination (Join-Path $output 'README.txt')
    & (Join-Path $PSScriptRoot 'layout-portable.ps1')
    Write-Output "Local build: $output"
} finally { Pop-Location }
