#requires -Version 7.0
[CmdletBinding()]
param(
    [ValidateSet('All','BuildPreview','Wired','Tests')][string]$Stage='All',
    [string]$Dotnet='D:/File/User/code/honor-magic-visual-community-windows10/tools/dotnet/dotnet.exe',
    [string]$TransitionFramesDirectory='D:/File/User/code/honor-magic-visual-community-windows10/artifacts/transition-frames-hd'
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$env:NUGET_SCRATCH=Join-Path $root 'artifacts/nuget-scratch'
[void][IO.Directory]::CreateDirectory($env:NUGET_SCRATCH)
$project=Join-Path $root 'src/MagicCommunity/MagicCommunity.csproj'
$dll=Join-Path $root 'src/MagicCommunity/bin/Debug/net10.0-windows/MagicCommunity.dll'
$reports=Join-Path $root 'artifacts/glass-wired-validation'
[void][IO.Directory]::CreateDirectory($reports)
function Build([bool]$Preview) {
    & $Dotnet build $project "-p:CommunityPreview=$($Preview.ToString().ToLowerInvariant())" "-p:TransitionFramesDirectory=$TransitionFramesDirectory"
    if($LASTEXITCODE -ne 0){throw 'Build failed'}
}
function Wired([string]$Name) {
    & $Dotnet $dll --root $root --glass-wired-check --report (Join-Path $reports "$Name.json")
    if($LASTEXITCODE -ne 0){throw "Wired checks failed: $Name"}
}
if($Stage -eq 'All') { Build $false; Wired 'release'; Build $true; Wired 'preview' }
if($Stage -eq 'BuildPreview') { Build $true }
if($Stage -eq 'Wired') { Wired 'preview' }
if($Stage -in @('All','Tests')) {
    foreach($test in @('window-effects-test','platform-decision-test','platform-probe-test')) {
        $path=Join-Path $reports "$test.json"
        & $Dotnet $dll --root $root "--$test" --report $path
        if($LASTEXITCODE -ne 0 -or -not (Get-Content -LiteralPath $path -Raw | ConvertFrom-Json).allPass){throw "Failed: $test"}
    }
    $lint=(& (Join-Path $PSScriptRoot 'check-platform-lint.ps1') -Root $root) -join "`n"
    $lint | Set-Content -LiteralPath (Join-Path $reports 'platform-lint.json') -Encoding utf8
    $result=$lint | ConvertFrom-Json
    if($LASTEXITCODE -ne 0 -or -not $result.passed){throw 'Platform lint failed'}
    Write-Output "Platform lint passed; new=$($result.counts.new), baseline=$($result.counts.baseline)"
}
