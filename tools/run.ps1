param([string]$Path)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path $PSScriptRoot -Parent
$appDirectory = Join-Path $projectRoot 'artifacts/app/win-x64'
$executable = Join-Path $appDirectory 'DiskScope.App.exe'
if (-not (Test-Path -LiteralPath $executable -PathType Leaf)) {
    throw 'Build the local app folder first: .\tools\publish.ps1'
}
# The application is interactive. No elevation, registration or runtime installation.
if ($Path) {
    if ($Path.Contains('"')) { throw 'A folder path cannot contain a quotation mark.' }
    # Backslashes before the closing native-command-line quote must be doubled.
    # This also preserves a drive root such as C:\.
    $quotedPath = '"' + ($Path -replace '(\\+)$', '$1$1') + '"'
    Start-Process -FilePath $executable -WorkingDirectory $appDirectory -ArgumentList @('--path', $quotedPath) -WindowStyle Normal
} else {
    Start-Process -FilePath $executable -WorkingDirectory $appDirectory -WindowStyle Normal
}
