#requires -Version 7.0
<#
.SYNOPSIS
Harvest DLL exports on the target OS using dumpbin; no target code is executed.
.EXAMPLE
./tools/platform/New-OsSurface.ps1 -Dll kernel32.dll,user32.dll,dwmapi.dll -DumpbinPath C:/toolchain/dumpbin.exe
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string[]]$Dll,
    [string]$OutputPath=(Join-Path $PSScriptRoot '../../platform/os-surface.lock.json'),
    [string]$DumpbinPath='dumpbin.exe'
)
$ErrorActionPreference='Stop'
if(-not $IsWindows){throw 'Surface harvesting requires the target Windows OS.'}
$dumpbin=Get-Command $DumpbinPath -CommandType Application -ErrorAction SilentlyContinue
if(-not $dumpbin){throw 'dumpbin unavailable. Run from a Visual Studio developer shell or supply -DumpbinPath; no fallback is used.'}
$os=Get-ItemProperty 'HKLM:/SOFTWARE/Microsoft/Windows NT/CurrentVersion'
$build=[int]$os.CurrentBuildNumber
$modules=@()
foreach($item in $Dll){
    $path=if([IO.Path]::IsPathRooted($item)){$item}else{Join-Path ([Environment]::SystemDirectory) $item}
    $file=Get-Item -LiteralPath $path -ErrorAction Stop
    $pe=& (Join-Path $PSScriptRoot 'Get-PeImports.ps1') -Path $file.FullName
    $capture=Join-Path ([IO.Path]::GetTempPath()) ('magic-surface-'+[guid]::NewGuid().ToString('N')+'.txt')
    try{
        & $dumpbin.Source /nologo /exports ('/out:'+$capture) $file.FullName
        if($LASTEXITCODE -ne 0){throw ('dumpbin /exports failed for '+$file.FullName+' (exit '+$LASTEXITCODE+').')}
        $lines=@(Get-Content -LiteralPath $capture -Encoding UTF8)
    }finally{if(Test-Path -LiteralPath $capture){Remove-Item -LiteralPath $capture}}
    # Match ordinal/hint/RVA rows and ordinal-only exports, retaining forwarders.
    $exports=@(foreach($line in $lines){
        $row=[regex]::Match([string]$line,'^\s*(\d+)\s+[0-9A-Fa-f]+\s+(?:[0-9A-Fa-f]{8,16}\s+)?(.+?)\s*$')
        if(-not $row.Success){$row=[regex]::Match([string]$line,'^\s*(\d+)\s+(\[NONAME\].*?)\s*$')}
        if($row.Success){
            $ordinal=[uint32]$row.Groups[1].Value;$tail=$row.Groups[2].Value;$name=$null;$forwarder=$null
            if($tail -notmatch '^\[NONAME\]'){$name=($tail -split '\s+')[0]}
            if($tail -match '\(forwarded to (.+)\)'){$forwarder=$Matches[1]}
            elseif($tail -match '\s+=\s+([^\s]+)'){$forwarder=$Matches[1]}
            [ordered]@{name=$name;ordinal=$ordinal;forwarder=$forwarder}
        }
    })
    # Cross-check dumpbin parsing against the PE address table so format changes fail closed.
    $expected=@($pe.exports | ForEach-Object {([string]$_.ordinal)+'|'+$_.name} | Sort-Object -CaseSensitive)
    $actual=@($exports | ForEach-Object {([string]$_.ordinal)+'|'+$_.name} | Sort-Object -CaseSensitive)
    if(($expected -join "`n") -cne ($actual -join "`n")){throw ('Cannot parse all dumpbin exports for '+$file.FullName+'; surface was not written.')}
    $contract=[regex]::Match($file.Name,'^(?:api|ext)-ms-win-.+-l(\d+)-(\d+)-(\d+)\.dll$','IgnoreCase')
    $modules+=[ordered]@{
        name=$file.Name.ToLowerInvariant();path=$file.FullName
        file_version=$file.VersionInfo.FileVersion;sha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        machine=$pe.machine;architecture=$pe.architecture
        api_set_contract=$(if($contract.Success){[IO.Path]::GetFileNameWithoutExtension($file.Name)}else{$null})
        api_set_version=$(if($contract.Success){@([int]$contract.Groups[1].Value,[int]$contract.Groups[2].Value,[int]$contract.Groups[3].Value)}else{$null})
        exports=$exports
    }
}
$architectures=@($modules.architecture | Sort-Object -Unique)
if($architectures.Count -ne 1){throw 'Harvest one architecture per invocation; mixed DLL architectures are not a target surface.'}
if(@($modules.name | Sort-Object -Unique).Count -ne $modules.Count){throw 'Duplicate DLL names in harvest input.'}
$output=[IO.Path]::GetFullPath($OutputPath)
$surface=if(Test-Path -LiteralPath $output){Get-Content -LiteralPath $output -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable}else{@{schema_version=1;builds=@()}}
if($surface.schema_version -ne 1){throw 'Unsupported surface schema_version.'}
# Preserve other builds/architectures. Re-harvesting replaces this entire snapshot.
$entry=[ordered]@{build=$build;ubr=[int]$os.UBR;architecture=$architectures[0];harvested_at=[DateTime]::UtcNow.ToString('o');modules=$modules}
$surface.builds=@($surface.builds | Where-Object { -not ($_.build -eq $build -and $_.architecture -eq $entry.architecture) })+@($entry)
$surface.status='harvested'
[void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output))
$temporary=$output+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
try{
    $surface | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $temporary -Encoding UTF8
    Move-Item -LiteralPath $temporary -Destination $output -Force
}finally{if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary}}
Write-Output ('Surface harvested: build '+$build+', '+$entry.architecture+', '+$modules.Count+' DLL(s) -> '+$output)
