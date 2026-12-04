# Collect notices from the exact restored dependency graph. No restore or download.
param([switch]$NoticesOnly)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$destination = Join-Path $root 'licenses'
if ($NoticesOnly) {
    # Refresh prose from the saved graph without recreating deleted build caches.
    $inventory = @(Get-Content -LiteralPath (Join-Path $destination 'inventory.json') -Raw | ConvertFrom-Json)
} else {
    $assetsFile = Join-Path $root 'src/DiskScope.App/obj/project.assets.json'
    if (-not (Test-Path -LiteralPath $assetsFile)) { throw 'Restore the pinned project before collecting licenses.' }
    $assets = Get-Content -LiteralPath $assetsFile -Raw | ConvertFrom-Json
    $packages = @($assets.libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'package' } | ForEach-Object Name)
    foreach ($framework in $assets.project.frameworks.PSObject.Properties.Value) {
        foreach ($download in $framework.downloadDependencies) {
            if ($download.name -in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.Windows.SDK.NET.Ref')) {
                $version = ($download.version.Trim('[', ']') -split ',')[0].Trim()
                $packages += $download.name + '/' + $version
            }
        }
    }
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    $inventory = @()
    foreach ($package in ($packages | Sort-Object -Unique)) {
        $id, $version = $package -split '/', 2
        $packageDirectory = $null
        foreach ($cache in $assets.packageFolders.PSObject.Properties.Name) {
            $candidate = Join-Path $cache ($package.ToLowerInvariant())
            if (Test-Path -LiteralPath $candidate -PathType Container) { $packageDirectory = $candidate; break }
        }
        if ($null -eq $packageDirectory) { throw "Missing restored package: $package" }
        $nuspec = Get-ChildItem -LiteralPath $packageDirectory -Filter '*.nuspec' -File | Select-Object -First 1
        [xml]$metadata = Get-Content -LiteralPath $nuspec.FullName -Raw
        $license = $metadata.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='license']")
        $licenseUrl = $metadata.SelectSingleNode("//*[local-name()='metadata']/*[local-name()='licenseUrl']")
        $noticeFiles = @(Get-ChildItem -LiteralPath $packageDirectory -Recurse -File | Where-Object {
            $_.Name -match '^(license|licence|notice|third.party.notices)' -and $_.Extension -in @('', '.txt', '.md', '.rtf')
        })
        if ($license -and $license.type -eq 'file') {
            $declared = Join-Path $packageDirectory $license.InnerText
            if (Test-Path -LiteralPath $declared -PathType Leaf) { $noticeFiles += Get-Item -LiteralPath $declared }
        }
        $copied = @()
        foreach ($file in ($noticeFiles | Sort-Object FullName -Unique)) {
            $relative = [IO.Path]::GetRelativePath($packageDirectory, $file.FullName)
            $target = Join-Path $destination ($package + '/' + $relative)
            New-Item -ItemType Directory -Path (Split-Path $target -Parent) -Force | Out-Null
            Copy-Item -LiteralPath $file.FullName -Destination $target
            $copied += ($package + '/' + $relative.Replace('\', '/'))
        }
        if (-not $license -and -not $licenseUrl -and $copied.Count -eq 0) { throw "No license metadata/notices found: $package" }
        $inventory += [pscustomobject]@{ package = $id; version = $version; licenseType = $(if ($license) { $license.type } else { 'legacy-url' });
            license = $(if ($license) { $license.InnerText } else { $licenseUrl.InnerText }); notices = $copied }
    }
    $inventory | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $destination 'inventory.json') -Encoding utf8
}
$win2d = @($inventory | Where-Object package -eq 'Microsoft.Graphics.Win2D')
if ($win2d.Count -ne 1 -or $win2d[0].version -ne '1.4.0') { throw 'The Win2D binary license review covers version 1.4.0 only.' }
$reviewDirectory = Join-Path $destination 'Microsoft.Graphics.Win2D/1.4.0'
$provenance = Get-Content -LiteralPath (Join-Path $reviewDirectory 'provenance.json') -Raw | ConvertFrom-Json
if ($provenance.version -ne $win2d[0].version -or $provenance.declaredLicenseUrl -ne $win2d[0].license) {
    throw 'Win2D license provenance does not match the package inventory.'
}
foreach ($name in @('LICENSE.html', 'LICENSE.txt')) {
    $record = @($provenance.files | Where-Object path -eq $name)
    if ($record.Count -ne 1 -or (Get-FileHash -LiteralPath (Join-Path $reviewDirectory $name) -Algorithm SHA256).Hash -ne $record[0].sha256) {
        throw "Win2D license evidence changed: $name"
    }
}
foreach ($item in $inventory) {
    foreach ($notice in $item.notices) {
        if (-not (Test-Path -LiteralPath (Join-Path $destination $notice) -PathType Leaf)) { throw "Missing package notice: $notice" }
    }
}
$lines = @(
    '# Third-party components', '',
    'The MIT license in LICENSE applies to original DiskScope code and artwork. Third-party components retain their own terms; they are not relicensed under the DiskScope license.', '',
    'Windows App SDK and signed Win2D NuGet binaries use Microsoft Software License Terms. Their upstream source MIT licenses do not replace the binary terms. Object-code redistribution with DiskScope is permitted subject to the full component terms, including downstream protections and publisher obligations. See [binary terms](BINARY-TERMS.txt) and the [review and provenance](licenses/SUPPLEMENTAL.md).', '',
    'This inventory includes build-time dependencies as well as runtime components. Some listed components are not used or copied into the application. No inference of runtime feature use should be made from a transitive package name.', '',
    '| Component | Version | Package-declared license / notices |',
    '| --- | --- | --- |'
)
foreach ($item in $inventory) {
    $links = @($item.notices | ForEach-Object { '[text](licenses/' + $_ + ')' }) -join ', '
    if ($item.package -eq 'Microsoft.Graphics.Win2D') {
        $links = '[archived Microsoft EULA](licenses/Microsoft.Graphics.Win2D/1.4.0/LICENSE.html), [readable text](licenses/Microsoft.Graphics.Win2D/1.4.0/LICENSE.txt), [provenance](licenses/Microsoft.Graphics.Win2D/1.4.0/provenance.json)'
    }
    $lines += '| ' + $item.package + ' | ' + $item.version + ' | ' + $item.license + ' · ' + $links + ' |'
}
$lines += @('', '## Bundled font', '',
    'Pretendard Variable 1.3.9, copyright (c) 2021 Kil Hyung-jin, is bundled unmodified under the [SIL Open Font License 1.1](licenses/Pretendard/1.3.9/OFL.txt). The Reserved Font Name is Pretendard. The font retains its own license and is not relicensed under MIT. [Tagged source](https://github.com/orioncactus/pretendard/tree/v1.3.9) · [file provenance](licenses/Pretendard/1.3.9/provenance.json).', '',
    'Win2D 1.4.0 declares a legacy Microsoft EULA URL and requires license acceptance; the package does not embed the terms. The original Microsoft document was recovered from an archived capture of that exact URL. The package-declared metadata above is retained unchanged. The archived terms are supplemental evidence, not a license file extracted from the package. See [provenance and conditions](licenses/SUPPLEMENTAL.md).', '',
    'Generated by tools/collect-licenses.ps1 from the exact restored package inventory; -NoticesOnly refreshes this document from the saved inventory without restore or download. Local cache paths and package download metadata are intentionally omitted.')
$lines | Set-Content -LiteralPath (Join-Path $root 'THIRD-PARTY-NOTICES.md') -Encoding utf8
Write-Output "Verified notices for $($inventory.Count) exact package versions."
