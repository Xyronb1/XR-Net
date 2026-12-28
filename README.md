<div align="center">

<a id="top"></a>

<img src="assets/readme/banner.png" alt="XR Net: tek tuşla erişim engeli aşma ve ağ hızlandırma" width="100%" />

<br />

**Engelli sitelere tek tuşla erişim ve 35 ayarlık ağ hızlandırma.<br />Windows 10, Windows 11, Linux ve Android için; ayar bilgisi gerektirmez.**

<br />

<a href="#-kurulum"><img src="https://img.shields.io/badge/indir-windows%20%7C%20linux%20%7C%20android-ffffff?style=for-the-badge&labelColor=000000" alt="İndir" /></a>
<a href="#-nasıl-çalışır"><img src="https://img.shields.io/badge/nasıl-çalışır%3F-ffffff?style=for-the-badge&labelColor=000000" alt="Nasıl çalışır?" /></a>

<br /><br />

<a href="../../releases/latest"><img src="https://img.shields.io/github/v/release/Xyronb1/XR-Net?style=flat-square&color=000000&label=s%C3%BCr%C3%BCm&logo=github&logoColor=white" alt="Son sürüm" /></a>
<img src="https://img.shields.io/badge/Windows-10%20%7C%2011-000000?style=flat-square&logo=windows&logoColor=white" alt="Windows 10 ve 11" />
<img src="https://img.shields.io/badge/Linux-Pardus%20%7C%20Debian%20%7C%20Ubuntu%20%7C%20Fedora%20%7C%20Arch-000000?style=flat-square&logo=linux&logoColor=white" alt="Linux" />
<img src="https://img.shields.io/badge/Android-5.0%2B-000000?style=flat-square&logo=android&logoColor=white" alt="Android 5.0 ve üstü" />
<img src="https://img.shields.io/badge/hızlandırma-35%20%2B%2035%20ayar-000000?style=flat-square" alt="35 + 35 hızlandırma ayarı" />
<img src="https://img.shields.io/badge/dil-Türkçe-000000?style=flat-square" alt="Türkçe" />
<img src="https://img.shields.io/badge/lisans-Apache--2.0-000000?style=flat-square" alt="Apache 2.0 lisansı" />

<br />

<a href="../../releases"><img src="https://img.shields.io/github/downloads/Xyronb1/XR-Net/XRNet.exe?displayAssetName=false&style=flat-square&color=000000&logo=windows&logoColor=white&label=Windows%20indirme" alt="Windows indirme sayısı" /></a>
<a href="../../releases"><img src="https://img.shields.io/github/downloads/Xyronb1/XR-Net/XRNet.apk?displayAssetName=false&style=flat-square&color=000000&logo=android&logoColor=white&label=Android%20indirme" alt="Android indirme sayısı" /></a>
<a href="../../releases"><img src="https://img.shields.io/github/downloads/Xyronb1/XR-Net/xrnet-linux.tar.gz?displayAssetName=false&style=flat-square&color=000000&logo=linux&logoColor=white&label=Linux%20indirme" alt="Linux indirme sayısı" /></a>

<br /><br />

