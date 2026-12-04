# XR Net (Windows) indirici.
# Kullanim (PowerShell):  irm https://raw.githubusercontent.com/Xyronb1/XR-Net/main/install.ps1 | iex
# Son surumu GitHub'dan indirir, SHA-256 ozetini dogrular, Masaustune koyar ve calistirir.
# XR Net ilk acilista kendini Program Files'a kopyalar ve baslangica sabitler (yonetici izni ister).

$ErrorActionPreference = 'Stop'
$repo = 'Xyronb1/XR-Net'
$base = "https://github.com/$repo/releases/latest/download"

function Write-Step([string]$msg) { Write-Host "==> $msg" -ForegroundColor Cyan }

try {
    if ([Environment]::OSVersion.Version.Major -lt 10) {
        throw 'XR Net Windows 10 ve Windows 11 icindir.'
    }
    $arch = $env:PROCESSOR_ARCHITEW6432
    if (-not $arch) { $arch = $env:PROCESSOR_ARCHITECTURE }
    if ($arch -eq 'ARM64') { throw 'ARM islemcili Windows desteklenmiyor (GoodbyeDPI surucusu yok).' }

    # Eski Windows 10 kurulumlarinda PowerShell 5.1 varsayilan olarak TLS 1.2 kullanmayabilir.
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $ProgressPreference = 'SilentlyContinue'   # 5.1'de ilerleme cubugu indirmeyi cok yavaslatir

    $desktop = [Environment]::GetFolderPath('Desktop')
    $exe = Join-Path $desktop 'XRNet.exe'
    $tmp = Join-Path $env:TEMP ('XRNet-' + [Guid]::NewGuid().ToString('N') + '.exe')

    Write-Step 'XR Net indiriliyor'
    Invoke-WebRequest -Uri "$base/XRNet.exe" -OutFile $tmp -UseBasicParsing
    $sums = (Invoke-WebRequest -Uri "$base/SHA256SUMS.txt" -UseBasicParsing).Content
    if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }

    Write-Step 'Dosya dogrulaniyor (SHA-256)'
    $line = ($sums -split "`n") | Where-Object { $_ -match '\sXRNet\.exe\s*$' } | Select-Object -First 1
    if (-not $line) { throw 'SHA256SUMS.txt icinde XRNet.exe bulunamadi.' }
    $want = ($line -split '\s+')[0].ToUpperInvariant()
    $got = (Get-FileHash -Path $tmp -Algorithm SHA256).Hash
    if ($got -ne $want) {
        Remove-Item $tmp -Force
        throw "Ozet tutmuyor (beklenen $want, gelen $got). Dosya bozuk ya da degistirilmis; calistirilmadi."
    }

    try { Move-Item -Path $tmp -Destination $exe -Force }
    catch {
        # Masaustundeki eski kopya su an aciksa uzerine yazilamaz: yanina kaydet.
        $exe = Join-Path $desktop 'XRNet-yeni.exe'
        Move-Item -Path $tmp -Destination $exe -Force
    }
    Write-Step "Masaustune kaydedildi: $exe"

    Write-Step 'XR Net aciliyor (yonetici izni isteyecek)'
    Start-Process -FilePath $exe
    Write-Host ''
    Write-Host 'Tamam. Pencerede AC tusuna bas; uygun yontemi XR Net kendisi bulur.' -ForegroundColor Green
}
catch {
    Write-Host ''
    Write-Host ("Hata: " + $_.Exception.Message) -ForegroundColor Red
    Write-Host "Elle indirmek icin: https://github.com/$repo/releases/latest"
}
