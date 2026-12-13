$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
$framework = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs = 'System','System.Core','System.Xml','System.Xaml','System.Windows.Forms','System.Drawing','WPF\PresentationFramework','WPF\PresentationCore','WPF\WindowsBase' | ForEach-Object { "/r:$framework\$_.dll" }
& "$framework\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:..\..\src\bitburrow.ico /out:BitBurrow-Dashboard-Preview-1.exe @refs Preview.cs
if ($LASTEXITCODE) {throw 'Dashboard preview build failed'}
