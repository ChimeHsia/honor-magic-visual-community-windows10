#requires -Version 7.0
<#
.SYNOPSIS
Read PE32/PE32+ import and delay-import tables without loading the binary.
.EXAMPLE
./tools/platform/Get-PeImports.ps1 -Path ./versions/example/app.exe | ConvertTo-Json -Depth 8
#>
[CmdletBinding()]
param([Parameter(Mandatory,Position=0)][string[]]$Path)
$ErrorActionPreference='Stop'
if(-not ('Magic.Platform.PeReader' -as [type])){
    Add-Type -Path (Join-Path $PSScriptRoot 'PeImports.cs')
}
foreach($item in $Path){
    [Magic.Platform.PeReader]::Read((Resolve-Path -LiteralPath $item -ErrorAction Stop).ProviderPath)
}
