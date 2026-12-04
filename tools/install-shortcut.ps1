# Create a per-user Start Menu shortcut to this checkout's published application.
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$application = Join-Path $root 'artifacts/app/win-x64/DiskScope.App.exe'
if (-not (Test-Path -LiteralPath $application -PathType Leaf)) { throw 'Run tools/publish.ps1 first.' }
$shortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'DiskScope.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
if ((Test-Path -LiteralPath $shortcutPath) -and $shortcut.TargetPath -ne $application) {
    throw 'A DiskScope shortcut already points to a different installation. It was not changed.'
}
$shortcut.TargetPath = $application
$shortcut.WorkingDirectory = Split-Path $application -Parent
$shortcut.IconLocation = $application + ',0'
$shortcut.Description = 'DiskScope — 읽기 전용 저장 공간 탐색기'
$shortcut.Save()
Write-Output "Start Menu shortcut: $shortcutPath"
