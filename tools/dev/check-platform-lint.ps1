#requires -Version 7.0
<#
.SYNOPSIS
冻结平台层外的原生入口；仅检查源码，不加载应用或 SDK。
.DESCRIPTION
基线以 file/symbol/category 多重集匹配（相同入口出现两次就有两条）。
行号只用于定位，不参与身份；删掉旧入口后应显式刷新基线，禁止复活债务。
这是保守的词法 lint，不解析 C# 语义或别名；插值字符串保留扫描以免漏掉表达式。
.EXAMPLE
pwsh -NoProfile -File tools/dev/check-platform-lint.ps1 -SelfTest
.EXAMPLE
pwsh -NoProfile -File tools/dev/check-platform-lint.ps1 -RefreshBaseline
#>
[CmdletBinding()]
param(
    [string]$Root=(Join-Path $PSScriptRoot '../..'),
    [string]$BaselinePath='',
    [switch]$SelfTest,
    [switch]$RefreshBaseline
)
$ErrorActionPreference='Stop'

function Test-Ci {
    $value=[Environment]::GetEnvironmentVariable('CI','Process')
    return $null -ne $value -and $value -ine 'false'
}
function Get-Key($entry) { return $entry.file+'|'+$entry.category+'|'+$entry.symbol }
# 词法跳过字符串时必须成对消费插值表达式中的引号，否则可能掩盖后续真实入口。
function Get-LiteralEnd([string]$Text,[int]$Start) {
    # 使用 startat 版本，以免每次复制整个文件尾部。
    $head=([regex]'\G(?:\$+@?|@\$?)?(?<quotes>"+)').Match($Text,$Start)
    if(-not $head.Success){return $Start+1}
    $quotes=$head.Groups['quotes'].Length
    $prefix=$head.Value.Substring(0,$head.Length-$quotes)
    $index=$Start+$head.Length
    if($prefix.Contains('@')){$quotes=1;$index=$Start+$prefix.Length+1}
    if($quotes -ge 3){
        $close=$Text.IndexOf(('"'*$quotes),$index,[StringComparison]::Ordinal)
        if($close -lt 0){return $Text.Length}else{return $close+$quotes}
    }
    if($quotes -eq 2){return $index}
    $verbatim=$prefix.Contains('@');$interpolated=$prefix.Contains('$')
    while($index -lt $Text.Length) {
        $ch=$Text[$index]
        if(-not $verbatim -and $ch -eq '\'){$index+=2;continue}
        if($ch -eq '"'){
            if($verbatim -and $index+1 -lt $Text.Length -and $Text[$index+1] -eq '"'){$index+=2;continue}
            return $index+1
        }
        if($interpolated -and $ch -eq '{'){
            if($index+1 -lt $Text.Length -and $Text[$index+1] -eq '{'){$index+=2;continue}
            $depth=1;$index++
            while($index -lt $Text.Length -and $depth -gt 0){
                $ch=$Text[$index]
                if($ch -in @('"','@','$')){$index=Get-LiteralEnd $Text $index;continue}
                if($ch -eq '{'){$depth++}elseif($ch -eq '}'){$depth--}
                $index++
            }
            continue
        }
        $index++
    }
    return $Text.Length
}
function Get-ScanCode([string]$Text) {
    $chars=$Text.ToCharArray();$index=0
    while($index -lt $Text.Length){
        $start=$index;$mask=$true
        if($index+1 -lt $Text.Length -and $Text.Substring($index,2) -eq '//'){
            while($index -lt $Text.Length -and $Text[$index] -ne "`n"){$index++}
        }elseif($index+1 -lt $Text.Length -and $Text.Substring($index,2) -eq '/*'){
            $close=$Text.IndexOf('*/',$index+2,[StringComparison]::Ordinal)
            $index=if($close -lt 0){$Text.Length}else{$close+2}
        }elseif($Text[$index] -in @('"','@','$') -and ([regex]'\G(?:\$+@?|@\$?)?"').Match($Text,$index).Success){
            $head=([regex]'\G(?:\$+@?|@\$?)?"').Match($Text,$index).Value
            $mask=-not $head.Contains('$')
            $index=Get-LiteralEnd $Text $index
        }elseif($Text[$index] -eq "'"){
            $index++
            while($index -lt $Text.Length){if($Text[$index] -eq '\'){$index+=2;continue};if($Text[$index] -eq "'"){$index++;break};$index++}
        }else{$index++;$mask=$false}
        if($mask){for($at=$start;$at -lt [Math]::Min($index,$chars.Length);$at++){if($chars[$at] -notin @("`r","`n")){$chars[$at]=' '}}}
    }
    return -join $chars
}
function Get-Entries([string]$ScanRoot) {
    $source=Join-Path $ScanRoot 'src/MagicCommunity'
    if(-not (Test-Path -LiteralPath $source -PathType Container)){throw "源码目录不存在：$source"}
    # 保留字符位置和换行，避免注释、普通字符串中的示例成为违规。
    $pattern='(?<attribute>\[\s*(?:(?:global::)?System\s*\.\s*Runtime\s*\.\s*InteropServices\s*\.\s*)?(?<import>DllImport|LibraryImport)(?:Attribute)?\b)|(?<dynamic>\b(?<api>LoadLibrary|GetProcAddress)\s*\(|\bNativeLibrary\s*\.\s*Load\b|\bDllImportResolver\b)'
    foreach($file in (Get-ChildItem -LiteralPath $source -Recurse -Filter '*.cs' -File | Sort-Object FullName)) {
        $relative=[IO.Path]::GetRelativePath($ScanRoot,$file.FullName).Replace('\','/')
        if($relative -clike 'src/MagicCommunity/Platform/*'){continue}
        # 编译生成物不属于仓库源码；不让本地 build 改变基线。
        if($relative -match '/(?:obj|bin)/'){continue}
        $raw=[IO.File]::ReadAllText($file.FullName)
        $code=Get-ScanCode $raw
        foreach($match in [regex]::Matches($code,$pattern)) {
            if($match.Groups['attribute'].Success) {
                $category=$match.Groups['import'].Value
                # 属性之后的第一个方法声明；避免将属性参数误当成方法名。
                $tail=$code.Substring($match.Index+$match.Length)
                $declaration=[regex]::Match($tail,'(?s)^[^;{}]*?\]\s*(?:\[[^\]]*\]\s*)*(?:[\w<>?.\[\],]+\s+)+(?<name>@?\w+)\s*\(')
                $symbol=if($declaration.Success){$declaration.Groups['name'].Value}else{$category}
            } else {
                $category='dynamic_loading'
                $symbol=if($match.Groups['api'].Success){$match.Groups['api'].Value}elseif($match.Value -match 'NativeLibrary'){'NativeLibrary.Load'}else{'DllImportResolver'}
            }
            [ordered]@{file=$relative;line=1+[regex]::Matches($code.Substring(0,$match.Index),"`n").Count;symbol=$symbol;category=$category;baseline=$false}
        }
    }
}
function Read-Baseline([string]$Path) {
    $data=Get-Content -LiteralPath $Path -Raw -Encoding UTF8 | ConvertFrom-Json -AsHashtable
    if($data.schema_version -ne 1 -or $data.entries -isnot [array]){throw '基线格式无效：需要 schema_version=1 和 entries 数组。'}
    foreach($entry in $data.entries) {
        foreach($field in @('file','symbol','category','reason','owner','added_at')) {
            if($entry[$field] -isnot [string] -or [string]::IsNullOrWhiteSpace($entry[$field])){throw "基线字段无效：$field"}
        }
        if($entry.file -cnotmatch '^src/MagicCommunity/(?!Platform/)(?!.*(?:^|/)(?:\.|\.\.)/)[^*?\\|]+\.cs$' -or $entry.symbol.Contains('|') -or $entry.category -notin @('DllImport','LibraryImport','dynamic_loading')){throw '基线只能登记平台层外的具体 C# 文件及已知类别。'}
        $date=[DateTimeOffset]::MinValue
        if(-not [DateTimeOffset]::TryParse($entry.added_at,[ref]$date)){throw '基线 added_at 不是有效日期。'}
    }
    return ,$data.entries
}
function Compare-Entries($Entries,$Baseline) {
    $remaining=@{}
    foreach($entry in $Baseline) {
        $key=Get-Key $entry
        if(-not $remaining.ContainsKey($key)){$remaining[$key]=[Collections.Generic.Queue[object]]::new()}
        $remaining[$key].Enqueue($entry)
    }
    foreach($entry in $Entries) {
        $key=Get-Key $entry
        $entry.baseline=$remaining.ContainsKey($key) -and $remaining[$key].Count -gt 0
        if($entry.baseline){[void]$remaining[$key].Dequeue()}
    }
    $removed=@(foreach($key in ($remaining.Keys | Sort-Object)){foreach($entry in $remaining[$key]){$entry}})
    $added=@($Entries | Where-Object {-not $_.baseline})
    $categories=[ordered]@{DllImport=0;LibraryImport=0;dynamic_loading=0}
    foreach($entry in $Entries){$categories[$entry.category]++}
    return [ordered]@{
        schema_version=1;run_id=[guid]::NewGuid().ToString('N');passed=($added.Count -eq 0 -and $removed.Count -eq 0)
        counts=[ordered]@{files=@($Entries.file | Sort-Object -Unique).Count;entries=$Entries.Count;baseline=@($Entries | Where-Object baseline).Count;new=$added.Count;by_category=$categories}
        violations=@($Entries);baseline_drift=[ordered]@{count=$removed.Count;removed=$removed}
    }
}
function Invoke-SelfTest {
    $temp=Join-Path ([IO.Path]::GetTempPath()) ('platform-lint-'+[guid]::NewGuid().ToString('N'))
    try {
        $source=Join-Path $temp 'src/MagicCommunity'
        [void][IO.Directory]::CreateDirectory((Join-Path $source 'Platform'))
        # 三个假样本：合规（含允许目录）、新增违规、基线旧违规。
        [IO.File]::WriteAllText((Join-Path $source 'Platform/Allowed.cs'),'[DllImport("x")] static extern void Allowed();')
        [IO.File]::WriteAllText((Join-Path $source 'Clean.cs'),'// [DllImport("x")] NativeLibrary.Load("x");'+"`n"+'class Clean { string text = "GetProcAddress("; }')
        $entries=@(Get-Entries $temp)
        if(-not (Compare-Entries $entries @()).passed){throw '合规样本未通过'}
        $bad=Join-Path $source 'Bad.cs'
        [IO.File]::WriteAllText($bad,'[DllImport("x")] static extern void Old();')
        $entries=@(Get-Entries $temp)
        $result=Compare-Entries $entries @()
        if($result.passed -or $result.counts.new -ne 1 -or $entries[0].symbol -ne 'Old'){throw '新增样本未被阻断'}
        $baseline=@(@{file='src/MagicCommunity/Bad.cs';symbol='Old';category='DllImport';reason='自测旧债';owner='自测';added_at='2026-12-07'})
        $path=Join-Path $temp 'baseline.json'
        @{schema_version=1;entries=$baseline} | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $path -Encoding UTF8
        $baseline=Read-Baseline $path
        if(-not (Compare-Entries $entries $baseline).passed){throw '基线旧样本未通过'}
        # 次数增加、旧债删除、跨行/全限定属性及全部动态入口也必须可观察。
        [IO.File]::AppendAllText($bad,"`n"+'[DllImport("x")] static extern void Old();')
        if((Compare-Entries @(Get-Entries $temp) $baseline).counts.new -ne 1){throw '重复入口漏报'}
        [IO.File]::WriteAllText($bad,'')
        $result=Compare-Entries @(Get-Entries $temp) $baseline
        if($result.passed -or $result.baseline_drift.count -ne 1){throw '基线漂移漏报'}
        [IO.File]::WriteAllText($bad,"`n"+'[System.Runtime.InteropServices.LibraryImport("x")]'+"`n"+'static partial void Fresh(); LoadLibrary("x"); GetProcAddress(h,"x"); NativeLibrary . Load("x"); DllImportResolver resolver;')
        $result=Compare-Entries @(Get-Entries $temp) @()
        if($result.counts.entries -ne 5 -or $result.counts.by_category.LibraryImport -ne 1 -or $result.counts.by_category.dynamic_loading -ne 4 -or $result.violations[0].line -ne 2 -or $result.violations[0].symbol -ne 'Fresh'){throw '入口识别或行号错误'}
        [IO.File]::WriteAllText($bad,'var text = $"{NativeLibrary.Load("x")}"; [DllImport("x")] static extern void After();'+"`n"+'var raw = """ [DllImport("x")] """; var quote = @"""";')
        $result=Compare-Entries @(Get-Entries $temp) @()
        if($result.counts.entries -ne 2 -or $result.violations[1].symbol -ne 'After'){throw '插值引号掩盖入口或原始字符串误报'}
        return [ordered]@{schema_version=1;run_id=[guid]::NewGuid().ToString('N');passed=$true;self_test='passed';samples=3}
    } finally {
        # 仅清理本函数在系统临时目录中创建的随机目录。
        $resolvedTemp=[IO.Path]::GetFullPath($temp)
        $tempParent=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
        if([IO.Path]::GetDirectoryName($resolvedTemp) -ne $tempParent -or [IO.Path]::GetFileName($resolvedTemp) -notmatch '^platform-lint-[0-9a-f]{32}$'){throw '拒绝清理非自测目录。'}
        if(Test-Path -LiteralPath $resolvedTemp){Remove-Item -LiteralPath $resolvedTemp -Recurse -Force}
    }
}
try {
    if($SelfTest -and $RefreshBaseline){throw 'SelfTest 与 RefreshBaseline 不能同时使用。'}
    if($SelfTest){Invoke-SelfTest | ConvertTo-Json -Depth 16;exit 0}
    if($RefreshBaseline -and (Test-Ci)){throw 'CI 路径禁止刷新基线。'}
    $Root=[IO.Path]::GetFullPath($Root)
    if(-not $BaselinePath){$BaselinePath=Join-Path $Root 'platform/dllimport-baseline.json'}
    $entries=@(Get-Entries $Root)
    $exists=Test-Path -LiteralPath $BaselinePath -PathType Leaf
    if(-not $exists -and -not $RefreshBaseline){throw '基线不存在；仅首次冻结允许显式 RefreshBaseline 创建。'}
    $baseline=if($exists){Read-Baseline $BaselinePath}else{@()}
    $result=Compare-Entries $entries $baseline
    if($RefreshBaseline) {
        $added=@($entries | Where-Object {-not $_.baseline})
        $result.refresh_diff=[ordered]@{added=$added;removed=$result.baseline_drift.removed}
        # 冻结之后只许减少；刷新也不能用来批准新债务。
        if($exists -and $added.Count -gt 0){
            $result.error='冻结基线禁止新增条目；请将新入口移入 Platform。'
            $result | ConvertTo-Json -Depth 16
            exit 1
        }
        $queues=@{}
        foreach($entry in $baseline){$key=Get-Key $entry;if(-not $queues.ContainsKey($key)){$queues[$key]=[Collections.Generic.Queue[object]]::new()};$queues[$key].Enqueue($entry)}
        $updated=@(foreach($entry in $entries) {
            $key=Get-Key $entry
            if($queues.ContainsKey($key) -and $queues[$key].Count -gt 0){$queues[$key].Dequeue()}else{
                $reason=if($entry.category -eq 'dynamic_loading'){'现存动态原生入口，待迁入平台层并绑定能力契约；冻结不代表已隔离。'}else{'现存裸原生导入，待迁入平台层并由能力接口承接；冻结不代表已隔离。'}
                [ordered]@{file=$entry.file;symbol=$entry.symbol;category=$entry.category;reason=$reason;owner='MagicCommunity 维护者';added_at=[DateTime]::UtcNow.ToString('yyyy-MM-dd')}
            }
        })
        @{schema_version=1;entries=$updated} | ConvertTo-Json -Depth 16 | Set-Content -LiteralPath $BaselinePath -Encoding UTF8
        $diff=$result.refresh_diff
        $result=Compare-Entries $entries $updated
        $result.refresh_diff=$diff
    }
    $result | ConvertTo-Json -Depth 16
    if($result.passed){exit 0}else{exit 1}
} catch {
    [ordered]@{schema_version=1;run_id=[guid]::NewGuid().ToString('N');passed=$false;counts=$null;violations=@();baseline_drift=$null;error=$_.Exception.Message} | ConvertTo-Json -Depth 16
    exit 1
}
