# Put the unchanged WinUI app in app/ and create an SDK apphost for the C# launcher.
# No runtime installation, elevation, remote publication or private-source export.
param([string]$OutputDirectory = 'artifacts/app/win-x64')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath((Join-Path $root $OutputDirectory)).TrimEnd('\')
$artifactRoot = [IO.Path]::GetFullPath((Join-Path $root 'artifacts')) + '\'
if (-not $output.StartsWith($artifactRoot, [StringComparison]::OrdinalIgnoreCase)) { throw 'Output must stay within artifacts.' }
$ancestor = $output
while ($ancestor -ne $root) {
    if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Linked output/ancestor' }
    $ancestor = Split-Path $ancestor -Parent
}
$inner = Join-Path $output 'app'
$alreadyLaidOut = Test-Path -LiteralPath $inner -PathType Container
$app = if ($alreadyLaidOut) { $inner } else { $output }
if (-not (Test-Path -LiteralPath (Join-Path $app 'DiskScope.App.dll'))) { throw 'Publish the application first.' }
if (Get-Process DiskScope.App -ErrorAction SilentlyContinue | Where-Object { $_.Path.StartsWith($output + '\', [StringComparison]::OrdinalIgnoreCase) }) { throw 'Close this published app before arranging its files.' }
foreach ($entry in Get-ChildItem -LiteralPath $app -Recurse -Force) {
    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked application entry' }
}
& (Join-Path $PSScriptRoot 'dotnet.ps1') build (Join-Path $root 'src/DiskScope.Launcher/DiskScope.Launcher.csproj') -c Release '-p:RestoreLockedMode=true'
if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
$launcher = Join-Path $root 'src/DiskScope.Launcher/bin/Release/net10.0/win-x64'
$runtime = (Get-Content -LiteralPath (Join-Path $app 'DiskScope.App.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks[0].version
$launcherRuntime = (Get-Content -LiteralPath (Join-Path $launcher 'DiskScope.Launcher.runtimeconfig.json') -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks[0].version
if ($runtime -ne $launcherRuntime) { throw 'Launcher must use the exact bundled runtime.' }
# Use the SDK that tools/dotnet.ps1 actually selects (system or per-user install;
# global.json and its patch roll-forward apply from the project root).
Push-Location $root
try {
    $sdkVersion = (& (Join-Path $PSScriptRoot 'dotnet.ps1') --version | Select-Object -Last 1).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'SDK selection failed.' }
    $sdkList = @(& (Join-Path $PSScriptRoot 'dotnet.ps1') --list-sdks)
    if ($LASTEXITCODE -ne 0) { throw 'SDK listing failed.' }
} finally { Pop-Location }
$sdkLine = @($sdkList | Where-Object { $_.StartsWith("$sdkVersion [") -and $_.EndsWith(']') })
if ($sdkLine.Count -ne 1) { throw "Selected SDK $sdkVersion is not listed by its dotnet host." }
$sdkRoot = Split-Path ($sdkLine[0].Substring($sdkVersion.Length + 2).TrimEnd(']')) -Parent
$model = Join-Path $sdkRoot "sdk/$sdkVersion/Microsoft.NET.HostModel.dll"
if (-not (Test-Path -LiteralPath $model -PathType Leaf)) { throw "HostModel not found in SDK $sdkVersion." }
# The apphost pack for the bundled runtime lives in the SDK packs folder or, when the SDK
# does not carry that patch, in the NuGet cache that restore filled.
$nugetRoot = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $env:USERPROFILE '.nuget/packages' }
$template = @(
    (Join-Path $sdkRoot "packs/Microsoft.NETCore.App.Host.win-x64/$runtime/runtimes/win-x64/native/apphost.exe"),
    (Join-Path $nugetRoot "microsoft.netcore.app.host.win-x64/$runtime/runtimes/win-x64/native/apphost.exe")
) | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
if (-not $template) { throw "apphost for runtime $runtime not found. Restore the solution first." }
[Reflection.Assembly]::LoadFrom($model) | Out-Null
$search = New-Object 'Microsoft.NET.HostModel.AppHost.HostWriter+DotNetSearchOptions'
# AppLocal is relative to the bound managed assembly (app/), not this root EXE.
# Restrict runtime resolution to the bundled files; never prompt for a global install.
$search.Location = [Microsoft.NET.HostModel.AppHost.HostWriter+DotNetSearchOptions+SearchLocation]::AppLocal
$hostOutput = Join-Path $launcher 'DiskScope.Portable.exe'
[Microsoft.NET.HostModel.AppHost.HostWriter]::CreateAppHost($template, $hostOutput,
    'app/DiskScope.Launcher.dll', $true, (Join-Path $launcher 'DiskScope.Launcher.dll'), $false, $false, $search)
if (-not $alreadyLaidOut) {
    # Every resolved move destination stays within this verified output tree.
    $entries = @(Get-ChildItem -LiteralPath $output -Force)
    New-Item -ItemType Directory -Path $inner | Out-Null
    foreach ($entry in $entries) {
        $destination = [IO.Path]::GetFullPath((Join-Path $inner $entry.Name))
        if (-not $destination.StartsWith($inner + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Move escaped app directory.' }
        Move-Item -LiteralPath $entry.FullName -Destination $destination
    }
}
foreach ($name in @('DiskScope.Launcher.dll','DiskScope.Launcher.deps.json','DiskScope.Launcher.runtimeconfig.json')) {
    Copy-Item -LiteralPath (Join-Path $launcher $name) -Destination (Join-Path $inner $name)
}
Copy-Item -LiteralPath $hostOutput -Destination (Join-Path $output 'DiskScope.App.exe')
Write-Output "Portable entry point: $output\DiskScope.App.exe"
Write-Output "Runtime and original application: $inner"
