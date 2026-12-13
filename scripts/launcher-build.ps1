# Windows x64. Keep the running desktop and its worker untouched.
[CmdletBinding()]
param([switch]$DownloadModels)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $out = Join-Path $PWD 'target\launcher'
    $expected = @('bitburrow.exe', 'BitBurrow.Engine.exe', 'Models', 'Models\explicit.onnx', 'Models\motorcycles.onnx')
    # Never package data left by an earlier run, and never clean a user-selected path.
    foreach ($path in @('target', $out, "$out\Models")) {
        if ((Test-Path -LiteralPath $path) -and ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Build directories cannot be links: $path"
        }
    }
    New-Item -ItemType Directory -Force -Path "$out\Models" | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $out -Force -Recurse) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $expected -cnotcontains $item.FullName.Substring($out.Length + 1)) {
            throw "Unexpected staging entry: $($item.FullName). Inspect target\launcher before retrying."
        }
    }
    # Reuse the engine's exact model URLs and SHA-256 pins. Downloads stay in staging.
    $source = Get-Content -Raw -LiteralPath 'src\Models.cs'
    foreach ($model in @('Adult', 'Bike')) {
        $filename = [regex]::Match($source, "$model" + '=Path.Combine\(Folder,"([a-z]+\.onnx)"\)').Groups[1].Value
        $digest = [regex]::Match($source, "$model" + 'Hash="([a-f0-9]{64})"').Groups[1].Value
        $url = [regex]::Match($source, 'Get\(' + $model + ',\w+Hash,"(https://huggingface\.co/[^"]+)"\)').Groups[1].Value
        if (!$digest -or !$url -or $expected -cnotcontains "Models\$filename") { throw "Cannot resolve $model from src\Models.cs." }
        $dest = "$out\Models\$filename"
        $local = Join-Path $PWD "Models\$filename"
        if (Test-Path -LiteralPath $local -PathType Leaf) {
            Copy-Item -LiteralPath $local -Destination $dest -Force
        } elseif ($DownloadModels) {
            Invoke-WebRequest -Uri $url -OutFile $dest -UseBasicParsing
        } else {
            throw "Missing $local. Run scripts\launcher-build.ps1 -DownloadModels to fetch verified weights."
        }
        if ((Get-FileHash -LiteralPath $dest -Algorithm SHA256).Hash -ne $digest) { throw "Model checksum mismatch: $filename" }
        Write-Host "Verified $filename"
    }
    & .\build.ps1 -OutputFile "$out\bitburrow.exe"
    foreach ($file in 'bitburrow.exe','BitBurrow.Engine.exe') {
        $reader = [IO.BinaryReader]::new([IO.File]::OpenRead("$out\$file"))
        try {
            $reader.BaseStream.Position = 0x3c
            $reader.BaseStream.Position = $reader.ReadInt32() + 4
            if ($reader.ReadUInt16() -ne 0x8664) { throw "$file must be a Windows x64 executable." }
        } finally { $reader.Dispose() }
    }
    Write-Host "Portable build: $out"
} finally { Pop-Location }
