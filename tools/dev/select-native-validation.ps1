param(
 [string]$ProjectRoot,
 [string]$VersionId,
 [string]$PackageName='MagicCommunity.Native',
 [switch]$Authorize
)
$ErrorActionPreference='Stop'
# Marks this checkout as a validation consumer of the registered native package:
# writes versions/<id>/native-system.json, runtime/system/selection.json and the
# acceptance permit. Everything is derived from the installed package payload, so
# the hashes always describe the bits that will actually run.
if(-not $ProjectRoot){$ProjectRoot=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))}
$root=[IO.Path]::GetFullPath($ProjectRoot).TrimEnd('\')
$license=Join-Path $root 'app.current.json';if(-not(Test-Path -LiteralPath $license)){throw 'Missing app.current.json in the project root.'}
if(-not $VersionId){$VersionId=(Get-Content -LiteralPath $license -Raw|ConvertFrom-Json).version}
if($VersionId -notmatch '^[0-9A-Za-z][0-9A-Za-z._-]{0,63}$'){throw 'Invalid version id.'}
$versions=Join-Path $root 'versions';$manifest=Join-Path $versions ($VersionId+'\native-system.json')
if(-not $manifest.StartsWith($versions+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Manifest escaped the version directory.'}
$package=Get-AppxPackage -Name $PackageName
if(-not $package){throw ('Package not registered: '+$PackageName)}
$family=$package.PackageFamilyName
if($family -notmatch '^MagicCommunity\.Native_[a-z0-9]{13}$'){throw ('Unexpected package family: '+$family)}
if($package.Status -ne 'Ok'){throw ('Package status: '+$package.Status)}
$code=[IO.Path]::GetFullPath($package.InstallLocation).TrimEnd('\')
$required=@('MagicWindowAction.exe','MagicSystemNative.exe','MagicTrayCapture.dll','MagicTaskbarGuard.exe','MagicDesktopComposition.exe','MagicCommunity.dll')
foreach($name in $required){if(-not(Test-Path -LiteralPath (Join-Path $code $name))){throw ('Payload is missing '+$name)}}
$files=[ordered]@{}
Get-ChildItem -LiteralPath $code -File|Where-Object {$_.Extension -in @('.exe','.dll')}|Sort-Object Name|ForEach-Object{
 if($files.Count -ge 128){throw 'Payload file count exceeds the bound.'}
 $files[$_.Name]=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
}
foreach($name in $required){if(-not $files.Contains($name)){throw ('Payload hash list is missing '+$name)}}
# NativeSystemDeployment validates hashes against the installed directory, so the
# manifest must be regenerated whenever the package is rebuilt.
[void][IO.Directory]::CreateDirectory((Split-Path $manifest))
$document=[ordered]@{protocol='Magic.System.Native/1';implementation='independent-win32';packageFamily=$family;packageVersion=[string]$package.Version;files=$files}
$utf8=[Text.UTF8Encoding]::new($false)
[IO.File]::WriteAllText($manifest,($document|ConvertTo-Json -Depth 5),$utf8)
$manifestSha=(Get-FileHash -LiteralPath $manifest -Algorithm SHA256).Hash
$rng=[Security.Cryptography.RandomNumberGenerator]::Create()
try{$bytes=New-Object byte[] 16;$rng.GetBytes($bytes)}finally{$rng.Dispose()}
$nonce=([BitConverter]::ToString($bytes)).Replace('-','').ToLowerInvariant()
$dataDirectory=Join-Path $root 'data/native-system'
$selection=[ordered]@{enabled=$true;protocol='Magic.System.Native/1';schemaVersion=2;mode='validation';owner=$root;manifest=('versions/'+$VersionId+'/native-system.json');manifestSha256=$manifestSha;packageFamily=$family;packageVersion=[string]$package.Version;dataDirectory=$dataDirectory;nonce=$nonce;acceptanceMode='continuous';createdUtc=[DateTimeOffset]::UtcNow.ToString('o');source='tools/dev/select-native-validation.ps1'}
$selectionPath=Join-Path $root 'runtime/system/selection.json'
[void][IO.Directory]::CreateDirectory((Split-Path $selectionPath))
[IO.File]::WriteAllText($selectionPath,($selection|ConvertTo-Json -Depth 5),$utf8)
if($Authorize){
 $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
 $permit=[ordered]@{protocol='Magic.System.Native/1';nonce=$nonce;userSid=$sid;acceptanceMode='continuous';durationSeconds=$null;expiresUtc=$null;authorizedUtc=[DateTimeOffset]::UtcNow.ToString('o');authorizedBy='tools/dev/select-native-validation.ps1'}
 $permitPath=Join-Path $root 'runtime/system/native-acceptance.json'
 [IO.File]::WriteAllText($permitPath,($permit|ConvertTo-Json -Depth 5),$utf8)
}
[pscustomobject]@{package=$package.PackageFullName;family=$family;installLocation=$code;manifest=$manifest;manifestSha256=$manifestSha;selection=$selectionPath;nonce=$nonce;authorized=[bool]$Authorize;files=$files.Count}|ConvertTo-Json -Depth 4
