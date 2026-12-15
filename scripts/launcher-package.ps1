<#
.SYNOPSIS
  Packages a built app folder for App Suite Launcher: <id>-<version>-win-x64.zip + SHA256SUMS.txt
  (+ launcher-entry.json). Works in Windows PowerShell 5.1 and PowerShell 7, locally and in CI.
  Contract: app-suite-launcher/docs/app-contract.md

.EXAMPLE
  ./scripts/launcher-package.ps1 -Id my-app -Version 1.2.0 -SourceDir dist/win-unpacked -Exe MyApp.exe -OutDir dist-launcher
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Id,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $SourceDir,
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $OutDir,
    [string] $AssetPattern = '{id}-{version}-win-x64.zip',
    [string] $Name,
    [string] $Tagline,
    [string] $Repo,
    [string] $Publisher,
    [string] $Color
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Fail([string] $message) { throw "launcher-package: $message" }

# --- Inputs (same rules as the launcher's catalog check) ---
if ($Id.Length -gt 40 -or $Id -cnotmatch '^[a-z0-9]+(-[a-z0-9]+)*$') { Fail "id '$Id' must be 1-40 lowercase letters, digits and single inner hyphens" }
$Version = $Version -replace '^[vV]', ''
# Strict SemVer, ASCII digits only, no leading zeros, no build metadata (+...): the launcher must parse every tag it publishes.
$num = '(0|[1-9][0-9]*)'
$pre = "($num|[0-9]*[A-Za-z-][0-9A-Za-z-]*)"
if ($Version -cnotmatch "^$num\.$num\.$num(-$pre(\.$pre)*)?$") { Fail "version '$Version' is not plain SemVer (e.g. 1.2.0 or 1.2.0-beta.1; no leading zeros, no '+build')" }
$exeRel = $Exe -replace '\\', '/'
if ($exeRel -notmatch '\.exe$' -or $exeRel.StartsWith('/') -or $exeRel -match '(^|/)\.{1,2}(/|$)' -or $exeRel -match ':') { Fail "exe '$Exe' must be a relative path ending in .exe, without '.' or '..'" }
if ($AssetPattern -notmatch '\{version\}' -or $AssetPattern -notmatch '\.zip$') { Fail "asset pattern must contain {version} and end in .zip" }

$source = (Resolve-Path -LiteralPath $SourceDir -ErrorAction SilentlyContinue)
if (-not $source) { Fail "source folder '$SourceDir' does not exist - build the app first" }
$source = $source.ProviderPath
if (-not (Test-Path -LiteralPath (Join-Path $source $exeRel) -PathType Leaf)) { Fail "'$exeRel' not found in '$source'" }

