param([switch]$Tests, [string]$OutputFile='bitburrow.exe', [switch]$Legacy, [switch]$EngineOnly)
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$framework = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$references = @('System','System.Core','System.Xml','System.Runtime','System.Runtime.InteropServices.WindowsRuntime','System.Runtime.WindowsRuntime','System.Drawing','System.Windows.Forms','System.IO.Compression','System.Xml.Linq','WPF\PresentationFramework','WPF\PresentationCore','WPF\WindowsBase','System.Xaml') | ForEach-Object { "/r:$framework\$_.dll" }
$winmd = 'Foundation','Storage','Graphics','Media','AI','Globalization','Data','System','UI','Devices','Security','ApplicationModel' | ForEach-Object { "$env:windir\System32\WinMetadata\Windows.$_.winmd" }
if ($winmd | Where-Object { !(Test-Path -LiteralPath $_) }) {
    # Windows Server runners may only carry the SDK's combined metadata.
    $sdk = Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Windows Kits\10\UnionMetadata\10.*\Windows.winmd" | Sort-Object FullName | Select-Object -Last 1
    if (!$sdk) { throw 'Windows SDK metadata is required to build the scan engine.' }
    $winmd = $sdk.FullName
}
$references += $winmd | ForEach-Object { "/r:$_" }
$help = @("/resource:bitburrow-Guide.html,Guide.html","/resource:src\Organize.xaml,Organize.xaml")
$sources = @((Get-ChildItem src\*.cs).FullName)
if ($Tests) {
    & "$framework\csc.exe" /nologo /platform:x64 /target:exe /define:TEST /main:Tests @help /resource:src\Main.xaml,Main.xaml /out:Tests.exe @references @sources tests\Tests.cs
    if ($LASTEXITCODE) { throw 'Test build failed.' }
    & .\Tests.exe
    if ($LASTEXITCODE) { throw 'Tests failed.' }
} elseif ($Legacy) {
    if ($OutputFile -eq 'bitburrow.exe') { $OutputFile='bitburrow-legacy.exe' }
    & "$framework\csc.exe" /nologo /platform:x64 /target:winexe @help /win32icon:src\bitburrow.ico /optimize+ "/out:$OutputFile" /resource:src\Main.xaml,Main.xaml @references @sources
    if ($LASTEXITCODE) { throw 'Build failed.' }
} else {
    if (![IO.Path]::IsPathRooted($OutputFile)) { $OutputFile=Join-Path $PSScriptRoot $OutputFile }
    $OutputFile=[IO.Path]::GetFullPath($OutputFile)
    $dir=Split-Path -Parent $OutputFile
    New-Item -ItemType Directory -Force -Path $dir, "$PSScriptRoot\target" | Out-Null
    $metadata = cargo metadata --format-version 1 --no-deps --locked --offline | ConvertFrom-Json
    if ($LASTEXITCODE -or !$metadata.packages[0].version) { throw 'Cannot read the Cargo package version.' }
    $version = $metadata.packages[0].version
    $numeric = ($version -split '-')[0] + '.0'
    $assembly = (Get-Content src\AssemblyInfo.cs -Raw) -replace '(Assembly(File)?Version\(")[^"]+', ('${1}' + $numeric) -replace '(AssemblyInformationalVersion\(")[^"]+', ('${1}' + $version)
    Set-Content -LiteralPath target\EngineVersion.cs -Value $assembly -Encoding utf8
    $sources = $sources | Where-Object { (Split-Path -Leaf $_) -ne 'AssemblyInfo.cs' }
    & "$framework\csc.exe" /nologo /target:exe /main:Engine /win32icon:src\bitburrow.ico /platform:x64 /optimize+ /codepage:65001 /out:target\BitBurrow.Engine.exe /r:System.Web.Extensions.dll @references @sources target\EngineVersion.cs desktop\Engine.cs
    if ($LASTEXITCODE) { throw 'Engine build failed.' }
    if ($EngineOnly) { return }
    $rc=Get-ChildItem "$([Environment]::GetFolderPath('ProgramFilesX86'))\Windows Kits\10\bin\*\x64\rc.exe" -ErrorAction SilentlyContinue | Sort-Object FullName | Select-Object -Last 1
    if ($rc) { $env:BITBURROW_RC=$rc.FullName }
    cargo build --release --locked --offline
    if ($LASTEXITCODE) { throw 'Rust desktop build failed.' }
    if ($dir -eq $PSScriptRoot -and (Test-Path -LiteralPath $OutputFile) -and !(Test-Path -LiteralPath "$dir\bitburrow-before-egui.exe")) {
        Copy-Item -LiteralPath $OutputFile -Destination "$dir\bitburrow-before-egui.exe"
    }
    Copy-Item -LiteralPath target\BitBurrow.Engine.exe -Destination "$dir\BitBurrow.Engine.exe" -Force
    Copy-Item -LiteralPath target\release\bitburrow.exe -Destination $OutputFile -Force
    # Without the models every photo and video is held for review.
    if ($dir -ne $PSScriptRoot -and (Test-Path -LiteralPath Models\explicit.onnx) -and (Test-Path -LiteralPath Models\motorcycles.onnx)) {
        New-Item -ItemType Directory -Force -Path "$dir\Models" | Out-Null
        Copy-Item -LiteralPath Models\explicit.onnx, Models\motorcycles.onnx -Destination "$dir\Models" -Force
    }
    if (!(Test-Path -LiteralPath "$dir\Models\explicit.onnx") -or !(Test-Path -LiteralPath "$dir\Models\motorcycles.onnx")) {
        Write-Warning "No detection models in $dir\Models. Photos and videos will be held for review."
    }
    Write-Output "Rust + egui desktop built at $OutputFile"
}

