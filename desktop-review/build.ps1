$ErrorActionPreference='Stop'
Set-Location $PSScriptRoot
$framework="$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs=@('System','System.Core','System.Xml','WPF\PresentationFramework','WPF\PresentationCore','WPF\WindowsBase','System.Xaml') | ForEach-Object { "/r:$framework\$_.dll" }
$args2=@('/nologo','/platform:x64','/resource:..\src\Main.xaml,Main.xaml','/win32icon:..\src\bitburrow.ico','Preview.cs','..\src\Badge.cs')
& "$framework\csc.exe" /target:winexe /out:BitBurrow-Design.exe @refs @args2
if ($LASTEXITCODE) {throw 'Build failed'}
New-Item -ItemType Directory -Force -Path Screens | Out-Null
& "$framework\csc.exe" /target:exe /define:RENDER /out:Render.exe @refs @args2
if ($LASTEXITCODE) {throw 'Build failed'}
.\Render.exe
if ($LASTEXITCODE) {throw 'Render failed'}
Get-ChildItem Screens | Select-Object Name,Length
