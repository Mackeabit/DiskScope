# Select the pinned SDK without changing global PATH or installing software.
# Usage: .\tools\dotnet.ps1 --info
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$required = (Get-Content -LiteralPath (Join-Path $projectRoot 'global.json') -Raw | ConvertFrom-Json).sdk.version
$requiredVersion = [version]$required
$candidates = @()
$systemDotnet = Get-Command dotnet -ErrorAction SilentlyContinue
if ($systemDotnet) { $candidates += $systemDotnet.Source }
$candidates += (Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet-diskscope/dotnet.exe')
$candidates += (Join-Path $env:USERPROFILE '.dotnet/dotnet.exe')
$selected = $null
foreach ($candidate in ($candidates | Select-Object -Unique)) {
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) { continue }
    $sdks = & $candidate --list-sdks 2>$null
    $compatible = @($sdks | Where-Object {
        if ($_ -notmatch '^(\d+\.\d+\.\d+)\s') { return $false }
        $installed = [version]$Matches[1]
        return $installed.Major -eq $requiredVersion.Major -and
            $installed.Minor -eq $requiredVersion.Minor -and
            [math]::Floor($installed.Build / 100) -eq [math]::Floor($requiredVersion.Build / 100) -and
            $installed -ge $requiredVersion
    })
    if ($LASTEXITCODE -eq 0 -and $compatible.Count -gt 0) {
        $selected = $candidate
        break
    }
}
if (-not $selected) { throw "Required .NET SDK $required not found. See docs/BUILDING.md. No installation was attempted." }
$names = @('DOTNET_ROOT','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_SKIP_FIRST_TIME_EXPERIENCE','DOTNET_GENERATE_ASPNET_CERTIFICATE')
$prior = @{}
foreach ($name in $names) { $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$exitCode = 1
try {
    $env:DOTNET_ROOT = Split-Path $selected -Parent
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
    $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
    & $selected @args
    $exitCode = $LASTEXITCODE
} finally {
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $prior[$name], 'Process') }
}
exit $exitCode
