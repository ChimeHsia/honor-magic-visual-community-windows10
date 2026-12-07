#requires -Version 7.0
<#
.SYNOPSIS
Check the declared OS floor and compare PE imports with a harvested target surface.
.EXAMPLE
./tools/dev/check-platform.ps1 -BuildPath ./versions/example -TargetBuild 17763
#>
[CmdletBinding()]
param(
    [Alias('BinaryPath')][string[]]$BuildPath=@(),
    [int]$TargetBuild=0,
    [string]$FloorPath=(Join-Path $PSScriptRoot '../../platform/floor.lock.json'),
    [string]$SurfacePath=(Join-Path $PSScriptRoot '../../platform/os-surface.lock.json')
)
$ErrorActionPreference='Stop'
$root=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runId=(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+[guid]::NewGuid().ToString('N').Substring(0,8)
$output=Join-Path $root ('artifacts/platform-check/'+$runId)
[void][IO.Directory]::CreateDirectory($output)
$ciValue=[Environment]::GetEnvironmentVariable('CI','Process')
$ciPresent=$null -ne $ciValue -and $ciValue -ine 'false'
$report=[ordered]@{
    schema_version=1;run_id=$runId;created_at=[DateTime]::UtcNow.ToString('o');ci=$ciPresent
    status='failed';exit_code=1;floor=$null
    lint=$null
    imports=[ordered]@{status='not_checked';target_build=$TargetBuild;binaries=@();symbol_count=0;missing=@()}
    warnings=@();errors=@()
}
function Get-PossibleCapability([string]$dll,[string]$symbol){
    $key=$dll+'!'+$symbol
    switch -Regex ($key){
        'dwmapi|Dwm' {return @('dwm_backdrop_accepted','dwm_dark_titlebar_attr')}
        'dcomp|d3d11|dxgi|d2d1|dwrite' {return @('dcomp-d3d11')}
        'windows\.ui\.composition|CreateDesktopWindowTarget|compositor' {return @('windows-ui-composition')}
        'webview|msedge' {return @('webview2-evergreen')}
        'Shell_NotifyIcon|SetWindowsHook|CallNextHook' {return @('tray_capture_sees_icons')}
        'ShowWindow|FindWindow|EnumWindows|SetWindowPos' {return @('taskbar_guard_hide_restore_roundtrip')}
        'mscoree|hostfxr|hostpolicy|coreclr' {return @('dotnet-runtime')}
        'ole32|combase|api-ms-win-core-(com|winrt)' {return @('win32-com / windows-ui-composition (possible)')}
        default {return @('unclassified (requires capability mapping)')}
    }
}
function Assert-BuildNumber($value,[string]$label){
    if(($value -isnot [int] -and $value -isnot [long]) -or $value -lt 0 -or $value -gt [int]::MaxValue){throw ($label+' must be a non-negative integer.')}
}
# lint 独立运行并保留完整 JSON；失败在本地告警、CI 阻断，仍继续收集 imports 结果。
try {
    $lintJson=& (Join-Path $PSScriptRoot 'check-platform-lint.ps1') -Root $root
    $lintExit=$LASTEXITCODE
    $report.lint=($lintJson -join "`n") | ConvertFrom-Json -AsHashtable
    if($lintExit -ne 0 -or -not $report.lint.passed){
        $message='平台边界 lint 失败：有新违规、基线漂移或扫描错误。'
        if($ciPresent){$report.errors+=$message}else{$report.warnings+=$message}
    }
} catch {
    $report.lint=@{schema_version=1;run_id=$runId;passed=$false;error=$_.Exception.Message}
    if($ciPresent){$report.errors+=('平台边界 lint 错误：'+$_.Exception.Message)}else{$report.warnings+=('平台边界 lint 错误：'+$_.Exception.Message)}
}
try{
    $floor=Get-Content -LiteralPath $FloorPath -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    if($floor.schema_version -ne 1){throw 'Unsupported floor schema_version.'}
    Assert-BuildNumber $floor.declared_floor 'declared_floor'
    $ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach($component in $floor.components){
        if(-not $component.id -or -not $ids.Add([string]$component.id)){throw 'Missing or duplicate floor component id.'}
        if($component.kind -notin @('required','optional')){throw ('Invalid kind: '+$component.id)}
        Assert-BuildNumber $component.min_build ($component.id+'.min_build')
        if(-not $component.source -or $component.verified_by_probe -isnot [bool]){throw ('Missing source or boolean verified_by_probe: '+$component.id)}
    }
    $required=@($floor.components | Where-Object {$_.kind -eq 'required'})
    if($required.Count -eq 0){throw 'floor.lock requires at least one required component.'}
    $verified=@($required | Where-Object {$_.verified_by_probe -eq $true})
    $provisional=$verified.Count -eq 0
    $included=if($provisional){$required}else{$verified}
    $computed=[int]($included.min_build | Measure-Object -Maximum).Maximum
    $report.floor=[ordered]@{declared_floor=$floor.declared_floor;computed_floor=$computed;provisional=$provisional;components=@($included.id);consistent=($floor.declared_floor -ge $computed)}
    if($provisional){$report.warnings+='Floor is provisional: no required component has probe evidence; using all required components.'}
    if(-not $report.floor.consistent){$report.errors+=('declared_floor '+$floor.declared_floor+' is below computed_floor '+$computed)}
    if($TargetBuild -eq 0){$TargetBuild=[int]$floor.declared_floor}
    if($TargetBuild -lt $floor.declared_floor){$report.errors+=('TargetBuild '+$TargetBuild+' is below declared_floor '+$floor.declared_floor)}
    $report.imports.target_build=$TargetBuild
    $surface=if(Test-Path -LiteralPath $SurfacePath){Get-Content -LiteralPath $SurfacePath -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable}else{$null}
    if($null -eq $surface -or $surface.status -eq 'unharvested'){
        $report.imports.status='unharvested'
        $report.warnings+='未收割，跳过 imports 比对'
        if($ciPresent){$report.errors+='CI requires a harvested OS surface.'}
    }else{
        if($surface.schema_version -ne 1 -or $surface.status -ne 'harvested' -or @($surface.builds).Count -eq 0){throw 'Invalid harvested surface: expected schema_version=1, status=harvested and nonempty builds.'}
        $targets=@($surface.builds | Where-Object {$_.build -eq $TargetBuild})
        if($targets.Count -eq 0){throw ('No harvested surface for target build '+$TargetBuild)}
        $surfaces=@{}
        foreach($target in $targets){
            if(-not $target.architecture -or $surfaces.ContainsKey($target.architecture)){throw 'Missing or duplicate target architecture.'}
            $modules=@{}
            foreach($module in $target.modules){
                if(-not $module.name -or $modules.ContainsKey($module.name) -or -not $module.ContainsKey('exports')){throw 'Invalid or duplicate surface module.'}
                if($module.architecture -ne $target.architecture){throw ('Surface module architecture differs: '+$module.name)}
                $modules[$module.name]=$module
            }
            if($modules.Count -eq 0){throw 'Target surface has no modules.'}
            $surfaces[$target.architecture]=$modules
        }
        $paths=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach($item in $BuildPath){
            $resolved=Get-Item -LiteralPath $item -ErrorAction Stop
            if($resolved.PSIsContainer){
                foreach($file in Get-ChildItem -LiteralPath $resolved.FullName -Recurse -File | Where-Object {$_.Extension -in @('.exe','.dll')}){[void]$paths.Add($file.FullName)}
            }else{[void]$paths.Add($resolved.FullName)}
        }
        if($paths.Count -eq 0){throw 'A harvested surface requires -BuildPath with at least one PE file; an empty scan cannot pass.'}
        $peCache=@{}
        function Read-Pe([string]$path){
            if(-not $peCache.ContainsKey($path)){$peCache[$path]=& (Join-Path $root 'tools/platform/Get-PeImports.ps1') -Path $path}
            return $peCache[$path]
        }
        # Local sibling DLLs are package dependencies, not missing OS modules.
        # Follow their forwarded exports; harvested OS forwarders belong to the target OS.
        function Test-ImportExport([string]$directory,[string]$architecture,[string]$dll,[string]$symbol,$ordinal,[bool]$byOrdinal,[string[]]$seen=@()){
            if($dll -match '[/\\:]'){return 'invalid_module_name'}
            if(-not [IO.Path]::GetExtension($dll)){$dll+='.dll'}
            $key=$dll+'!'+$(if($byOrdinal){'#'+$ordinal}else{$symbol})
            if($key -cin $seen -or $seen.Count -ge 32){return 'local_forwarder_cycle'}
            $local=Join-Path $directory $dll
            $isLocal=Test-Path -LiteralPath $local -PathType Leaf
            if($isLocal){
                $module=Read-Pe $local
                if($module.architecture -ne $architecture){return 'local_module_architecture_mismatch'}
            }else{
                if(-not $surfaces.ContainsKey($architecture)){return 'target_architecture_not_harvested'}
                $module=$surfaces[$architecture][$dll]
                if($null -eq $module){return 'api_contract_or_module_not_harvested'}
            }
            $export=@($module.exports | Where-Object {if($byOrdinal){$_.ordinal -eq $ordinal}else{$_.name -ceq $symbol}})
            if($export.Count -eq 0){return 'export_missing'}
            if($isLocal -and $export[0].forwarder){
                $forwarder=$export[0].forwarder
                if($forwarder -notmatch '^(.+)\.([^\.]+)$'){return 'invalid_local_forwarder'}
                $nextDll=$Matches[1];$nextSymbol=$Matches[2];$nextOrdinal=$null;$nextByOrdinal=$false
                if($nextSymbol -match '^#(\d+)$'){$nextOrdinal=[int]$Matches[1];$nextByOrdinal=$true;$nextSymbol=$null}
                return Test-ImportExport $directory $architecture $nextDll $nextSymbol $nextOrdinal $nextByOrdinal @($seen+$key)
            }
            return $null
        }
        $report.imports.status='compared'
        foreach($path in ($paths | Sort-Object)){
            $pe=Read-Pe $path
            if(-not $surfaces.ContainsKey($pe.architecture)){throw ('No target surface for architecture '+$pe.architecture+': '+$path)}
            $report.imports.binaries+=@{path=$path;sha256=(Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash;architecture=$pe.architecture;import_count=$pe.imports.Count}
            foreach($import in $pe.imports){
                $report.imports.symbol_count++
                $reason=Test-ImportExport ([IO.Path]::GetDirectoryName($path)) $pe.architecture $import.dll $import.symbol $import.ordinal $import.by_ordinal
                if($reason){
                    $label=if($import.by_ordinal){'#'+$import.ordinal}else{$import.symbol}
                    $report.imports.missing+=@{
                        binary=$path;dll=$import.dll;symbol=$label;by_ordinal=$import.by_ordinal;ordinal=$import.ordinal
                        delay_import=$import.delay_import;api_set_contract=$import.api_set_contract;api_set_version=$import.api_set_version
                        reason=$reason;possible_capabilities=@(Get-PossibleCapability $import.dll $label)
                    }
                }
            }
        }
        if($report.imports.missing.Count -gt 0){$report.errors+=([string]$report.imports.missing.Count+' missing import(s).')}
    }
}catch{
    $report.errors+=$_.Exception.Message
    if($report.imports.status -ne 'unharvested'){$report.imports.status='error'}
}
if($report.errors.Count -eq 0){
    $report.exit_code=0
    $report.status=if($report.warnings.Count -gt 0){'warn'}else{'passed'}
}
$reportPath=Join-Path $output 'report.json'
$report | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $reportPath -Encoding UTF8
Write-Output ('Platform check: '+$report.status)
Write-Output ('Lint: passed='+$report.lint.passed)
if($report.floor){Write-Output ('Floor: declared='+$report.floor.declared_floor+', computed='+$report.floor.computed_floor+', provisional='+$report.floor.provisional.ToString().ToLowerInvariant())}
foreach($warning in $report.warnings){Write-Warning $warning}
Write-Output ('Imports: '+$report.imports.status+'; target='+$report.imports.target_build+'; binaries='+$report.imports.binaries.Count+'; symbols='+$report.imports.symbol_count+'; missing='+$report.imports.missing.Count)
foreach($missing in $report.imports.missing){
    Write-Output ($missing.dll+'!'+$missing.symbol+' → '+($missing.possible_capabilities -join ', ')+' ['+$missing.reason+'; delay='+$missing.delay_import+']; '+$missing.binary)
}
foreach($message in $report.errors){Write-Output ('ERROR: '+$message)}
Write-Output ('Report: '+$reportPath)
exit $report.exit_code