# --- Package content checks ---
$all = @(Get-ChildItem -LiteralPath $source -Recurse -Force)
$links = @($all | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint })
if ($links.Count -gt 0) { Fail "links/junctions are not allowed in a package: $($links[0].FullName)" }
$secrets = @($all | Where-Object { -not $_.PSIsContainer -and $_.Name -match '^\.env(\..+)?$' -and $_.Name -ne '.env.example' })
if ($secrets.Count -gt 0) { Fail "refusing to package a secrets file: $($secrets[0].FullName)" }
$top = @(Get-ChildItem -LiteralPath $source -Force | ForEach-Object Name)
if ($top.Count -eq 0) { Fail "source folder is empty" }
# Windows' tar stores non-ASCII names in the wrong code page (or crashes), so only printable ASCII names are packaged.
$prefix = $source.TrimEnd('\') + '\'
$files = @($all | Where-Object { -not $_.PSIsContainer } | ForEach-Object { $_.FullName.Substring($prefix.Length).Replace('\', '/') })
foreach ($item in $all) {
    $rel = $item.FullName.Substring($prefix.Length)
    if ($rel -cnotmatch '^[\x20-\x7E]+$') { Fail "file name must be plain ASCII (rename it): $rel" }
}
$badTop = @($top | Where-Object { $_.StartsWith('@') })
if ($badTop.Count -gt 0) { Fail "a top-level name may not start with '@' (tar reads it as a list file): $($badTop[0])" }
# The exe path must match the real file's casing, because the launcher looks it up exactly.
if ($files -cnotcontains $exeRel) {
    $real = @($files | Where-Object { $_ -eq $exeRel })
    if ($real.Count -gt 0) { Fail "exe '$exeRel' differs in case from the real file '$($real[0])' - use the exact name" }
    Fail "'$exeRel' is not a file in '$source'"
}

# --- Zip (Windows' bsdtar writes '/'-separated entries; Compress-Archive in 5.1 does not) ---
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$out = (Resolve-Path -LiteralPath $OutDir).ProviderPath
$asset = $AssetPattern.Replace('{id}', $Id).Replace('{version}', $Version)
$zip = Join-Path $out $asset
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
$tar = Join-Path $env:SystemRoot 'System32\tar.exe'
if (-not (Test-Path -LiteralPath $tar)) { Fail "Windows tar.exe not found (needs Windows 10 1803+)" }
& $tar -a -c -f $zip -C $source @top
if ($LASTEXITCODE -ne 0) { Fail "tar failed with exit code $LASTEXITCODE" }

# --- Verify the zip the way the launcher will read it ---
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    $names = @($archive.Entries | ForEach-Object FullName)
} finally { $archive.Dispose() }
foreach ($n in $names) {
    if ($n.Contains('\') -or $n.StartsWith('/') -or $n -match '(^|/)\.\.(/|$)' -or $n -match '^[A-Za-z]:') { Fail "unsafe zip entry '$n'" }
}
if ($names -cnotcontains $exeRel) { Fail "zip has no entry '$exeRel' (entries start: $($names | Select-Object -First 5))" }
# Every source file must be in the zip under exactly the same name, and nothing else.
$zipFiles = @($names | Where-Object { -not $_.EndsWith('/') })
$srcSet = New-Object 'System.Collections.Generic.HashSet[string]' ([string[]]$files), ([StringComparer]::Ordinal)
$zipSet = New-Object 'System.Collections.Generic.HashSet[string]' ([string[]]$zipFiles), ([StringComparer]::Ordinal)
$missing = @($files | Where-Object { -not $zipSet.Contains($_) })
$extra = @($zipFiles | Where-Object { -not $srcSet.Contains($_) })
if ($missing.Count -gt 0 -or $extra.Count -gt 0) { Fail "zip does not match the source folder (missing: $($missing | Select-Object -First 3); unexpected: $($extra | Select-Object -First 3))" }

# --- Checksums: '<lowercase hex>  <name>' + LF, UTF-8 without BOM ---
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
$sumsPath = Join-Path $out 'SHA256SUMS.txt'
$utf8 = New-Object System.Text.UTF8Encoding($false)
[IO.File]::WriteAllText($sumsPath, "$hash  $asset`n", $utf8)

# Preserve the app manifest, including optional fields such as features and platforms.
# The launcher derives identity from the repository, so legacy identity fields may be absent.
$manifest = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot '..\launcher-entry.json') | ConvertFrom-Json
$entry = [ordered]@{}
foreach ($property in $manifest.PSObject.Properties) {
    $entry[$property.Name] = $property.Value
}
if (($entry['id'] -and $entry['id'] -cne $Id) -or ($entry['exe'] -and $entry['exe'] -cne $exeRel)) {
    Fail 'Manifest ID or executable does not match the package.'
}
$entry['exe'] = $exeRel
$overrides = @{ name=$Name; tagline=$Tagline; repo=$Repo; publisher=$Publisher; color=$Color }
foreach ($key in $overrides.Keys) {
    if (![string]::IsNullOrWhiteSpace($overrides[$key])) { $entry[$key] = $overrides[$key] }
}
if ($AssetPattern -ne '{id}-{version}-win-x64.zip') { $entry['asset_pattern'] = $AssetPattern }
[IO.File]::WriteAllText((Join-Path $out 'launcher-entry.json'), ($entry | ConvertTo-Json -Depth 20) + "`n", $utf8)

$sizeMb = [math]::Round((Get-Item -LiteralPath $zip).Length / 1MB, 1)
Write-Host "Package:   $zip ($sizeMb MB, $($names.Count) entries)"
Write-Host "Checksums: $sumsPath"
Write-Host "Entry:     $(Join-Path $out 'launcher-entry.json')"
