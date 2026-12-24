using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace XRNet
{
    internal enum ConnectMode { Auto, Profile, Custom }

    internal enum FlagArg { None, Required, Optional }

    /// <summary>goodbyedpi.exe'nin bir komut satırı seçeneği (0.2.3rc3 yardım metninin tamamı).</summary>
    internal sealed class FlagInfo
    {
        public readonly string Group, Flag, Insert, Desc;
        public readonly FlagArg Arg;

        public FlagInfo(string group, string flag, FlagArg arg, string insert, string desc)
        {
            Group = group; Flag = flag; Arg = arg; Insert = insert; Desc = desc;
        }
    }

    /// <summary>
    /// Kullanıcının Gelişmiş sayfasında seçtiği bağlanma modu ve ek GoodbyeDPI ayarları.
    /// Ayarlar HKLM\SOFTWARE\XRNet\Settings altında "opt." önekiyle durur.
    /// </summary>
    internal sealed class DpiOptions
    {
        public const string BlacklistFile = "blacklist.txt";
        public const string YandexDns = "--dns-addr 77.88.8.8 --dns-port 1253 --dnsv6-addr 2a02:6b8::feed:0ff --dnsv6-port 1253";
        public const string DefaultBlacklist = "discord.com\r\ndiscord.gg\r\ndiscordapp.com\r\ndiscordapp.net\r\ndiscord.media\r\nroblox.com\r\nrbxcdn.com";

        public ConnectMode Mode = ConnectMode.Auto;
        public string ProfileId = "tr-std";
        public string CustomArgs = "-5 " + DnsPicker.Servers[0].Args;
        public string Dns = "auto";          // auto | yandex | custom | off
        public string DnsAddr = "77.88.8.8";
        public string DnsPort = "1253";
        public bool Quic;                    // true: QUIC engellenir (-q)
        public bool MaxPayload;
        public bool BlacklistOn;
        public string Blacklist = DefaultBlacklist;

        public static readonly string[] DnsModes = { "auto", "yandex", "custom", "off" };

        // Sıra ve açıklamalar goodbyedpi.exe --help çıktısıyla birebir; hiçbir seçenek dışarıda bırakılmadı.
        public static readonly FlagInfo[] Flags =
        {
            new FlagInfo("Hazır modlar", "-1", FlagArg.None, "-1", "En uyumlu eski mod (-p -r -s -f 2 -k 2 -n -e 2)"),
            new FlagInfo("Hazır modlar", "-2", FlagArg.None, "-2", "Eski mod, HTTPS daha hızlı (-p -r -s -f 2 -k 2 -n -e 40)"),
            new FlagInfo("Hazır modlar", "-3", FlagArg.None, "-3", "Eski mod, HTTP ve HTTPS hızlı (-p -r -s -e 40)"),
            new FlagInfo("Hazır modlar", "-4", FlagArg.None, "-4", "Eski mod, en hızlı (-p -r -s)"),
            new FlagInfo("Hazır modlar", "-5", FlagArg.None, "-5", "Modern: otomatik TTL + ters parçalama"),
            new FlagInfo("Hazır modlar", "-6", FlagArg.None, "-6", "Modern: yanlış SEQ sahte paket + ters parçalama"),
            new FlagInfo("Hazır modlar", "-7", FlagArg.None, "-7", "Modern: yanlış checksum sahte paket + ters parçalama"),
            new FlagInfo("Hazır modlar", "-8", FlagArg.None, "-8", "Modern: yanlış SEQ + yanlış checksum"),
            new FlagInfo("Hazır modlar", "-9", FlagArg.None, "-9", "Modern: -8 + QUIC engeli (GoodbyeDPI varsayılanı)"),

            new FlagInfo("HTTP hileleri", "-p", FlagArg.None, "-p", "Pasif DPI'yi engelle (sahte yönlendirme/RST paketlerini düşür)"),
            new FlagInfo("HTTP hileleri", "-r", FlagArg.None, "-r", "Host başlığını hoSt olarak değiştir"),
            new FlagInfo("HTTP hileleri", "-s", FlagArg.None, "-s", "Host başlığı ile değeri arasındaki boşluğu kaldır"),
            new FlagInfo("HTTP hileleri", "-a", FlagArg.None, "-a", "Metot ile adres arasına ek boşluk (-s'yi açar, bazı siteleri bozabilir)"),
            new FlagInfo("HTTP hileleri", "-m", FlagArg.None, "-m", "Host harflerini karıştır (test.com -> tEsT.cOm)"),
            new FlagInfo("HTTP hileleri", "-f", FlagArg.Required, "-f 2", "HTTP parçalama boyutu"),
            new FlagInfo("HTTP hileleri", "-k", FlagArg.Required, "-k 2", "Kalıcı (keep-alive) HTTP parçalama boyutu"),
            new FlagInfo("HTTP hileleri", "-n", FlagArg.None, "-n", "-k açıkken ilk parçanın ACK'ını bekleme"),
            new FlagInfo("HTTP hileleri", "-w", FlagArg.None, "-w", "HTTP'yi sadece 80'de değil, işlenen tüm portlarda ara"),

            new FlagInfo("HTTPS ve parçalama", "-e", FlagArg.Required, "-e 2", "HTTPS parçalama boyutu"),
            new FlagInfo("HTTPS ve parçalama", "-q", FlagArg.None, "-q", "QUIC/HTTP3'ü engelle (tarayıcı TCP'ye düşer)"),
            new FlagInfo("HTTPS ve parçalama", "--frag-by-sni", FlagArg.None, "--frag-by-sni", "TLS paketini SNI (site adı) değerinin hemen önünden böl"),
            new FlagInfo("HTTPS ve parçalama", "--native-frag", FlagArg.None, "--native-frag", "Pencere boyutunu küçültmeden parçala (daha hızlı)"),
            new FlagInfo("HTTPS ve parçalama", "--reverse-frag", FlagArg.None, "--reverse-frag", "Parçaları ters sırayla gönder"),
            new FlagInfo("HTTPS ve parçalama", "--max-payload", FlagArg.Optional, "--max-payload", "Büyük veri paketlerini işleme, CPU rahatlar (varsayılan 1200)"),

            new FlagInfo("Sahte paket", "--set-ttl", FlagArg.Required, "--set-ttl 5", "Sahte isteği bu TTL ile gönder (bazı siteleri bozabilir)"),
            new FlagInfo("Sahte paket", "--auto-ttl", FlagArg.Optional, "--auto-ttl", "TTL'yi mesafeye göre otomatik bul (varsayılan 1-4-10)"),
            new FlagInfo("Sahte paket", "--min-ttl", FlagArg.Required, "--min-ttl 3", "Sahte paket için en küçük TTL mesafesi"),
            new FlagInfo("Sahte paket", "--wrong-chksum", FlagArg.None, "--wrong-chksum", "Sahte paketi yanlış TCP checksum ile gönder (daha güvenli)"),
            new FlagInfo("Sahte paket", "--wrong-seq", FlagArg.None, "--wrong-seq", "Sahte paketi geçmiş SEQ/ACK ile gönder"),
            new FlagInfo("Sahte paket", "--fake-gen", FlagArg.Required, "--fake-gen 5", "Rastgele dolu sahte paket sayısı (en fazla 30)"),
            new FlagInfo("Sahte paket", "--fake-resend", FlagArg.Required, "--fake-resend 2", "Her sahte paketi kaç kez gönder"),
            new FlagInfo("Sahte paket", "--fake-from-hex", FlagArg.Required, "--fake-from-hex ?", "Sahte paketi HEX değerden yükle (? yerine HEX yaz)"),

            new FlagInfo("DNS", "--dns-addr", FlagArg.Required, "--dns-addr 77.88.8.8", "IPv4 DNS isteklerini bu sunucuya yönlendir"),
            new FlagInfo("DNS", "--dns-port", FlagArg.Required, "--dns-port 1253", "IPv4 DNS yönlendirme portu"),
            new FlagInfo("DNS", "--dnsv6-addr", FlagArg.Required, "--dnsv6-addr 2a02:6b8::feed:0ff", "IPv6 DNS isteklerini bu sunucuya yönlendir"),
            new FlagInfo("DNS", "--dnsv6-port", FlagArg.Required, "--dnsv6-port 1253", "IPv6 DNS yönlendirme portu"),
            new FlagInfo("DNS", "--dns-verb", FlagArg.None, "--dns-verb", "DNS yönlendirme ayrıntılarını günlüğe yaz"),

            new FlagInfo("Filtre", "--blacklist", FlagArg.Required, "--blacklist " + BlacklistFile, "Sadece listedeki sitelere uygula (liste sağdaki kutuda)"),
            new FlagInfo("Filtre", "--allow-no-sni", FlagArg.None, "--allow-no-sni", "Liste açıkken site adı okunamayan bağlantılara da uygula"),
            new FlagInfo("Filtre", "--port", FlagArg.Required, "--port ?", "Ek TCP portunda da parçala (? yerine port yaz)"),
            new FlagInfo("Filtre", "--ip-id", FlagArg.Required, "--ip-id ?", "Bu IP ID'li yönlendirme/RST paketlerini de düşür (? yerine sayı)"),
        };

        // ---------- Kayıt ----------

        public static DpiOptions Load()
        {
            var s = Settings.Store;
            var o = new DpiOptions();
            ConnectMode m;
            if (Enum.TryParse(s.Get("opt.mode", "Auto"), out m)) o.Mode = m;
            o.ProfileId = s.Get("opt.profile", o.ProfileId);
            o.CustomArgs = s.Get("opt.custom", o.CustomArgs);
            o.Dns = s.Get("opt.dns", o.Dns);
            if (!DnsModes.Contains(o.Dns)) o.Dns = "auto";
            o.DnsAddr = s.Get("opt.dnsAddr", o.DnsAddr);
            o.DnsPort = s.Get("opt.dnsPort", o.DnsPort);
            o.Quic = s.GetBool("opt.blockQuic", o.Quic);
            o.MaxPayload = s.GetBool("opt.maxPayload", o.MaxPayload);
            o.BlacklistOn = s.GetBool("opt.blacklistOn", o.BlacklistOn);
            o.Blacklist = s.Get("opt.blacklist", o.Blacklist);
            return o;
        }

        public void Save()
        {
            var s = Settings.Store;
            s.Set("opt.mode", Mode.ToString());
            s.Set("opt.profile", ProfileId);
            s.Set("opt.custom", CustomArgs.Trim());
            s.Set("opt.dns", Dns);
            s.Set("opt.dnsAddr", DnsAddr.Trim());
            s.Set("opt.dnsPort", DnsPort.Trim());
            s.SetBool("opt.blockQuic", Quic);
            s.SetBool("opt.maxPayload", MaxPayload);
            s.SetBool("opt.blacklistOn", BlacklistOn);
            s.Set("opt.blacklist", Blacklist);
        }

        // ---------- Komut oluşturma ----------

        /// <summary>
        /// Discord'un ses sunucuları 443 dışındaki TLS portlarını da kullanır; sağlayıcı engelli adı orada da kesiyor ve arama
        /// "RTC bağlanıyor"da takılıyordu. 8443 bilerek yok: GoodbyeDPI ek portlarda yerel ağı ayırmaz, modem ve kamera
        /// panelleri (çoğu 8443) sahte paket yüzünden açılmazdı.
        /// </summary>
        public const string VoicePorts = " --port 2053 --port 2083 --port 2087 --port 2096";

        /// <summary>Profilin çekirdek parametrelerine DNS / QUIC / liste / CPU ek ayarlarını ekler.</summary>
        public string Compose(DpiProfile p)
        {
            var sb = new StringBuilder(p.Core);
            var tokens = Tokenize(p.Core);
            bool modern = tokens.Any(t => t == "-5" || t == "-6" || t == "-7" || t == "-8" || t == "-9");

            if (Dns == "auto" && p.UseDns) sb.Append(' ').Append(DnsPicker.Servers[0].Args); // bağlanırken en iyi sunucuya çevrilir
            else if (Dns == "yandex") sb.Append(' ').Append(YandexDns);
            else if (Dns == "custom") sb.Append(" --dns-addr ").Append(DnsAddr.Trim()).Append(" --dns-port ").Append(DnsPort.Trim()).Append(!Quic && DnsPort.Trim() == DnsServer.QuicPort.ToString() ? " -q" : "");

            if (Quic && !tokens.Contains("-q") && !tokens.Contains("-9")) sb.Append(" -q");
            if (MaxPayload && !modern && !tokens.Contains("--max-payload")) sb.Append(" --max-payload");
            if (BlacklistOn) sb.Append(" --blacklist ").Append(BlacklistFile);
            sb.Append(VoicePorts);
            return sb.ToString();
        }

        /// <summary>Bu modda çalışacak komut (önizleme ve günlük için).</summary>
        public string Describe(IList<DpiProfile> autoOrder)
        {
            switch (Mode)
            {
                case ConnectMode.Custom:
                    return "goodbyedpi.exe " + CustomArgs.Trim();
                case ConnectMode.Profile:
                    return "goodbyedpi.exe " + Compose(DpiEngine.FindProfile(ProfileId) ?? DpiEngine.Profiles[0]);
                default:
                    var first = autoOrder.Count > 0 ? autoOrder[0] : DpiEngine.Profiles[0];
                    return string.Format("İlk deneme ({0}), olmazsa {1} profil sırayla:\ngoodbyedpi.exe {2}",
                        first.Name, DpiEngine.Profiles.Count(x => x.AutoScan), Compose(first));
            }
        }

        public List<string> BlacklistHosts()
        {
            return DpiEngine.ParseHosts(Blacklist, 5000);
        }

        /// <summary>Liste dosyasını goodbyedpi'nin çalışma klasörüne yazar (Özel modda da kullanılabilsin).</summary>
        public void WriteBlacklistFile(string dir)
        {
            var hosts = BlacklistHosts();
            File.WriteAllText(Path.Combine(dir, BlacklistFile), string.Join("\n", hosts) + "\n", new UTF8Encoding(false));
        }

        // ---------- Doğrulama ----------

        /// <summary>Kaydetmeden önce kontrol. Sorun yoksa null, varsa kullanıcıya gösterilecek mesaj.</summary>
        public string Validate()
        {
            if (Dns == "custom")
            {
                if (!IsIPv4(DnsAddr.Trim()))
                    return "Özel DNS adresi geçerli bir IPv4 olmalı (örnek: 77.88.8.8).";
                int port;
                if (!int.TryParse(DnsPort.Trim(), out port) || port < 1 || port > 65535)
                    return "DNS portu 1-65535 arasında olmalı (Yandex için 1253).";
            }
            if (BlacklistOn && BlacklistHosts().Count == 0)
                return "Liste modu açık ama listede geçerli site yok. Her satıra bir adres yaz.";
            if (Mode == ConnectMode.Profile && DpiEngine.FindProfile(ProfileId) == null)
                return "Bir profil seç.";
            if (Mode == ConnectMode.Custom)
            {
                string err = ValidateArgs(CustomArgs);
                if (err != null) return err;
                if (Tokenize(CustomArgs).Contains("--blacklist") && BlacklistHosts().Count == 0)
                    return "--blacklist kullanıyorsun ama sağdaki listede site yok.";
            }
            return null;
        }

        /// <summary>Özel parametreleri goodbyedpi'nin bildiği seçeneklere göre denetler.</summary>
        public static string ValidateArgs(string args)
        {
            string raw = (args ?? "").Trim();
            if (raw.Length == 0) return "Özel parametre boş. En az bir seçenek yaz (örnek: -9).";
            if (raw.Length > 1500) return "Parametreler çok uzun.";
            foreach (char c in raw)
                if (!(char.IsLetterOrDigit(c) || " -_.:=/\\\"".IndexOf(c) >= 0))
                    return "İzin verilmeyen karakter: '" + c + "'";
            if (raw.Count(c => c == '"') % 2 != 0) return "Tırnak işareti kapanmamış.";

            var tokens = Tokenize(raw);
            for (int i = 0; i < tokens.Count; i++)
            {
                string t = tokens[i];
                if (t == "?" ) return "'?' yerine bir değer yazmalısın.";
                if (!t.StartsWith("-")) return "Beklenmeyen değer: " + t + " (önünde bir seçenek olmalı)";
                string name = t, inline = null;
                int eq = t.IndexOf('=');
                if (t.StartsWith("--") && eq > 0) { name = t.Substring(0, eq); inline = t.Substring(eq + 1); }
                var f = Flags.FirstOrDefault(x => x.Flag == name);
                if (f == null) return "Bilinmeyen seçenek: " + t;
                if (f.Arg == FlagArg.None)
                {
                    if (inline != null) return name + " değer almaz.";
                    continue;
                }
                string value = inline;
                bool nextIsValue = i + 1 < tokens.Count && !IsOption(tokens[i + 1]);
                if (value == null && nextIsValue) value = tokens[++i];
                if (value == null)
                {
                    if (f.Arg == FlagArg.Required) return name + " için değer gerekli.";
                    continue;
                }
                if (value == "?") return name + " için '?' yerine bir değer yazmalısın.";
                string err = ValidateValue(name, value);
                if (err != null) return err;
            }
            return null;
        }

        private static bool IsOption(string t)
        {
            return t.Length > 1 && t[0] == '-';
        }

        private static string ValidateValue(string name, string v)
        {
            int n;
            switch (name)
            {
                case "-f": case "-k": case "-e":
                    return int.TryParse(v, out n) && n > 0 && n <= 65535 ? null : name + " pozitif bir sayı olmalı.";
                case "--set-ttl": case "--min-ttl":
                    return int.TryParse(v, out n) && n >= 1 && n <= 255 ? null : name + " 1-255 arası olmalı.";
                case "--fake-gen":
                    return int.TryParse(v, out n) && n >= 1 && n <= 30 ? null : "--fake-gen 1-30 arası olmalı.";
                case "--fake-resend": case "--max-payload": case "--ip-id":
                    return int.TryParse(v, out n) && n >= 0 ? null : name + " sayı olmalı.";
                case "--port": case "--dns-port": case "--dnsv6-port":
                    return int.TryParse(v, out n) && n >= 1 && n <= 65535 ? null : name + " 1-65535 arası olmalı.";
                case "--dns-addr":
                {
                    return IsIPv4(v) ? null : "--dns-addr geçerli bir IPv4 olmalı.";
                }
                case "--dnsv6-addr":
                {
                    IPAddress ip;
                    return IPAddress.TryParse(v, out ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 ? null : "--dnsv6-addr geçerli bir IPv6 olmalı.";
                }
                case "--fake-from-hex":
                    return v.Length % 2 == 0 && v.All(Uri.IsHexDigit) ? null : "--fake-from-hex çift sayıda HEX karakter olmalı.";
                case "--auto-ttl":
                    return v.Split('-').Length <= 3 && v.Split('-').All(x => int.TryParse(x, out n)) ? null : "--auto-ttl biçimi: 1-4-10";
                default:
                    return null;
            }
        }

        /// <summary>Tam dört bölümlü IPv4 (IPAddress.TryParse "1.2.3" gibi kısa yazımı da kabul ettiği için).</summary>
        public static bool IsIPv4(string s)
        {
            IPAddress ip;
            return s.Split('.').Length == 4 && IPAddress.TryParse(s, out ip) && ip.AddressFamily == AddressFamily.InterNetwork;
        }

        /// <summary>Boşluğa göre böler, çift tırnak içini tek parça sayar.</summary>
        public static List<string> Tokenize(string s)
        {
            var list = new List<string>();
            var cur = new StringBuilder();
            bool quoted = false;
            foreach (char c in s ?? "")
            {
                if (c == '"') { quoted = !quoted; continue; }
                if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (cur.Length > 0) { list.Add(cur.ToString()); cur.Clear(); }
                    continue;
                }
                cur.Append(c);
            }
            if (cur.Length > 0) list.Add(cur.ToString());
            return list;
        }
    }
}