[Neden XR Net?](#-neden-xr-net) ·
[Ekran görüntüleri](#-ekran-görüntüleri) ·
[Nasıl çalışır?](#-nasıl-çalışır) ·
[Kurulum](#-kurulum) ·
[Kullanım](#-kullanım) ·
[Hızlandırma](#-hızlandırma-ayarları) ·
[Desteklenen sistemler](#-desteklenen-sistemler) ·
[Güvenlik](#-güvenlik-ve-gizlilik) ·
[SSS](#-sık-sorulan-sorular)

</div>

<br />

## ✦ Neden XR Net?

Erişim engellerini aşan araçlar genelde bir klasör dolusu `.bat` dosyası, anlaşılmaz parametreler ve "hangisi bende çalışıyor?" denemeleriyle gelir. XR Net bu işi tek pencereye indirir:

- **Tek tuş.** **Aç**'a basarsın; XR Net senin hattında çalışan yöntemi gerçek bağlantı testiyle kendisi bulur ve hatırlar.
- **Ayar bilmen gerekmez.** Profil seçimi, DNS yönlendirmesi ve hız ayarları otomatik. İsteyen her şeyi elle de seçebilir.
- **Görünmeden çalışır.** Pencereyi kapatınca tepside (Linux'ta serviste) çalışmaya devam eder; bilgisayar açılınca erişimi kendisi açar.
- **Kayıp vermez, veriyorsa gösterir.** Pencerede son bir dakikanın gerçek gecikmesi ve paket kaybı durur. Bağlantı geciktiğinde çalışan bağlantı kesilmez, yedek yöntem onunla yarışır.
- **Kendini toparlar.** Açıkken bağlantıyı düzenli kontrol eder. İnternet gidip gelirse, bilgisayar uykudan dönerse ya da DNS takılırsa kendiliğinden düzeltir; Wi-Fi geç bağlansa bile gelince otomatik açılır.
- **Roblox görselleri yüklenir.** Oyun simgeleri ve avatarlar (`rbxcdn.com`), bazı DNS sunucuları bu adı eksik çözdüğü için boş kalabiliyordu; XR Net eksik cevap veren sunucuyu kullanmaz.
- **Discord sesli sohbeti takılmaz.** Bazı sağlayıcılar engelli adı 443 dışındaki bağlantı noktalarında da kesiyor ve arama "RTC bağlanıyor"da kalabiliyordu; XR Net o noktaları da kapsar.
- **Kendini günceller.** Yeni sürüm çıkınca haber verir; **Güncelle**'ye basınca indirir, imzasını doğrular, kurar ve bağlantıyı kaldığı yerden sürdürür.
- **Hızlandırır.** Windows ve Linux için ayrı ayrı seçilmiş, ağ performansına en çok etki eden 35'er genel ayar. Her biri tek tıkla uygulanır ve geri alınır.
- **İz bırakmaz.** Değiştirilen her ayarın eski değeri yedeklenir; "Geri al" ile sistem ilk haline döner.
- **Türkçe.** Arayüz ve hata mesajları baştan sona Türkçe.

<br />

## ✦ Ekran görüntüleri

### Windows

<table>
<tr>
<td width="50%"><img src="assets/readme/windows-erisim.png" alt="Windows: erişim açık" /><p align="center"><sub><b>Bağlantı</b>: tek tuş, hattın gecikmesi ve kaybı</sub></p></td>
<td width="50%"><img src="assets/readme/windows-hizlandir.png" alt="Windows: hızlandırma ayarları" /><p align="center"><sub><b>Hız</b>: hız testi ve 35 ağ ayarı</sub></p></td>
</tr>
<tr>
<td width="50%"><img src="assets/readme/windows-gelismis.png" alt="Windows: gelişmiş ayarlar" /><p align="center"><sub><b>Ayarlar</b>: otomatik, profil seçimi ya da özel parametre</sub></p></td>
<td width="50%"><img src="assets/readme/windows-kapali.png" alt="Windows: kapalı" /><p align="center"><sub>Kapalıyken şalter açık durur</sub></p></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="assets/readme/windows-guncelleme.png" alt="Windows: güncelleme ekranı" width="50%" /><p align="center"><sub>Yeni sürüm uyarısı: <b>Güncelle</b> ya da <b>Daha sonra</b></sub></p></td>
</tr>
</table>

### Linux (Pardus 25.2 üzerinde)

<table>
<tr>
<td width="50%"><img src="assets/readme/linux-erisim.png" alt="Linux: erişim açık" /><p align="center"><sub><b>Bağlantı</b>: aynı arayüz, tarayıcı penceresinde</sub></p></td>
<td width="50%"><img src="assets/readme/linux-hizlandir.png" alt="Linux: hızlandırma ayarları" /><p align="center"><sub><b>Hız</b>: hız testi ve 35 Linux ağ ayarı</sub></p></td>
</tr>
<tr>
<td colspan="2" align="center"><img src="assets/readme/linux-terminal.png" alt="Linux: terminalden kullanım" width="70%" /><p align="center"><sub>Terminalden de kullanılabilir: <code>xrnet status</code>, <code>xrnet on</code>, <code>xrnet off</code></sub></p></td>
</tr>
</table>

### Android

<img src="assets/readme/android.png" alt="Android: kapalı, açık, hız testi ve ayarlar" width="100%" />

<br />

## ✦ Nasıl çalışır?

### Engel nasıl uygulanır, XR Net nasıl aşar?

Türkiye'deki sağlayıcılar erişim engelini büyük oranda **DPI (derin paket incelemesi)** ile uygular. Bir siteye bağlandığında tarayıcının gönderdiği ilk şifreli paket, gidilen sitenin adını (SNI) açık metin olarak taşır. Sağlayıcının filtresi bu adı okur; ad engelli listedeyse bağlantıyı sıfırlar.

XR Net bu ilk paketi filtrenin okuyamayacağı şekilde gönderir: paketi site adının ortasından böler, gerekirse sahte bir paket ya da ters sıra kullanır. Filtre adı bütün olarak göremez ve bağlantıyı geçirir; karşıdaki sunucu ise parçaları sorunsuz birleştirir. Engel DNS üzerinden uygulanıyorsa sorgular, sağlayıcının karışmadığı bir porttan (Yandex DNS, 1253) sorulur.

<img src="assets/readme/nasil-calisir.png" alt="Engel nasıl çalışır ve XR Net nasıl aşar" width="100%" />

> [!NOTE]
> XR Net trafiği başka bir sunucuya taşımaz; bu bir VPN değildir. Bağlantıların doğrudan siteye gider, IP adresin değişmez ve hızın düşmez. Yalnızca ilk paketlerin şekli değişir.

### Aç'a bastığında ne olur?

<img src="assets/readme/akis.png" alt="Bağlantı akışı: son profil, bağlantı testi, sonuç, arka plan" width="100%" />

1. Son çalışan profil hemen açılır (ilk açılışta en sık çalışan **TR Standart + DNS**).
2. Engelli test sitelerine (`discord.com`, `roblox.com`) aynı anda gerçek şifreli bağlantı denenir; test en fazla 2,5 saniye sürer.
3. Siteler açıldıysa profil kaydedilir. Açılmadıysa sıradaki profil denenir (Windows'ta 14, Linux'ta 13 profil).
4. XR Net arka planda çalışmaya devam eder ve bir sonraki açılışta doğrudan çalışan profille başlar.

### İçeride ne var?

<img src="assets/readme/mimari.png" alt="Windows ve Linux sürümlerinin iç yapısı" width="100%" />

| | Windows | Linux |
|---|---|---|
| **Paket işleme** | [GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI) 0.2.3 + [WinDivert](https://github.com/basil00/WinDivert) sürücüsü, exe'nin içine gömülü | Yerel aracı (şeffaf proxy) + nftables / iptables yönlendirmesi |
| **DNS** | Motorun DNS yönlendirmesi → OpenDNS, Quad9 ya da Yandex (53 dışı port; tam cevap veren seçilir) | Yerel DNS yönlendirici → OpenDNS + Quad9, yedekte Yandex (53 dışı port) |
| **Arayüz** | Yerel WinForms penceresi + tepsi simgesi | `127.0.0.1:47820` adresinde yerel web arayüzü + `xrnet` komutu |
| **Açılışta başlama** | Görev Zamanlayıcı görevi (UAC sormadan, tepside) | systemd, OpenRC, runit ya da SysV servisi |
| **Hızlandırma** | netsh, kayıt defteri, güç planı (35 ayar) | sysctl (35 ayar), kalıcı dosya `/etc/sysctl.d/99-xrnet.conf` |
| **Bağımlılık** | Yok (Windows'taki .NET Framework 4 yeterli) | Python 3.6+ ve nftables ya da iptables (kurulum eksikse yükler) |

<br />

## ✦ Kurulum

### Windows 10 / 11

**PowerShell'i aç** (Başlat → "PowerShell" yaz → Enter) ve şu komutu yapıştır:

```powershell
irm https://raw.githubusercontent.com/Xyronb1/XR-Net/main/install.ps1 | iex
```

Komut son sürümü indirir, SHA-256 özetini doğrular, Masaüstüne `XRNet.exe` olarak kaydeder ve açar. Windows yönetici izni sorar; onaylaman yeterli.

<details>
<summary><b>Betik kullanmadan indirmek istersen</b></summary>

<br />

Sadece indirip açan tek satır:

```powershell
iwr https://github.com/Xyronb1/XR-Net/releases/latest/download/XRNet.exe -OutFile "$([Environment]::GetFolderPath('Desktop'))\XRNet.exe" -UseBasicParsing; Start-Process "$([Environment]::GetFolderPath('Desktop'))\XRNet.exe"
```

Ya da [Sürümler](../../releases/latest) sayfasından `XRNet.exe` dosyasını indirip çift tıkla. Dosyanın özetini kontrol etmek için:

```powershell
Get-FileHash .\XRNet.exe -Algorithm SHA256
```

Çıkan değer, sürüm sayfasındaki `SHA256SUMS.txt` ile aynı olmalı.

</details>

<details>
<summary><b>PowerShell yerine Komut İstemi (CMD) kullanmak istersen</b></summary>

<br />

Başlat → "cmd" yaz → Enter, sonra şunu yapıştır. Yukarıdaki PowerShell komutunun aynısını çalıştırır (indirir, özetini doğrular, Masaüstüne koyar, açar):

```bat
powershell -NoProfile -ExecutionPolicy Bypass -Command "irm https://raw.githubusercontent.com/Xyronb1/XR-Net/main/install.ps1 | iex"
```

PowerShell'e hiç dokunmadan, sadece Windows'la gelen `curl` ile indirip açmak için:

```bat
curl -fL -o "%USERPROFILE%\Desktop\XRNet.exe" https://github.com/Xyronb1/XR-Net/releases/latest/download/XRNet.exe && start "" "%USERPROFILE%\Desktop\XRNet.exe"
```

</details>

İlk açılışta XR Net kendini `C:\Program Files\XR Net` klasörüne kopyalar ve başlangıca sabitler. Masaüstündeki dosyayı sonradan silebilirsin.

### Linux

Terminali aç ve şu komutu yapıştır:

```bash
curl -fsSL https://github.com/Xyronb1/XR-Net/releases/latest/download/xrnet-linux.tar.gz | tar xz && cd xrnet-linux && sh install.sh
```

Sisteminde `curl` yoksa `wget` ile:

```bash
wget -qO- https://github.com/Xyronb1/XR-Net/releases/latest/download/xrnet-linux.tar.gz | tar xz && cd xrnet-linux && sh install.sh
```

**Flash bellekten ya da indirdiğin klasörden tıklayarak:** `XR Net Linux` klasörünü aç ve **XR Net Kur** simgesine çift tıkla. "Güvenilmeyen başlatıcı" uyarısı çıkarsa **Yine de çalıştır** (Launch Anyway) de. Bir terminal açılır, kurulumu yapar, masaüstüne kısayol koyar ve XR Net'i açar. Terminalden `sh XR-Net-Kur.sh` ile de aynı kurulum çalışır.

Kurulum yönetici şifreni **bir kez** sorar (sudo, doas ya da şifre penceresi). Sonra:

- Uygulama menüsünde ve masaüstünde **XR Net** simgesi oluşur; masaüstüne ayrıca çift tıklayınca açan **XR Net.sh** konur.
- XR Net servis olarak kurulur; bilgisayar açılınca arka planda başlar ve erişimi kendisi açar.
- Günlük kullanımda `sudo` gerekmez: simgeye tıklaman ya da terminale `xrnet` yazman yeterli.

<details>
<summary><b>Kurulum betiği ne yapar?</b></summary>

<br />

- Python 3.6 veya üstünü arar; yoksa dağıtımın paket yöneticisiyle kurar (apt, dnf, yum, zypper, pacman, apk, xbps, eopkg, urpmi, emerge).
- nftables ya da iptables yoksa aynı şekilde kurar.
- Dosyaları `/opt/xrnet` içine kopyalar, `xrnet` komutunu `/usr/local/bin` altına ekler.
- Sistemdeki başlatıcıyı algılar ve servisi ona göre kurar: systemd, OpenRC, runit ya da SysV.
- Arayüze sadece kurulumu yapan kullanıcının erişebilmesi için bir erişim anahtarı oluşturur.

</details>

### Android

**[⬇ XRNet.apk dosyasını indir](https://github.com/Xyronb1/XR-Net/releases/latest/download/XRNet.apk)** (doğrudan indirme bağlantısı, her zaman son sürüm)

1. Bağlantıyı telefonun tarayıcısında aç; `XRNet.apk` iner.
2. İnen dosyaya dokun. "Bilinmeyen uygulamalar" uyarısı çıkarsa **Ayarlar**'a gir, tarayıcın için **Bu kaynaktan izin ver**'i aç ve geri dön.
3. **Yükle**'ye dokun, sonra XR Net'i aç.
4. İlk açılışta gereken izinler arka arkaya sorulur: bildirim (Android 13+), VPN, pil kısıtlaması ve kendini güncelleyebilmesi için uygulama yükleme izni. Xiaomi, Redmi, Poco, Samsung, Huawei, Honor, Oppo, Realme, OnePlus, Vivo ve Asus telefonlarda markanın kendi arka plan ayarı da (ör. **Otomatik başlatma**) ne yapacağın anlatılarak sorulur. Vermediğin izin sonraki açılışlarda yeniden sorulur; durumu telefondan okunamayan marka ayarları bir kez sorulur, sonra **Ayarlar**'da durur.

Android 5.0 ve üstü telefon ve tabletlerde çalışır; root gerekmez. Android sürümü iki şeyi yapar: **engelli sitelere erişim** ve **hız testi**. Bilgisayar sürümlerindeki hızlandırma ayarları Android'de yoktur, çünkü Android bu ayarlara uygulamaların dokunmasına izin vermez.

<details>
<summary><b>Bilgisayardan telefona kurmak istersen (USB ile)</b></summary>

<br />

Telefonda **Geliştirici seçenekleri → USB hata ayıklama** açık olmalı ve bilgisayarda [Android platform araçları](https://developer.android.com/tools/releases/platform-tools) (`adb`) kurulu olmalı. PowerShell ya da CMD'de:

```bat
curl -fL -o XRNet.apk https://github.com/Xyronb1/XR-Net/releases/latest/download/XRNet.apk && adb install -r XRNet.apk
```

Linux'ta:

```bash
curl -fLO https://github.com/Xyronb1/XR-Net/releases/latest/download/XRNet.apk && adb install -r XRNet.apk
```

</details>

<br />

## ✦ Güncelleme

XR Net açılışta ve çalışırken saatte bir yeni sürüme bakar. Yeni sürüm varsa ekranda uyarı, üstte de **Güncelleme var** düğmesi çıkar. **Güncelle**'ye basınca gerisini program yapar: GitHub'daki en son sürümü arka planda indirir, doğrular, kurar ve bağlantıyı geri açar. İndirme sürerken düğmede yüzdesi yazar.

- **Ertelemek:** Yayınlanan ilk üç güncelleme **Daha sonra** ile geçilebilir. Dördüncüsü çıktığı an zorunludur: güncellenene kadar erişim açılmaz. GitHub'a ulaşılamıyorsa program normal çalışır, kimse internetsiz kalmaz.
- **Windows:** Yeni sürüm eskisinin yerine geçer, yönetici izni yeniden sorulmaz.
- **Linux:** Arayüzden ya da `xrnet update` ile. Yeni sürüm açılmazsa eskisi kendiliğinden geri gelir.
- **Android:** Android 12 ve üstünde kurulum onay sormadan yapılmak üzere tasarlandı; telefon yine de sorarsa **Güncelle**'ye dokunman yeter. Android 11 ve altında sistemin tek onay penceresi her zaman çıkar, uygulamalar bunu atlayamaz.
- **Güvenlik:** Sürüm bilgisi RSA ile imzalıdır. İmzası ya da SHA-256 özeti tutmayan hiçbir dosya çalıştırılmaz.

1.3.2 (Android'de 3.1.0) ve öncesinde bu özellik yoktur; o sürümlerden bir kez elle geçmen gerekir.

<br />

## ✦ Kullanım

### Windows

| Ne yapmak istiyorsun? | Nasıl? |
|---|---|
| Erişimi aç / kapat | **Aç** düğmesine ya da şaltere bas |
| Pencereyi gizle | Sağ üstteki **X**: uygulama kapanmaz, sağ alttaki gizli simgelere (^) iner |
| Açılışta başlamasın | Üstteki **Başlangıçta sabit** yazısına tıkla |
| İnterneti hızlandır | **Hız** → **Hepsini uygula** |
| Ayarları eski haline getir | **Hız** → **Geri al** |
| Profili elle seç | **Ayarlar** → **Profil seç**; motorun 41 seçeneği **Özel** sekmesinde |

### Linux

Arayüz Windows sürümüyle aynıdır; uygulama menüsünden **XR Net**'i açman yeterli. **Hız** sayfasında her ayarın şalteri o ayarı hemen uygular ya da geri alır. Aynı sayfadaki **Cloudflare DNS** anahtarı bilgisayarın DNS'ini 1.1.1.1 / 1.0.0.1 yapar; kapatınca ya da XR Net'i kaldırınca eski DNS aynen geri gelir. Terminalden de yönetebilirsin:

| Komut | Ne yapar? |
|---|---|
| `xrnet` | Arayüzü açar |
| `xrnet on` | Erişimi açar, uygun profili bulur |
| `xrnet off` | Erişimi kapatır |
| `xrnet status` | Durumu, profili ve test sitelerini gösterir |
| `xrnet update` | Yeni sürüm varsa indirir ve kurar |
| `xrnet cloudflare ac` | Sistemin DNS'ini Cloudflare'e (1.1.1.1 / 1.0.0.1) çevirir; `kapat` eski haline döndürür, `durum` gösterir |
| `xrnet selftest` | Kendi kendini test eder (internete çıkmadan) |
| `xrnet selftest --live` | Profilleri gerçek bağlantıyla dener ve sonuçları listeler |

### Android

| Ne yapmak istiyorsun? | Nasıl? |
|---|---|
| Erişimi aç / kapat | **Bağlantı** sekmesinde **Aç**'a bas. İlk seferde Android "bağlantı isteği" (VPN izni) sorar; **Tamam** de |
| Bildirim panelinden aç / kapat | **Ayarlar → Bildirim paneli düğmesi → Ekle** (Android 13+ tek dokunuş). Eski sürümlerde: paneli iki kez aşağı çek → kalem simgesi → **XR Net**'i sürükle. Sonra uçak modu gibi tek dokunuşla açılıp kapanır (Android 7+) |
| Ana ekrandan aç / kapat | **Ayarlar → Ana ekran widget'ı → Ekle** |
| Arka planda kapanmasın | **Ayarlar → Arka plan** bölümündeki satırların hepsini aç. **Son uygulamalarda gizle** açıkken XR Net çalıştığı sürece kartı orada görünmez, "hepsini temizle" deyince silinmez |
| Telefon açılınca başlasın | **Ayarlar → Telefon açılınca başlat** |
| Durumu gör | Açıkken bildirimde **DPI açık** ve kullanılan yöntem yazar; **Kapat** düğmesiyle kapatılır |
| Beklenmedik kapanma | Başka bir VPN açılırsa ya da tünel koparsa **DPI kapandı** bildirimi gelir; dokununca uygulama açılır. Telefon XR Net'i kendisi kapatırsa program geri açılmayı dener |
| Yöntemi elle seç | **Ayarlar → Yöntem**: **Otomatik seç** kapatılınca liste açılır; varsayılan otomatik çalışanı kendisi bulur |
| Hızını ölç | **Hız** sekmesi → **Hızı ölç** (gecikme, dalgalanma, indirme, yükleme) |

**Site bazında otomatik deneme:** Bir site açılmazsa (bağlantı sıfırlanır, cevap gelmez ya da sunucu isteği reddederse) XR Net o bağlantıyı anında başka bir yöntemle yeniden dener ve o site için çalışan yöntemi hatırlar; aynı siteye sonraki girişler doğrudan açılır. Wi-Fi'de ve mobil veride aynı şekilde çalışır; ağ değişince hafıza sıfırlanır. Yöntemler arasında **OOB** (TCP acil baytı) teknikleri de var.

Android'de XR Net bir **yerel VPN** olarak çalışır: trafik hiçbir uzak sunucuya gönderilmez, telefonun içinde işlenip doğrudan hedefe gider. VPN'e gelen paketleri [hev-socks5-tunnel](https://github.com/heiher/hev-socks5-tunnel) uygulamanın içindeki yerel proxy'ye taşır, bağlantıları telefonun kendi TCP'si kurar; XR Net sadece ilk paketin şeklini değiştirir. Bildirim çubuğundaki anahtar simgesi VPN'den kaynaklanır. Aynı anda başka bir VPN açılırsa XR Net kendiliğinden kapanır.

Uygulamanın kendisi de tünelin içindedir: hız testi ve site kontrolü telefondaki diğer uygulamalarla aynı yoldan geçer, yani gördüğün hız gerçek kullanım hızıdır. XR Net 30 saniyede bir interneti tünelin içinden dener. Tünelden hiçbir yer açılmıyor ama hat çalışıyorsa tüneli bir kez yeniden kurar; yine olmazsa VPN'i kapatıp bildirim gösterir, telefonun interneti kesik kalmaz. Ne olduğu **Günlük** sekmesinde yazar (tünelden geçen paket, bağlantı ve DNS sayıları dahil).

<br />

## ✦ Hızlandırma ayarları

Her iki sürümde de ağ performansına en çok etki eden, belirli bir donanıma ya da oyuna özel olmayan **35 genel ayar** var. Hepsi tek tuşla uygulanır; uygulanmadan önce her ayarın eski değeri yedeklenir ve **Geri al** ile aynen geri yazılır. Bilgisayarında bulunmayan bir özelliğe ait ayar (örneğin Wi-Fi kartı olmayan masaüstünde Wi-Fi ayarı) "Yok" / "desteklenmiyor" olarak gösterilir ve dokunulmaz.

<details>
<summary><b>Windows: 35 ayarın tam listesi</b></summary>

<br />

| # | Ayar | # | Ayar |
|---|---|---|---|
| 1 | TCP Auto-Tuning: normal | 19 | TCP zaman damgaları kapalı |
| 2 | CUBIC tıkanıklık kontrolü | 20 | Görev boşaltma (offload) açık |
| 3 | Receive Side Scaling (RSS) | 21 | MTU yolu keşfi açık |
| 4 | Ağ kısıtlaması (throttling) kapalı | 22 | QoS bant rezervi %0 |
| 5 | Nagle algoritması kapalı | 23 | Teslim İyileştirme P2P kapalı |
| 6 | Wi-Fi güç tasarrufu kapalı (prizde) | 24 | DNS negatif önbellek kapalı |
| 7 | İlk tıkanıklık penceresi: 10 | 25 | DNS hata önbelleği kapalı |
| 8 | Receive Segment Coalescing (RSC) | 26 | Ad çözümleme önceliği |
| 9 | Boştan sonra pencere sıfırlama kapalı | 27 | LLMNR kapalı |
| 10 | İlk zaman aşımı: 2 sn | 28 | Çoklu DNS sorgusu kapalı |
| 11 | Sistem yanıt önceliği | 29 | IPv4 öncelikli |
| 12 | PCIe güç tasarrufu kapalı (prizde) | 30 | Hızlı UDP gönderimi |
| 13 | Paket birleştirme filtresi kapalı | 31 | USB seçmeli askıya alma kapalı (prizde) |
| 14 | TCP pencere ölçekleme (RFC 1323) | 32 | Bellek baskısı koruması kapalı |
| 15 | Port havuzu: 49 bin port | 33 | Ağ paylaşımı kısıtlaması kapalı |
| 16 | TIME_WAIT süresi: 30 sn | 34 | Ağ paylaşımında büyük paket |
| 17 | SYN yeniden deneme: 2 | 35 | Ağ paylaşımı önbellekleri |
| 18 | Non-SACK RTT dayanıklılığı kapalı | | |

Ayarlar `netsh`, kayıt defteri ve güç planı üzerinden uygulanır; durumları Windows'un diline bağlı olmadan okunur. Yedekler `HKLM\SOFTWARE\XRNet` altında tutulur.

</details>

<details>
<summary><b>Linux: 35 ayarın tam listesi</b></summary>

<br />

| # | Ayar | sysctl anahtarı |
|---|---|---|
| 1 | BBR tıkanıklık kontrolü | `net.ipv4.tcp_congestion_control` |
| 2 | fq paket zamanlayıcı | `net.core.default_qdisc` |
| 3 | En büyük alma tamponu: 16 MB | `net.core.rmem_max` |
| 4 | En büyük gönderme tamponu: 16 MB | `net.core.wmem_max` |
| 5 | TCP alma penceresi: 16 MB'a kadar | `net.ipv4.tcp_rmem` |
| 6 | TCP gönderme penceresi: 16 MB'a kadar | `net.ipv4.tcp_wmem` |
| 7 | Wi-Fi güç tasarrufu kapalı | `iw` ya da NetworkManager |
| 8 | Boştan sonra yavaş başlama kapalı | `net.ipv4.tcp_slow_start_after_idle` |
| 9 | TCP Fast Open | `net.ipv4.tcp_fastopen` |
| 10 | Düşük gecikmeli gönderim kuyruğu | `net.ipv4.tcp_notsent_lowat` |
| 11 | MTU yoklama | `net.ipv4.tcp_mtu_probing` |
| 12 | Ağ kartı kuyruğu: 16384 | `net.core.netdev_max_backlog` |
| 13 | Varsayılan soket tamponu: 256 KB | `net.core.rmem_default`, `net.core.wmem_default` |
| 14 | UDP en küçük tampon: 16 KB | `net.ipv4.udp_rmem_min`, `net.ipv4.udp_wmem_min` |
| 15 | Paket işleme bütçesi: 600 | `net.core.netdev_budget` |
| 16 | Paket işleme süresi: 8 ms | `net.core.netdev_budget_usecs` |
| 17 | TCP pencere ölçekleme | `net.ipv4.tcp_window_scaling` |
| 18 | Seçici onay (SACK) | `net.ipv4.tcp_sack` |
| 19 | Çift paket bildirimi (D-SACK) | `net.ipv4.tcp_dsack` |
| 20 | TCP zaman damgaları | `net.ipv4.tcp_timestamps` |
| 21 | Alma tamponu otomatik ayarı | `net.ipv4.tcp_moderate_rcvbuf` |
| 22 | Bağlantı kuyruğu: 8192 | `net.core.somaxconn` |
| 23 | SYN kuyruğu: 8192 | `net.ipv4.tcp_max_syn_backlog` |
| 24 | Port havuzu: 55 bin port | `net.ipv4.ip_local_port_range` |
| 25 | TIME_WAIT portlarını yeniden kullan | `net.ipv4.tcp_tw_reuse` |
| 26 | Kapanış bekleme süresi: 15 sn | `net.ipv4.tcp_fin_timeout` |
| 27 | SYN yeniden deneme: 3 | `net.ipv4.tcp_syn_retries` |
| 28 | Kopuk bağlantı tespiti: ~100 sn | `net.ipv4.tcp_retries2` |
| 29 | Canlı tutma: 5 dk | `net.ipv4.tcp_keepalive_time` |
| 30 | Canlı tutma yoklaması: 30 sn x 5 | `net.ipv4.tcp_keepalive_intvl`, `net.ipv4.tcp_keepalive_probes` |
| 31 | Eski bağlantı ölçümlerini kullanma | `net.ipv4.tcp_no_metrics_save` |
| 32 | Sahte zaman aşımı tespiti (F-RTO) | `net.ipv4.tcp_frto` |
| 33 | MTU yolu keşfi açık | `net.ipv4.ip_no_pmtu_disc` |
| 34 | Soket ek belleği: 64 KB | `net.core.optmem_max` |
| 35 | Bağlantı takip tablosu: 262 bin | `net.netfilter.nf_conntrack_max` |

Zaten daha iyi bir değere sahip ayarlar küçültülmez (örneğin sistemde tampon 32 MB ise 16 MB'a indirilmez).

</details>

<br />

## ✦ Desteklenen sistemler

| Sistem | Mimari | Durum |
|---|---|---|
| Windows 10 (21H2) | 64 bit | ✅ Test edildi |
| Windows 10 | 32 bit | ☑️ Destekleniyor |
| Windows 11 | 64 bit | ☑️ Destekleniyor |
| Windows (ARM işlemci) | ARM64 | ❌ Desteklenmiyor (WinDivert sürücüsü ARM için yok) |
| Pardus 25.2 (Debian 13 tabanlı) | 64 bit | ✅ Test edildi (kurulum, 35 ayar, gerçek engel testi) |
| Debian, Ubuntu, Linux Mint, Zorin, elementary | 64 bit | ☑️ Destekleniyor |
| Fedora, RHEL, Rocky, AlmaLinux | 64 bit | ☑️ Destekleniyor |
| Arch, Manjaro, EndeavourOS | 64 bit | ☑️ Destekleniyor |
| openSUSE, Alpine, Void, Solus, Mageia, Gentoo | 64 bit | ☑️ Destekleniyor |
| Android 5.0 ve üstü (telefon, tablet) | ARM, ARM64, x86 | ☑️ Destekleniyor |
| iPhone / iPad (iOS) | – | ❌ Yok (Apple, VPN tabanlı uygulamaları yalnızca App Store üzerinden ve ücretli geliştirici hesabıyla dağıtmaya izin veriyor) |

> [!IMPORTANT]
> **Linux dağıtımları hakkında not:** XR Net'in Linux sürümü, yalnızca dağıtımlar arasında ortak olan bileşenleri (Python 3 standart kütüphanesi, Linux çekirdeğinin sysctl arayüzü, nftables / iptables ve yaygın servis yöneticileri) kullanacak şekilde tasarlanmıştır. Bu nedenle yaygın dağıtımların büyük çoğunluğunda sorunsuz çalışması beklenmektedir. Ancak uygulama şu ana kadar yalnızca **Pardus 25.2** üzerinde uçtan uca test edilmiştir; tabloda "Destekleniyor" olarak işaretlenen dağıtımlarda ayrıca doğrulanmamıştır. Özellikle standart dışı çekirdek yapılandırmasına, salt okunur sistem dosyalarına (ör. Fedora Silverblue, NixOS) ya da alışılmadık bir servis yöneticisine sahip sistemlerde beklenmedik davranışlarla karşılaşılabilir. Böyle bir durumda `xrnet selftest` çıktısıyla birlikte [bir hata kaydı açmanız](../../issues/new) sorunun hızla çözülmesine yardımcı olacaktır.

<br />

## ✦ Güvenlik ve gizlilik

- **Veri toplanmaz.** XR Net hesap istemez, kullanım istatistiği göndermez, reklam içermez.
- **Dışarıya giden bağlantılar** yalnızca şunlardır: bağlantı testi için test siteleri, DNS için OpenDNS, Quad9 ya da Yandex DNS, pencere açıkken gecikme ölçümü için `1.1.1.1` ve `8.8.8.8` adreslerine ping, sağlayıcı adını göstermek için `ip-api.com` yeni sürüm kontrolü ve indirmesi için GitHub ve yalnızca sen başlatırsan hız testi için Cloudflare.
- **Linux arayüzü** sadece `127.0.0.1` adresinden açılır; her istek kurulumda oluşturulan erişim anahtarıyla doğrulanır ve yabancı adreslerden gelen istekler reddedilir.
- **Windows'ta** ağ motoru exe'nin içinde gömülüdür, ayrıca bir şey indirilmez. Dosyaları yalnızca yöneticilerin yazabildiği `Program Files` klasörüne çıkarılır; başka bir program bu dosyaları değiştiremez.
- **Android'de** XR Net yerel bir VPN'dir: trafik telefonda işlenir, XR Net'e ait ya da başka bir sunucuya gönderilmez. Uygulama yalnızca internet, ağ durumu, bildirim, arka planda çalışma (pil kısıtlaması), kendini güncelleme (uygulama yükleme) ve telefon açılınca başlama izinlerini kullanır.
- **İmzalı güncelleme:** Program yalnızca geliştiricinin özel anahtarıyla imzalanmış sürüm bilgisini kabul eder; anahtar bu depoda değildir.
- **İndirme doğrulaması:** PowerShell kurulum komutu, indirdiği dosyanın SHA-256 özetini sürüm sayfasındaki değerle karşılaştırır; tutmazsa dosyayı çalıştırmaz.

> [!WARNING]
> Bazı antivirüs programları, paketleri yakalayan **WinDivert** sürücüsünü "riskli araç" olarak işaretleyebilir. Bu, sürücünün çalışma biçiminden kaynaklanan bilinen bir durumdur; aynı sürücü GoodbyeDPI ve benzeri açık kaynak projelerde de kullanılır. Dosyanın özgünlüğünü `SHA256SUMS.txt` ile doğrulayabilirsin.

<br />

## ✦ Kaldırma

**Windows:** Uygulamada üstteki **Başlangıçta sabit** yazısına tıklayıp sabitlemeyi kaldır, **Hız → Geri al** ile ayarları eski haline getir, sonra `C:\Program Files\XR Net` klasörünü sil.

**Linux:** Tek komut; servisi durdurur, ağ ayarlarını ilk değerlerine döndürür ve tüm dosyaları siler:

```bash
sh /opt/xrnet/uninstall.sh
```

**Android:** Diğer uygulamalar gibi: XR Net simgesine basılı tut → **Kaldır**. Telefonda hiçbir ayar değişmediği için geri alınacak bir şey yoktur.

<br />

## ✦ Sık sorulan sorular

<details>
<summary><b>XR Net bir VPN mi? IP adresim değişiyor mu?</b></summary>
<br />
Hayır. Trafiğin hiçbir aracı sunucuya gitmez; doğrudan sitenin kendisine bağlanırsın. IP adresin değişmez ve VPN'lerdeki gibi hız kaybı yaşanmaz. XR Net yalnızca sağlayıcının filtresinin okuduğu ilk paketlerin şeklini değiştirir.
</details>

<details>
<summary><b>Hangi siteler açılır?</b></summary>
<br />
DPI ya da DNS ile engellenen sitelerin büyük çoğunluğu. XR Net bağlantıyı <code>discord.com</code> ve <code>roblox.com</code> ile dener. IP adresi üzerinden tamamen engellenen siteler bu yöntemle açılmaz.
</details>

<details>
<summary><b>Telefonda uygulamaları temizleyince XR Net kapanıyor, ne yapmalıyım?</b></summary>
<br />
Xiaomi, Redmi, Poco, Samsung, Huawei, Oppo, Vivo gibi markalar arka plandaki uygulamaları Android'in standardından daha sert kapatır. XR Net açıkken son uygulamalarda görünmez ve kapatılırsa geri açılmayı dener; bunun için <b>Ayarlar → Arka plan</b> bölümündeki izinlerin hepsi açık olmalı. En önemlisi Xiaomi, Redmi ve Poco'da <b>Otomatik başlatma</b>: kapalıyken telefon XR Net'in geri açılmasına izin vermez.
</details>

<details>
<summary><b>XR Net açık ama telefonun üstünde VPN simgesi yok</b></summary>
<br />
Anahtar ya da VPN simgesini telefonun kendisi çizer; bazı Xiaomi ve Samsung sürümleri onu gizler ve uygulamalar bunu değiştiremez. Bağlantıyı etkilemez. HyperOS 3'te simgenin kendi anahtarı var: <b>Ayarlar → Bildirimler ve durum çubuğu → Simge gösterimini özelleştir → VPN</b> (menü adları sürüme göre değişebilir). XR Net bu yolu Xiaomi, Redmi ve Poco'da <b>Ayarlar → VPN simgesi görünmüyorsa</b> satırında da gösterir.
</details>

<details>
<summary><b>Oyunlarda ya da indirmelerde yavaşlama olur mu?</b></summary>
<br />
Hayır. Yalnızca bağlantının ilk paketleri işlenir, sonrası olduğu gibi akar. Hızlandırma ayarları ise gecikmeyi düşürmeye ve hızlı hatlarda indirme hızını artırmaya yöneliktir.
</details>

<details>
<summary><b>Hızlandırma ayarları bilgisayarıma zarar verir mi?</b></summary>
<br />
Hayır. Ayarların hepsi işletim sisteminin resmi olarak desteklediği ağ ayarlarıdır. Uygulanmadan önce her birinin eski değeri yedeklenir ve <b>Geri al</b> ile aynen geri yüklenir.
</details>

<details>
<summary><b>Hiçbir profil çalışmazsa ne yapmalıyım?</b></summary>
<br />
Hangi profilin neden başarısız olduğu Windows'ta <code>C:\ProgramData\XRNet\log.txt</code>, Linux'ta <code>/var/log/xrnet.log</code> dosyasında yazar. Linux'ta <code>xrnet selftest --live</code> tüm profilleri sırayla dener. Sonucu <a href="../../issues/new">hata kaydı</a> olarak paylaşırsan senin sağlayıcına uygun bir profil eklenebilir.
</details>

<details>
<summary><b>Linux'ta her seferinde sudo yazmam gerekiyor mu?</b></summary>
<br />
Hayır. Yönetici şifresi yalnızca kurulum ve kaldırma sırasında bir kez sorulur; dosyaları GitHub'dan, flash bellekten ya da masaüstünden kurman fark etmez. Kurulumdan sonra XR Net arka planda servis olarak çalışır; masaüstü kısayolunu, arayüzü ve <code>xrnet</code> komutunu şifresiz, normal kullanıcıyla kullanırsın.
</details>

<br />

## ✦ Kaynaktan derleme

<details>
<summary><b>Windows</b></summary>

<br />

Ek bir araç gerekmez; Windows'la gelen C# derleyicisi kullanılır.

```powershell
git clone https://github.com/Xyronb1/XR-Net.git
cd XR-Net
powershell -ExecutionPolicy Bypass -File .\build.ps1
.\bin\XRNet.exe --selftest test.txt
```

</details>

<details>
<summary><b>Linux</b></summary>

<br />

```bash
git clone https://github.com/Xyronb1/XR-Net.git
cd XR-Net/linux
python3 -m xrnet selftest
sudo sh install.sh
```

</details>

<details>
<summary><b>Android</b></summary>

<br />

JDK 17, Android SDK (platform 35) ve NDK 28.2 gerekir. hev-socks5-tunnel git alt modülü olarak gelir, depoyu `--recursive` ile klonla. İmza anahtarı repoda değildir; `XR_KEYSTORE_FILE`, `XR_KEYSTORE_PASSWORD`, `XR_KEY_ALIAS`, `XR_KEY_PASSWORD` ortam değişkenleri yoksa APK hata ayıklama anahtarıyla imzalanır.

```bash
git clone --recursive https://github.com/Xyronb1/XR-Net.git
cd XR-Net/android
./gradlew assembleRelease
```

Proxy ve yöntem çekirdeği (`app/src/main/java/com/xyron/xrnet/core`) Android'e bağlı değildir; `tools/linux-chain-test.sh` ile bir Linux makinede gerçek TUN cihazı ve hev-socks5-tunnel üzerinden test edilebilir.

</details>

<details>
<summary><b>README görselleri</b></summary>

<br />

Anlatım görselleri `tools/readme-art` klasöründeki HTML dosyalarından üretilir (Chrome ve Pillow gerekir):

```bash
python tools/readme-art/render.py
```

</details>

<details>
<summary><b>Yayın hazırlama</b></summary>

<br />

`tools/yayinla.ps1` derlenmiş üç dosyadan `update.json`, imzası ve `SHA256SUMS.txt`'yi üretir; `-Publish` ile GitHub sürümünü de açar. Sürüm notları `tools/surum-notlari.json` dosyasından gelir, imza anahtarı repoda değildir.

```powershell
.\tools\yayinla.ps1 -Tag v1.5.0
```

</details>

<br />

## ✦ Teşekkür ve lisans

XR Net'in Windows sürümü, paket işleme için [ValdikSS/GoodbyeDPI](https://github.com/ValdikSS/GoodbyeDPI) (Apache 2.0) ve [basil00/WinDivert](https://github.com/basil00/WinDivert) (LGPL 3.0 / GPL 2.0) projelerinin resmi derlemelerini kullanır; lisans metinleri [`vendor/gdpi/licenses`](vendor/gdpi/licenses) klasöründedir. Linux sürümündeki yöntemler bu projelerden esinlenerek sıfırdan yazılmıştır.

Android sürümü, VPN paketlerini taşımak için [heiher/hev-socks5-tunnel](https://github.com/heiher/hev-socks5-tunnel) (MIT, Copyright (c) 2022 hev) kullanır; kaynaktan derlenir, lisans metni alt modüldeki `LICENSE` dosyasındadır. Uygulamanın yapısı [ByeDPI Android](https://github.com/dovecoteescapee/ByeDPIAndroid)'den esinlenmiştir; kodu alınmamıştır.

XR Net'in kendi kodu [Apache 2.0 lisansı](LICENSE) ile dağıtılır.

> [!CAUTION]
> XR Net, internet erişiminin teknik olarak nasıl kısıtlandığını ve aşıldığını gösteren genel amaçlı bir ağ aracıdır. Kullanımından doğan yasal sorumluluk kullanıcıya aittir; lütfen bulunduğun ülkenin mevzuatına uygun şekilde kullan.

<div align="center">

<br />

<a href="#top">⬆ Başa dön</a>

</div>
