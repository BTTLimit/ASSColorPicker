param([string]$Version = "1.9.6")
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$dist = Join-Path $root "dist"
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dist | Out-Null

$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR "Microsoft.NET\Framework\v4.0.30319\csc.exe" }
if (-not (Test-Path $csc)) { throw "csc.exe not found (.NET Framework 4.x required)" }

& $csc /nologo /target:winexe /platform:anycpu /optimize+ /win32icon:"$root\icon.ico" /out:"$dist\ASSColorPicker.exe" "$root\src\Launcher.cs"
if ($LASTEXITCODE -ne 0) { throw "Launcher build failed" }
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /out:"$dist\MagnifierPicker.exe" "$root\src\Magnifier.cs"
if ($LASTEXITCODE -ne 0) { throw "Magnifier build failed" }

Copy-Item "$root\ASSColorPicker.html" $dist -Force
Copy-Item "$root\MagnifierPicker.ps1" $dist -Force
Copy-Item "$root\magnifier.ini" $dist -Force
Copy-Item "$root\*.bat" $dist -Force
Copy-Item "$root\README.md" $dist -Force

$zip = Join-Path $root "ASSColorPicker-v$Version.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$dist\*" -DestinationPath $zip -CompressionLevel Optimal
Write-Host "built: $zip"
