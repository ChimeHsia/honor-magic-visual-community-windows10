#requires -Version 7.0
<#
.SYNOPSIS
PowerShell equivalent of tools/bootstrap_dotnet.py: fetch the pinned Microsoft SDK into this project only.
.DESCRIPTION
Exists because this project must stay buildable on machines without a working Python install.
Downloads the same pinned archive, verifies SHA-512 before extracting, and writes the same
tools/dotnet.lock.json receipt so both entry points are interchangeable.
#>
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')).TrimEnd('\', '/')
$version = '10.0.402'
$metadataUrl = 'https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json'
$metadata = Invoke-RestMethod -Uri $metadataUrl -TimeoutSec 60
$sdk = $metadata.releases | ForEach-Object { if ($_.sdks) { $_.sdks } elseif ($_.sdk) { $_.sdk } } |
    Where-Object { $_.version -eq $version } | Select-Object -First 1
if (-not $sdk) { throw "SDK $version not found in release metadata." }
$asset = $sdk.files | Where-Object { $_.rid -eq 'win-x64' -and $_.name -like '*.zip' } | Select-Object -First 1
if (-not $asset) { throw "No win-x64 zip asset for SDK $version." }
$downloads = Join-Path $root 'tools/downloads'
[void][IO.Directory]::CreateDirectory($downloads)
$destination = Join-Path $downloads ([IO.Path]::GetFileName([string]$asset.url))
$part = $destination + '.part'
if (-not (Test-Path -LiteralPath $destination)) {
    $started = [Diagnostics.Stopwatch]::StartNew()
    & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -Command @"
`$ProgressPreference='SilentlyContinue'
Invoke-WebRequest -Uri '$($asset.url)' -OutFile '$part' -TimeoutSec 1800
"@
    if ($LASTEXITCODE -ne 0) { throw 'SDK download failed.' }
    $hash = (Get-FileHash -LiteralPath $part -Algorithm SHA512).Hash.ToLowerInvariant()
    if ($hash -ne ([string]$asset.hash).ToLowerInvariant()) { throw 'SDK SHA-512 mismatch; partial archive retained, never extracted.' }
    Move-Item -LiteralPath $part -Destination $destination -Force
    Write-Output ('SDK download {0:N1} MiB in {1:N0}s' -f ((Get-Item $destination).Length / 1MB), $started.Elapsed.TotalSeconds)
}
$digest = (Get-FileHash -LiteralPath $destination -Algorithm SHA512).Hash.ToLowerInvariant()
if ($digest -ne ([string]$asset.hash).ToLowerInvariant()) { throw 'SDK SHA-512 mismatch.' }
$sdkRoot = Join-Path $root 'tools/dotnet'
[void][IO.Directory]::CreateDirectory($sdkRoot)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($destination)
try {
    foreach ($entry in $archive.Entries) {
        $target = [IO.Path]::GetFullPath((Join-Path $sdkRoot $entry.FullName))
        if (-not $target.StartsWith([IO.Path]::GetFullPath($sdkRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Archive path escapes SDK directory.'
        }
    }
} finally { $archive.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory($destination, $sdkRoot, $true)
$receipt = [ordered]@{
    sdk = $version; url = [string]$asset.url; sha512 = $digest
    bytes = (Get-Item -LiteralPath $destination).Length; metadata_url = $metadataUrl
    installation = $sdkRoot; scope = 'project only'; bootstrap = 'tools/bootstrap_dotnet.ps1'
}
$receipt | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $root 'tools/dotnet.lock.json') -Encoding UTF8
$receipt | ConvertTo-Json -Depth 4
