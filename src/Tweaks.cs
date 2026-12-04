using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace XRNet
{
    internal enum TweakStatus { Unknown, Applied, Missing, Failed, Unsupported }

    /// <summary>Tek bir ağ ayarı: mevcut durumu okur, uygular ve yedekten geri yükler.</summary>
    internal abstract class Tweak
    {
        public string Id;
        public string Title;
        public string Description;
        public TweakStatus Status = TweakStatus.Unknown;
        public string Current = "";

        /// <summary>Bu Windows sürümünde / bu cihazda ayar var mı.</summary>
        public virtual bool IsSupported() { return true; }
        /// <summary>Geri yükleme için mevcut durumun metin hali.</summary>
        public abstract string Snapshot();
        public abstract bool IsApplied();
        public abstract void Apply();
        public abstract void Restore(string snapshot);
    }

    /// <summary>Okuma / uygulama / geri yükleme fonksiyonlarıyla tanımlanan ayar (netsh, PowerShell).
    /// Okuma boş dönerse bu Windows'ta ayar yok sayılır.</summary>
    internal sealed class CmdTweak : Tweak
    {
        private readonly Func<string> read;
        private readonly Func<string, bool> ok;
        private readonly Action apply;
        private readonly Action<string> restore;

        public CmdTweak(string id, string title, string desc, Func<string> read, Func<string, bool> ok, Action apply, Action<string> restore)
        {
            Id = id; Title = title; Description = desc;
            this.read = read; this.ok = ok; this.apply = apply; this.restore = restore;
        }

        public override bool IsSupported() { return read().Length > 0; }
        public override string Snapshot() { return read(); }
        public override bool IsApplied() { return ok(read()); }
        public override void Apply() { apply(); }
        public override void Restore(string snapshot) { if (!string.IsNullOrEmpty(snapshot)) restore(snapshot); }
    }

    /// <summary>Etkin güç planındaki bir ayarın prizdeyken (AC) değeri. Plan bu ayarı içermiyorsa desteklenmez.</summary>
    internal sealed class PowerTweak : Tweak
    {
        private readonly string sub, setting;
        private readonly int want;

        public PowerTweak(string id, string title, string desc, string sub, string setting, int want)
        {
            Id = id; Title = title; Description = desc;
            this.sub = sub; this.setting = setting; this.want = want;
        }

        private int? ReadAc()
        {
            string output;
            if (Proc.Run(Proc.System32("powercfg.exe"), "/q SCHEME_CURRENT " + sub + " " + setting, 10000, out output) != 0) return null;
            // Dil bağımsız: son iki onaltılık değer "AC" ve "DC" güncel değerleridir.
            var m = Regex.Matches(output, @"0x([0-9a-fA-F]{8})");
            if (m.Count < 2) return null;
            return int.Parse(m[m.Count - 2].Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }

        private void SetAc(int value)
        {
            string output;
            int code = Proc.Run(Proc.System32("powercfg.exe"),
                "/setacvalueindex SCHEME_CURRENT " + sub + " " + setting + " " + value.ToString(CultureInfo.InvariantCulture), 10000, out output);
            if (code != 0) throw new InvalidOperationException("powercfg hata " + code + ": " + output.Trim());
            Proc.Run(Proc.System32("powercfg.exe"), "/setactive SCHEME_CURRENT", 10000, out output);
        }

        public override bool IsSupported() { return ReadAc().HasValue; }
        public override string Snapshot() { int? v = ReadAc(); return v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : ""; }
        public override bool IsApplied() { int? v = ReadAc(); return v.HasValue && v.Value == want; }
        public override void Apply() { SetAc(want); }

        public override void Restore(string snapshot)
        {
            int v;
            if (int.TryParse(snapshot, NumberStyles.Integer, CultureInfo.InvariantCulture, out v) && v >= 0 && v < 100) SetAc(v);
        }
    }

    internal sealed class RegVal
    {
        public string Path;   // HKLM altında
        public string Name;
        public int Want;
        public Func<int?, bool> Ok;

        public RegVal(string path, string name, int want, Func<int?, bool> ok)
        {
            Path = path; Name = name; Want = want; Ok = ok ?? (v => v.HasValue && v.Value == want);
        }
    }

    /// <summary>HKLM DWORD değer(ler)i ile yapılan ayarlar.</summary>
    internal sealed class RegTweak : Tweak
    {
        private readonly Func<List<RegVal>> values;
        private readonly string[] allowedPrefixes;

        public RegTweak(string id, string title, string desc, Func<List<RegVal>> values, params string[] allowedPrefixes)
        {
            Id = id; Title = title; Description = desc;
            this.values = values; this.allowedPrefixes = allowedPrefixes;
        }

        public RegTweak(string id, string title, string desc, params RegVal[] vals)
            : this(id, title, desc, () => vals.ToList(), vals.Select(v => v.Path).Distinct().ToArray()) { }

        private static RegistryKey Hklm() { return RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64); }

        public static int? ReadDword(string path, string name)
        {
            try
            {
                using (var b = Hklm())
                using (var k = b.OpenSubKey(path, false))
                {
                    if (k == null) return null;
                    object v = k.GetValue(name);
                    if (v == null) return null;
                    if (v is int) return (int)v;
                    int parsed;
                    if (int.TryParse(v.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
                    return null;
                }
            }
            catch { return null; }
        }

        private static void WriteDword(string path, string name, int? value)
        {
            using (var b = Hklm())
            using (var k = b.CreateSubKey(path))
            {
                if (value.HasValue) k.SetValue(name, value.Value, RegistryValueKind.DWord);
                else k.DeleteValue(name, false);
            }
        }

        public override string Snapshot()
        {
            // path|name|değer  (değer yoksa ~), kayıtlar ; ile ayrılır
            return string.Join(";", values().Select(v =>
            {
                int? cur = ReadDword(v.Path, v.Name);
                return v.Path + "|" + v.Name + "|" + (cur.HasValue ? cur.Value.ToString(CultureInfo.InvariantCulture) : "~");
            }));
        }

        /// <summary>Değer listesi boşsa (ör. IP adresli ağ arayüzü yok) bu cihazda uygulanacak bir şey yoktur.</summary>
        public override bool IsSupported() { return values().Count > 0; }

        public override bool IsApplied()
        {
            return values().All(v => v.Ok(ReadDword(v.Path, v.Name)));
        }

        public override void Apply()
        {
            foreach (var v in values())
                if (!v.Ok(ReadDword(v.Path, v.Name))) WriteDword(v.Path, v.Name, v.Want);
        }

        public override void Restore(string snapshot)
        {
            foreach (string entry in (snapshot ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string[] p = entry.Split('|');
                if (p.Length != 3) continue;
                // Yedek kaydı değiştirilse bile sadece bu ayarın kendi anahtarlarına yazılır.
                if (!allowedPrefixes.Any(a => p[0].StartsWith(a, StringComparison.OrdinalIgnoreCase))) continue;
                int val;
                int? target = p[2] == "~" ? (int?)null
                    : int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out val) ? val : (int?)null;
                if (p[2] != "~" && !target.HasValue) continue;
                WriteDword(p[0], p[1], target);
            }
        }
    }

    /// <summary>Windows 10 / 11 için en etkili 35 genel ağ ayarı (etkisine göre sıralı) ve toplu işlemler.</summary>
    internal static class TweakManager
    {
        private const string Tcpip = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters";
        private const string Tcpip6 = @"SYSTEM\CurrentControlSet\Services\Tcpip6\Parameters";
        private const string Interfaces = @"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces";
        private const string SysProfile = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
        private const string Provider = @"SYSTEM\CurrentControlSet\Services\Tcpip\ServiceProvider";
        private const string DnsCache = @"SYSTEM\CurrentControlSet\Services\Dnscache\Parameters";
        private const string DnsPolicy = @"SOFTWARE\Policies\Microsoft\Windows NT\DNSClient";
        private const string Psched = @"SOFTWARE\Policies\Microsoft\Windows\Psched";
        private const string DeliveryOpt = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";
        private const string Smb = @"SYSTEM\CurrentControlSet\Services\LanmanWorkstation\Parameters";
        private const string Afd = @"SYSTEM\CurrentControlSet\Services\AFD\Parameters";

        // Güç planı alt grupları / ayarları (Windows'un sabit GUID'leri)
        private const string PwrWifi = "19cec32a-6d1c-4a1b-8d27-9ba1de0ff5a1", PwrWifiMode = "12bbebe6-58d6-4636-95bb-3217ef867c1a";
        private const string PwrPci = "501a4d13-42af-4429-9fd1-a8139f2c41ce", PwrPciAspm = "ee12f906-d277-404b-b6da-e5fa1a576df5";
        private const string PwrUsb = "2a737441-1930-4402-8d77-b2bebba308a3", PwrUsbSuspend = "48e6b7a6-50f5-4782-a5d4-53bb8f07e226";

        private static Dictionary<string, string> tcp = new Dictionary<string, string>();
        public static readonly List<Tweak> All = Build();

        public static string TcpValue(string key)
        {
            string v;
            return tcp.TryGetValue(key, out v) ? v : "";
        }

        private static Func<string, bool> Is(params string[] s)
        {
            return v => s.Any(x => string.Equals(v, x, StringComparison.OrdinalIgnoreCase));
        }

        private static Func<string, bool> Num(Func<int, bool> f)
        {
            return v => { int n; return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && f(n); };
        }

        private static Func<int?, bool> AtLeast(int n) { return v => v.HasValue && v.Value >= n; }
        private static Func<int?, bool> AtMost(int n) { return v => v.HasValue && v.Value <= n; }

        /// <summary>netsh'i çalıştırır. Değerler yalnızca harf/rakam olabilir: yedek kaydından komut enjeksiyonu yapılamaz.</summary>
        private static void Netsh(string cmd, string value)
        {
            if (string.IsNullOrEmpty(value) || !value.All(char.IsLetterOrDigit)) throw new InvalidOperationException("Geçersiz değer: " + value);
            string output;
            int code = Proc.Run(Proc.System32("netsh.exe"), cmd + value, 15000, out output);
            if (code != 0) throw new InvalidOperationException("netsh hata " + code + ": " + output.Trim());
        }

        /// <summary>PowerShell'in okuduğu değeri netsh'in beklediği biçime çevirir (True → enabled ...).</summary>
        private static string ToNetsh(string v)
        {
            v = (v ?? "").Trim().ToLowerInvariant();
            if (v == "true") return "enabled";
            if (v == "false") return "disabled";
            return v;
        }

        /// <summary>Okuması PowerShell NetTCPIP modülünden, yazması netsh ile yapılan ayar.</summary>
        private static Tweak Net(string id, string title, string desc, string prop, string cmd, string want, Func<string, bool> ok)
        {
            return new CmdTweak(id, title, desc, () => TcpValue(prop), ok,
                () => Netsh(cmd, want), s => Netsh(cmd, ToNetsh(s)));
        }

        private const string Global = "int tcp set global ";
        private const string Supp = "int tcp set supplemental template=internet ";

        private static List<Tweak> Build()
        {
            return new List<Tweak>
            {
                // --- TCP yığını: en büyük etki ---
                Net("autotuning", "TCP Auto-Tuning: normal",
                    "TCP alma penceresi hatta göre büyür; yüksek hızlı hatlarda indirme hızı tam kullanılır.",
                    "AutoTuningLevelLocal", Global + "autotuninglevel=", "normal", Is("Normal")),
                // CUBIC Windows 10 1709 (yapı 16299) ile geldi; daha eski sürümlerde "Yok" görünür.
                new CmdTweak("cubic", "CUBIC tıkanıklık kontrolü",
                    "Modern CUBIC algoritması: hızlı ve uzak sunucularda hız eski CTCP'ye göre daha çabuk tavan yapar.",
                    () => Environment.OSVersion.Version.Build >= 16299 ? TcpValue("CongestionProvider") : "",
                    Is("CUBIC", "BBR2"),
                    () => Netsh(Supp + "congestionprovider=", "cubic"),
                    s => Netsh(Supp + "congestionprovider=", ToNetsh(s))),
                Net("rss", "Receive Side Scaling (RSS)",
                    "Gelen ağ trafiği birden çok CPU çekirdeğine dağıtılır, yoğun indirmede takılma azalır.",
                    "ReceiveSideScaling", Global + "rss=", "enabled", Is("Enabled")),
                new RegTweak("throttling", "Ağ kısıtlaması (throttling) kapalı",
                    "Multimedya zamanlayıcısının ağ paketlerini kısması kaldırılır.",
                    new RegVal(SysProfile, "NetworkThrottlingIndex", unchecked((int)0xFFFFFFFF), null)),
                new RegTweak("nagle", "Nagle algoritması kapalı",
                    "Küçük paketler bekletilmeden gönderilir; oyunda ve sohbette ping düşer.",
                    NagleValues, Interfaces),
                new PowerTweak("wifipower", "Wi-Fi güç tasarrufu kapalı (prizde)",
                    "Kablosuz kart prizdeyken uyuklamaz; ping dalgalanması ve kopma azalır.",
                    PwrWifi, PwrWifiMode, 0),
                Net("icw", "İlk tıkanıklık penceresi: 10",
                    "Bağlantının ilk turunda 10 paket birden gider; küçük dosya ve sayfalar daha çabuk iner.",
                    "InitialCongestionWindow", Supp + "icw=", "10", Num(n => n >= 10)),
                Net("rsc", "Receive Segment Coalescing (RSC)",
                    "Gelen küçük paketler kartta birleştirilir; yüksek hızda işlemci yükü düşer, hız artar.",
                    "ReceiveSegmentCoalescing", Global + "rsc=", "enabled", Is("Enabled")),
                Net("cwndrestart", "Boştan sonra pencere sıfırlama kapalı",
                    "Bir süre boş kalan bağlantı hızını sıfırdan toplamaz; oyun ve yayında takılma azalır.",
                    "CwndRestart", Supp + "enablecwndrestart=", "disabled", Is("False")),
                Net("initialrto", "İlk zaman aşımı: 2 sn",
                    "Kaybolan ilk paket 3 yerine en geç 2 saniyede tekrar gönderilir; bağlantı kurma hızlanır.",
                    "InitialRto", Global + "initialrto=", "2000", Num(n => n <= 2000)),
                new RegTweak("responsiveness", "Sistem yanıt önceliği",
                    "Arka plan işlerine ayrılan CPU payı %10'a iner, ağ ve oyun daha akıcı olur.",
                    new RegVal(SysProfile, "SystemResponsiveness", 10, AtMost(10))),
                new PowerTweak("pcieaspm", "PCIe güç tasarrufu kapalı (prizde)",
                    "Ağ kartının bağlı olduğu PCIe hattı uyuklamaz; gecikme sıçramaları önlenir.",
                    PwrPci, PwrPciAspm, 0),
                new CmdTweak("pktcoalesce", "Paket birleştirme filtresi kapalı",
                    "Gelen yayın paketleri bekletilmez; düşük gecikme gereken oyunlarda tepki hızlanır.",
                    () => TcpValue("PacketCoalescingFilter"), Is("Disabled"),
                    () => SetOffload("PacketCoalescingFilter", "Disabled"),
                    s => SetOffload("PacketCoalescingFilter", s)),
                new RegTweak("rfc1323", "TCP pencere ölçekleme (RFC 1323)",
                    "Büyük TCP pencerelerine izin verilir; yüksek bant genişliğinde gerekli.",
                    new RegVal(Tcpip, "Tcp1323Opts", 1, v => v.HasValue && (v.Value == 1 || v.Value == 3))),
                new CmdTweak("dynports", "Port havuzu: 49 bin port",
                    "Giden bağlantılar için 16384-65535 arası kullanılır; çok bağlantılı işlerde port tükenmez.",
                    () => { string s = TcpValue("DynamicPortRangeStartPort"), n = TcpValue("DynamicPortRangeNumberOfPorts"); return s.Length > 0 && n.Length > 0 ? s + "," + n : ""; },
                    v => { string[] p = v.Split(','); int n; return p.Length == 2 && int.TryParse(p[1], out n) && n >= 49152; },
                    () => SetPorts("16384", "49152"),
                    s => { string[] p = s.Split(','); if (p.Length == 2) SetPorts(p[0], p[1]); }),
                new RegTweak("ports", "TIME_WAIT süresi: 30 sn",
                    "Kapanan bağlantıların portu 2 dakika yerine 30 saniyede serbest kalır.",
                    () => new List<RegVal> { new RegVal(Tcpip, "TcpTimedWaitDelay", 30, AtMost(30)) }, Tcpip),
                Net("synretrans", "SYN yeniden deneme: 2",
                    "Cevap vermeyen sunuculardan daha hızlı vazgeçilir, bağlantı kurma hızlanır.",
                    "MaxSynRetransmissions", Global + "maxsynretransmissions=", "2", Num(n => n <= 2)),
                Net("nonsack", "Non-SACK RTT dayanıklılığı kapalı",
                    "Gereksiz yeniden iletim beklemeleri azalır, gecikme düşer.",
                    "NonSackRttResiliency", Global + "nonsackrttresiliency=", "disabled", Is("Disabled")),
                Net("timestamps", "TCP zaman damgaları kapalı",
                    "Her pakette 12 bayt ek yük kalkar.",
                    "Timestamps", Global + "timestamps=", "disabled", Is("Disabled")),
                Net("taskoffload", "Görev boşaltma (offload) açık",
                    "Sağlama toplamı gibi işleri ağ kartı yapar; işlemci rahatlar, hız artar.",
                    "TaskOffload", "int ip set global taskoffload=", "enabled", Is("Enabled")),
                new RegTweak("pmtu", "MTU yolu keşfi açık",
                    "Paket boyutu hatta göre otomatik ayarlanır; parçalanma ve takılma olmaz.",
                    new RegVal(Tcpip, "EnablePMTUDiscovery", 1, v => !v.HasValue || v.Value == 1),
                    new RegVal(Tcpip, "EnablePMTUBHDetect", 0, v => !v.HasValue || v.Value == 0)),

                // --- Bant genişliği ve arka plan ---
                new RegTweak("qos", "QoS bant rezervi %0",
                    "Windows'un QoS için ayırdığı bant genişliği rezervi kaldırılır.",
                    new RegVal(Psched, "NonBestEffortLimit", 0, null)),
                new RegTweak("deliveryopt", "Teslim İyileştirme P2P kapalı",
                    "Windows Update'in internetten başka bilgisayarlara yükleme yapması kapanır, upload boşa gitmez.",
                    new RegVal(DeliveryOpt, "DODownloadMode", 0, null)),

                // --- DNS ve ad çözümleme ---
                new RegTweak("negcache", "DNS negatif önbellek kapalı",
                    "Bir kez açılmayan sitenin DNS hatası önbellekte kalıp siteyi kilitlemez.",
                    new RegVal(DnsCache, "MaxNegativeCacheTtl", 0, null)),
                new RegTweak("dnsfail", "DNS hata önbelleği kapalı",
                    "Ağ kopup gelince eski DNS hataları beklenmez; siteler hemen açılır.",
                    new RegVal(DnsCache, "NegativeSOACacheTime", 0, null),
                    new RegVal(DnsCache, "NetFailureCacheTime", 0, null)),
                new RegTweak("resolvepriority", "Ad çözümleme önceliği",
                    "Yerel, hosts, DNS ve NetBT çözümleme sırası öne çekilir.",
                    new RegVal(Provider, "LocalPriority", 4, null),
                    new RegVal(Provider, "HostsPriority", 5, null),
                    new RegVal(Provider, "DnsPriority", 6, null),
                    new RegVal(Provider, "NetbtPriority", 7, null)),
                new RegTweak("llmnr", "LLMNR kapalı",
                    "Bulunamayan adlar için yerel ağa gereksiz sorgu atılmaz; hatalı adlarda bekleme kısalır.",
                    new RegVal(DnsPolicy, "EnableMulticast", 0, null)),
                new RegTweak("smartname", "Çoklu DNS sorgusu kapalı",
                    "DNS sorgusu tüm bağdaştırıcılara aynı anda gönderilmez; doğru DNS'ten tek cevap gelir.",
                    new RegVal(DnsPolicy, "DisableSmartNameResolution", 1, null)),
                new RegTweak("ipv4pref", "IPv4 öncelikli",
                    "IPv6 açık kalır ama IPv4 önce denenir; IPv6'sı kötü hatlarda bağlantı gecikmesi biter.",
                    Ipv4PreferValues, Tcpip6),

                // --- Winsock, USB, bellek ---
                new RegTweak("afdudp", "Hızlı UDP gönderimi",
                    "1500 bayta kadar UDP paketleri (oyun, sesli sohbet) Winsock'un hızlı yolundan gider.",
                    new RegVal(Afd, "FastSendDatagramThreshold", 1500, AtLeast(1500))),
                new PowerTweak("usbsuspend", "USB seçmeli askıya alma kapalı (prizde)",
                    "USB Wi-Fi ve ethernet adaptörleri uyutulmaz; ara ara kopma olmaz.",
                    PwrUsb, PwrUsbSuspend, 0),
                Net("mpp", "Bellek baskısı koruması kapalı",
                    "Bellek dolunca Windows yeni bağlantıları reddetmez.",
                    "MemoryPressureProtection", "int tcp set security mpp=", "disabled", Is("Disabled")),

                // --- Yerel ağ (dosya paylaşımı) ---
                new RegTweak("smbthrottle", "Ağ paylaşımı kısıtlaması kapalı",
                    "Yerel ağda dosya kopyalarken Windows hızı kısmaz.",
                    new RegVal(Smb, "DisableBandwidthThrottling", 1, null)),
                new RegTweak("smblargemtu", "Ağ paylaşımında büyük paket",
                    "Dosya paylaşımı büyük paketlerle çalışır; yerel kopyalama hızlanır.",
                    new RegVal(Smb, "DisableLargeMtu", 0, v => !v.HasValue || v.Value == 0)),
                new RegTweak("smbcache", "Ağ paylaşımı önbellekleri",
                    "Paylaşılan klasörlerde dosya ve klasör bilgileri önbellekte tutulur; gezinme hızlanır.",
                    new RegVal(Smb, "FileInfoCacheEntriesMax", 32768, AtLeast(32768)),
                    new RegVal(Smb, "DirectoryCacheEntriesMax", 4096, AtLeast(4096)),
                    new RegVal(Smb, "FileNotFoundCacheEntriesMax", 32768, AtLeast(32768))),
            };
        }

        private static void SetOffload(string prop, string value)
        {
            if (!value.All(char.IsLetterOrDigit)) throw new InvalidOperationException("Geçersiz değer: " + value);
            string output;
            int code = Proc.PowerShell("$ErrorActionPreference='Stop'; Set-NetOffloadGlobalSetting -" + prop + " " + value, 30000, out output);
            if (code != 0) throw new InvalidOperationException("PowerShell hata " + code + ": " + output.Trim());
        }

        private static void SetPorts(string start, string num)
        {
            if (start.Length == 0 || !start.All(char.IsDigit) || !num.All(char.IsDigit)) throw new InvalidOperationException("Geçersiz port aralığı: " + start + "," + num);
            Netsh("int ipv4 set dynamicport tcp start=" + start + " num=", num);
            Netsh("int ipv6 set dynamicport tcp start=" + start + " num=", num);
        }

        /// <summary>DisabledComponents'e 0x20 (IPv4'ü IPv6'ya tercih et) bitini ekler, diğer bitlere dokunmaz.</summary>
        private static List<RegVal> Ipv4PreferValues()
        {
            int? cur = RegTweak.ReadDword(Tcpip6, "DisabledComponents");
            int want = (cur ?? 0) | 0x20;
            return new List<RegVal> { new RegVal(Tcpip6, "DisabledComponents", want, v => v.HasValue && (v.Value & 0x20) != 0) };
        }

        /// <summary>IP adresi olan her ağ arayüzü için TcpAckFrequency=1 ve TCPNoDelay=1.</summary>
        private static List<RegVal> NagleValues()
        {
            var list = new List<RegVal>();
            try
            {
                using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var root = b.OpenSubKey(Interfaces, false))
                {
                    if (root == null) return list;
                    foreach (string guid in root.GetSubKeyNames())
                    {
                        using (var k = root.OpenSubKey(guid, false))
                        {
                            if (k == null || !HasAddress(k)) continue;
                            string path = Interfaces + "\\" + guid;
                            list.Add(new RegVal(path, "TcpAckFrequency", 1, null));
                            list.Add(new RegVal(path, "TCPNoDelay", 1, null));
                        }
                    }
                }
            }
            catch (Exception ex) { Log.Info("Ağ arayüzleri okunamadı: {0}", ex.Message); }
            return list;
        }

        private static bool HasAddress(RegistryKey k)
        {
            foreach (string name in new[] { "DhcpIPAddress", "IPAddress" })
            {
                object v = k.GetValue(name);
                var arr = v as string[];
                string s = arr != null ? string.Join("", arr) : (v as string ?? "");
                if (s.Length > 0 && s != "0.0.0.0") return true;
            }
            return false;
        }

        private static void LoadTcpState()
        {
            // Dil bağımsız okuma: netsh çıktısı Türkçe/İngilizce değişir, PowerShell özellik adları değişmez.
            const string script =
                "$ErrorActionPreference='SilentlyContinue';" +
                "$t=Get-NetTCPSetting -SettingName Internet; $o=Get-NetOffloadGlobalSetting;" +
                "foreach($p in 'AutoTuningLevelLocal','CongestionProvider','Timestamps','NonSackRttResiliency','MaxSynRetransmissions'," +
                "'InitialRto','InitialCongestionWindow','CwndRestart','MemoryPressureProtection','DynamicPortRangeStartPort','DynamicPortRangeNumberOfPorts')" +
                "{ if($t -ne $null -and $t.$p -ne $null){ $p+'='+$t.$p } };" +
                "foreach($p in 'ReceiveSideScaling','ReceiveSegmentCoalescing','TaskOffload','PacketCoalescingFilter')" +
                "{ if($o -ne $null -and $o.$p -ne $null){ $p+'='+$o.$p } }";
            string output;
            Proc.PowerShell(script, 30000, out output);
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int i = line.IndexOf('=');
                if (i > 0) map[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
            }
            tcp = map;
        }

        /// <summary>Tüm ayarların durumunu yeniden okur (yavaş: arka planda çağır).</summary>
        public static void Refresh()
        {
            LoadTcpState();
            foreach (var t in All)
            {
                try
                {
                    if (!t.IsSupported()) { t.Status = TweakStatus.Unsupported; t.Current = ""; continue; }
                    t.Status = t.IsApplied() ? TweakStatus.Applied : TweakStatus.Missing;
                    if (!(t is RegTweak)) t.Current = t.Snapshot();
                }
                catch { t.Status = TweakStatus.Unknown; }
            }
        }

        /// <summary>Bu cihazda geçerli ayarlar (desteklenmeyenler sayılmaz).</summary>
        public static IEnumerable<Tweak> Usable { get { return All.Where(t => t.Status != TweakStatus.Unsupported); } }

        /// <summary>Eksik ayarları uygular. Her ayarın ilk halini bir kez yedekler. Başarılı sayısını döner.</summary>
        public static int ApplyMissing()
        {
            int done = 0;
            foreach (var t in Usable.Where(x => x.Status != TweakStatus.Applied).ToList())
            {
                try
                {
                    string key = "tweak." + t.Id;
                    if (!Settings.Backup.Has(key)) Settings.Backup.Set(key, t.Snapshot());
                    t.Apply();
                    done++;
                    Log.Info("Uygulandı: {0}", t.Title);
                }
                catch (Exception ex)
                {
                    t.Status = TweakStatus.Failed;
                    Log.Info("Uygulanamadı: {0} — {1}", t.Title, ex.Message);
                }
            }
            DpiEngine.FlushDns();
            Refresh();
            foreach (var t in All.Where(x => x.Status == TweakStatus.Missing)) t.Status = TweakStatus.Failed;
            return done;
        }

        public static bool HasBackup()
        {
            return Settings.Backup.Keys().Any(k => k.StartsWith("tweak.", StringComparison.Ordinal));
        }

        /// <summary>Yedeklenen tüm ayarları ilk hallerine döndürür.</summary>
        public static int RestoreAll()
        {
            int restored = 0;
            LoadTcpState();
            foreach (var t in All)
            {
                string key = "tweak." + t.Id;
                string snap = Settings.Backup.Get(key, null);
                if (snap == null) continue;
                try
                {
                    t.Restore(snap);
                    Settings.Backup.Set(key, null);
                    restored++;
                    Log.Info("Geri alındı: {0}", t.Title);
                }
                catch (Exception ex) { Log.Info("Geri alınamadı: {0} — {1}", t.Title, ex.Message); }
            }
            DpiEngine.FlushDns();
            Refresh();
            return restored;
        }
    }
}
