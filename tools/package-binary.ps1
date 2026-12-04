# Package the verified portable layout. Local files only; no remote publication.
param([string]$ArchivePath = 'artifacts/DiskScope-1.0.0-win-x64.zip')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$application = Join-Path $root 'artifacts/app/win-x64'
$archive = [IO.Path]::GetFullPath((Join-Path $root $ArchivePath))
if (-not $archive.StartsWith((Join-Path $root 'artifacts') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Archive must stay within artifacts.' }
if (Test-Path -LiteralPath $archive) { throw 'Use a new archive path, verify it, then replace the previous ZIP explicitly.' }
$top = @(Get-ChildItem -LiteralPath $application -Force)
if ($top.Count -ne 2 -or -not (Test-Path -LiteralPath (Join-Path $application 'DiskScope.App.exe') -PathType Leaf) -or -not (Test-Path -LiteralPath (Join-Path $application 'app') -PathType Container)) { throw 'Expected portable EXE and app/ only.' }
foreach ($entry in Get-ChildItem -LiteralPath $application -Recurse -Force) {
    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked application entry' }
    if (-not $entry.PSIsContainer -and $entry.Extension -in @('.cs','.xaml','.csproj','.pdb','.sln','.slnx','.ps1')) { throw 'Source/debug/build files must not be distributed.' }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($application, $archive, [IO.Compression.CompressionLevel]::Optimal, $false)
Get-FileHash -LiteralPath $archive -Algorithm SHA256
