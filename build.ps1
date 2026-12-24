<#
.SYNOPSIS
  XR Net'i .NET Framework 4.x'in dahili csc.exe'si ile derler (ek kurulum gerekmez).
.PARAMETER Preview
  Yönetici istemeyen test sürümü üretir (bin\XRNet-preview.exe). Ekran görüntüsü ve selftest için.
#>
param([switch]$Preview)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { Write-Error "csc.exe bulunamadi: $csc"; exit 1 }

$gdpi = Join-Path $root 'vendor\gdpi'
foreach ($f in 'goodbyedpi.exe', 'WinDivert.dll', 'WinDivert64.sys') {
    if (-not (Test-Path (Join-Path $gdpi $f))) { Write-Error "Eksik: vendor\gdpi\$f"; exit 1 }
}
$gdpi32 = Join-Path $root 'vendor\gdpi32'
foreach ($f in 'goodbyedpi.exe', 'WinDivert.dll', 'WinDivert32.sys') {
    if (-not (Test-Path (Join-Path $gdpi32 $f))) { Write-Error "Eksik: vendor\gdpi32\$f"; exit 1 }
}
foreach ($f in 'logo.ico', 'logo256.png') {
    if (-not (Test-Path (Join-Path $root "assets\$f"))) { Write-Error "Eksik: assets\$f (tools\make-icon.ps1 calistir)"; exit 1 }
}

$out = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$level = if ($Preview) { 'asInvoker' } else { 'requireAdministrator' }
$exe = if ($Preview) { Join-Path $out 'XRNet-preview.exe' } else { Join-Path $out 'XRNet.exe' }

$manifest = Join-Path $env:TEMP "xrnet-$level.manifest"
(Get-Content (Join-Path $root 'src\app.manifest') -Raw -Encoding UTF8).Replace('__LEVEL__', $level) |
    Set-Content -Path $manifest -Encoding UTF8

$fonts = Get-ChildItem (Join-Path $root 'assets\fonts') -Filter *.ttf | ForEach-Object { "/resource:`"$($_.FullName)`",font.$($_.Name)" }
$sources = Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { '"' + $_.FullName + '"' }
$cscArgs = @(
    '/nologo', '/target:winexe', '/platform:anycpu', '/optimize+', '/codepage:65001', '/warn:4',
    "/out:`"$exe`"",
    "/win32icon:`"$(Join-Path $root 'assets\logo.ico')`"",
    "/win32manifest:`"$manifest`"",
    '/reference:System.dll', '/reference:System.Core.dll', '/reference:System.Drawing.dll',
    '/reference:System.Windows.Forms.dll', '/reference:System.Web.Extensions.dll', '/reference:System.ServiceProcess.dll',
    "/resource:`"$gdpi\goodbyedpi.exe`",gdpi.goodbyedpi.exe",
    "/resource:`"$gdpi\WinDivert.dll`",gdpi.WinDivert.dll",
    "/resource:`"$gdpi\WinDivert64.sys`",gdpi.WinDivert64.sys",
    "/resource:`"$gdpi32\goodbyedpi.exe`",gdpi32.goodbyedpi.exe",
    "/resource:`"$gdpi32\WinDivert.dll`",gdpi32.WinDivert.dll",
    "/resource:`"$gdpi32\WinDivert32.sys`",gdpi32.WinDivert32.sys",
    "/resource:`"$(Join-Path $root 'assets\logo.ico')`",app.logo.ico",
    "/resource:`"$(Join-Path $root 'assets\logo256.png')`",app.logo256.png"
) + $fonts + $sources

& $csc @cscArgs
$code = $LASTEXITCODE
Remove-Item $manifest -ErrorAction SilentlyContinue
if ($code -ne 0) { Write-Error "Derleme basarisiz (kod $code)"; exit $code }
$size = (Get-Item $exe).Length
if ($size -eq 0) { Write-Error 'Cikti 0 byte'; exit 1 }
Write-Output ("OK  {0}  ({1:N0} KB)" -f $exe, ($size / 1KB))
