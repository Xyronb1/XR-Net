<#
.SYNOPSIS
  Yayın dosyalarını hazırlar: update.json (hangi platformda hangi sürüm var), imzası ve SHA256SUMS.txt.
.DESCRIPTION
  Programlar update.json'a bakıp güncelleme önerir, imzası tutmazsa hiçbir şey indirmez. Sürüm numaralarını derlenmiş
  dosyaların içinden okur; elle yazılan sadece notlardır (tools\surum-notlari.json).
  Özel anahtar repoda DEĞİL: %USERPROFILE%\AndroidBuild\keys\xr-net-update.xml (başka yerdeyse XR_UPDATE_KEY).
.PARAMETER Tag
  GitHub sürüm etiketi, ör. v1.4.0. Dosyalar bu etiketin altından indirilir.
.PARAMETER Dir
  XRNet.exe, xrnet-linux.tar.gz ve XRNet.apk'nin durduğu klasör (varsayılan bin).
.PARAMETER FirstUpdate
  Yayında henüz update.json yoksa ver (sadece bir kez, v1.4.0'da). Verilmezse ve dosya bulunamazsa betik durur: güncelleme
  geçmişi sıfırlanırsa programlar kaç güncelleme atlandığını yanlış sayar.
.PARAMETER Publish
  Hazırlayınca GitHub'da sürümü de açar (gh gerekir). Verilmezse sadece dosyalar üretilir.
.EXAMPLE
  .\tools\yayinla.ps1 -Tag v1.4.0
#>
param(
    [Parameter(Mandatory = $true)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag,
    [string]$Dir,
    [string]$Notes,
    [string]$ReleaseText,
    [switch]$FirstUpdate,
    [switch]$Publish
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not $Dir) { $Dir = Join-Path $root 'bin' }
if (-not $Notes) { $Notes = Join-Path $PSScriptRoot 'surum-notlari.json' }
$keyFile = if ($env:XR_UPDATE_KEY) { $env:XR_UPDATE_KEY } else { Join-Path $env:USERPROFILE 'AndroidBuild\keys\xr-net-update.xml' }
$repo = 'Xyronb1/XR-Net'
$utf8 = New-Object System.Text.UTF8Encoding $false

function Stop-Script([string]$message) { Write-Host "HATA: $message" -ForegroundColor Red; exit 1 }

function Get-ApkVersion([string]$apk) {
    # Sürüm, APK'yi üreten derlemenin yanındaki bilgiden okunur; dosyanın gerçekten o derleme olduğu özetle doğrulanır
    $out = Join-Path $root 'android\app\build\outputs\apk\release'
    $built = Join-Path $out 'app-release.apk'
    if (-not (Test-Path $built)) { Stop-Script "Android derlemesi yok: $built" }
    if ((Get-FileHash $built).Hash -ne (Get-FileHash $apk).Hash) { Stop-Script "$apk son Android derlemesi değil; app-release.apk'yi üstüne kopyala." }
    $e = (Get-Content (Join-Path $out 'output-metadata.json') -Raw | ConvertFrom-Json).elements[0]
    return @{ version = $e.versionName; code = [int]$e.versionCode }
}

function Get-LinuxVersion([string]$tar) {
    $text = (& "$env:WINDIR\System32\tar.exe" -xOzf $tar 'xrnet-linux/xrnet/__init__.py') -join "`n"
    if ($LASTEXITCODE -ne 0 -or $text -notmatch 'VERSION\s*=\s*"([\d.]+)"') { Stop-Script "Linux sürümü okunamadı: $tar" }
    return @{ version = $Matches[1] }
}

function Get-Published([System.Security.Cryptography.RSACryptoServiceProvider]$rsa) {
    # Yayındaki update.json. Güncelleme geçmişi oradan sürer; imzası tutmayan dosyaya güvenilmez
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    # Adres etiketle kurulur: GitHub 'latest' yönlendirmesini birkaç dakika önbellekte tutuyor, üst üste iki yayında eskisini verirdi
    $liveUrl = $env:XR_UPDATE_LIVE   # deneme sunucusu
    if (-not $liveUrl) {
        $latest = & gh api "repos/$repo/releases/latest" --jq .tag_name
        if ($LASTEXITCODE -ne 0 -or $latest -notmatch '^v[\d.]+$') { Stop-Script 'Son yayın öğrenilemedi (gh api).' }
        $liveUrl = "https://github.com/$repo/releases/download/$latest/update.json"
    }
    $web = New-Object Net.WebClient
    try {
        $raw = $web.DownloadData($liveUrl)
        $sig = [Convert]::FromBase64String($web.DownloadString("$liveUrl.sig").Trim())
    }
    catch {
        $e = $_.Exception.GetBaseException()
        $missing = $e -is [Net.WebException] -and $e.Response -and [int]$e.Response.StatusCode -eq 404
        if ($missing -and $FirstUpdate) { return $null }
        if ($missing) { Stop-Script "Yayında update.json yok: $liveUrl``
Bu ilk güncellemeyse -FirstUpdate ver." }
        Stop-Script "Yayındaki update.json okunamadı, geçmiş bilinmeden devam edilmez: $($e.Message)"
    }
    finally { $web.Dispose() }
    if (-not $rsa.VerifyData($raw, 'SHA256', $sig)) { Stop-Script "Yayındaki update.json'ın imzası tutmuyor: $liveUrl" }
    if ($FirstUpdate) { Stop-Script 'Yayında update.json var, -FirstUpdate verme: geçmiş sıfırlanırdı.' }
    return $utf8.GetString($raw) | ConvertFrom-Json
}

function Get-History($live, [string]$platform, $entry) {
    # Bugüne kadar yayınlanan sürümler, eskiden yeniye. Programlar atlanan güncellemeyi buradan sayar; 4. atlanan zorunludur.
    # Android sürüm koduna, diğerleri sürüm numarasına bakar
    $android = $platform -eq 'android'
    $new = if ($android) { $entry.code } else { $entry.version }
    if (-not $live) { return @($new) }
    $old = @($live.platforms.$platform.history)
    $toVersion = { param($v) if ($android) { [version]"$v.0" } else { [version]$v } }
    if ((& $toVersion $new) -lt (& $toVersion $old[-1])) { Stop-Script "$platform sürümü ($new) yayındakinden ($($old[-1])) eski." }
    return @(@($old | Where-Object { $_ -ne $new }) + $new | Select-Object -Last 20)
}

$files = [ordered]@{ windows = 'XRNet.exe'; linux = 'xrnet-linux.tar.gz'; android = 'XRNet.apk' }
foreach ($f in $files.Values) { if (-not (Test-Path (Join-Path $Dir $f))) { Stop-Script "Eksik: $(Join-Path $Dir $f)" } }
if (-not (Test-Path $keyFile)) { Stop-Script "İmza anahtarı yok: $keyFile" }
if (-not (Test-Path $Notes)) { Stop-Script "Sürüm notları yok: $Notes" }
if ($Publish) {
    if (-not $ReleaseText -or -not (Test-Path $ReleaseText)) { Stop-Script '-Publish için -ReleaseText (sürüm açıklaması, .md) ver.' }
    $commit = & git -C $root rev-parse HEAD
    if ((& git -C $root status --porcelain --untracked-files=no) -or $commit -ne (& git -C $root rev-parse origin/main)) { Stop-Script 'Önce commit + push: yayın GitHub''daki kodla aynı olmalı.' }
}
$notesData = [IO.File]::ReadAllText($Notes, $utf8) | ConvertFrom-Json

$versions = @{
    windows = @{ version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $Dir $files.windows)).Version.ToString(3) }
    linux   = Get-LinuxVersion (Join-Path $Dir $files.linux)
    android = Get-ApkVersion (Join-Path $Dir $files.android)
}
$platforms = [ordered]@{}
$sums = @()
$rsa = New-Object System.Security.Cryptography.RSACryptoServiceProvider (New-Object System.Security.Cryptography.CspParameters 24)
try {
    $rsa.PersistKeyInCsp = $false
    $rsa.FromXmlString([IO.File]::ReadAllText($keyFile))
    # Üç programın içindeki açık anahtar bu anahtarın eşi olmalı, yoksa kimse bu güncellemeyi kabul etmez
    $modulus = [Convert]::ToBase64String($rsa.ExportParameters($false).Modulus) -replace '\+', ''
    foreach ($src in 'src\Updater.cs', 'linux\xrnet\updater.py', 'android\app\src\main\java\com\xyron\xrnet\core\UpdateManifest.kt') {
        $code = [IO.File]::ReadAllText((Join-Path $root $src), $utf8) -replace '[\s"+()]', ''
        if (-not $code.Contains($modulus)) { Stop-Script "$src içindeki açık anahtar imza anahtarıyla eşleşmiyor." }
    }
    $live = Get-Published $rsa
    foreach ($p in $files.Keys) {
        $path = Join-Path $Dir $files[$p]
        $hash = (Get-FileHash $path -Algorithm SHA256).Hash.ToLower()
        $sums += "$hash  $($files[$p])"
        $entry = [ordered]@{ version = $versions[$p].version }
        if ($versions[$p].code) { $entry.code = $versions[$p].code }
        $entry.file = $files[$p]; $entry.size = (Get-Item $path).Length; $entry.sha256 = $hash
        $entry.notes = @($notesData.$p | Where-Object { $_ })
        if ($entry.notes.Count -eq 0) { Stop-Script "$p için sürüm notu yok ($Notes)" }
        $entry.history = @(Get-History $live $p $entry)
        $platforms[$p] = $entry
    }
    $bytes = $utf8.GetBytes(([ordered]@{ format = 1; tag = $Tag; platforms = $platforms } | ConvertTo-Json -Depth 6))
    $sig = $rsa.SignData($bytes, 'SHA256')
}
finally { $rsa.Dispose() }

[IO.File]::WriteAllBytes((Join-Path $Dir 'update.json'), $bytes)
[IO.File]::WriteAllText((Join-Path $Dir 'update.json.sig'), [Convert]::ToBase64String($sig) + "`n", $utf8)
[IO.File]::WriteAllText((Join-Path $Dir 'SHA256SUMS.txt'), ($sums -join "`n") + "`n", $utf8)
foreach ($p in $platforms.Keys) { '{0,-8} {1,-8} {2,10:N0} bayt  geçmiş: {3}' -f $p, $platforms[$p].version, $platforms[$p].size, ($platforms[$p].history -join ' ') }
"OK  $Dir\update.json (imzalı), SHA256SUMS.txt"

if ($Publish) {
    $assets = @($files.Values) + 'update.json', 'update.json.sig', 'SHA256SUMS.txt' | ForEach-Object { Join-Path $Dir $_ }
    # Önce taslak: dosyaların hepsi yüklenmeden "latest" olursa programlar yarım sürümü görürdü
    & gh release create $Tag @assets --draft --target $commit --title "XR Net $($platforms.windows.version) · Android $($platforms.android.version)" --notes-file $ReleaseText
    if ($LASTEXITCODE -ne 0) { Stop-Script 'gh release create başarısız.' }
    & gh release edit $Tag --draft=false --latest
    if ($LASTEXITCODE -ne 0) { Stop-Script "Taslak yayına alınamadı: gh release edit $Tag --draft=false" }
}
