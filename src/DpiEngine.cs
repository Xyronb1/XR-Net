using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.ServiceProcess;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace XRNet
{
    internal enum DpiState { Off, Working, On, Error }

    /// <summary>goodbyedpi.exe için hazır bir parametre seti (eski .cmd dosyalarının karşılığı).</summary>
    internal sealed class DpiProfile
    {
        public readonly string Id, Name, Core;
        /// <summary>DNS ayarı "Profile göre" iken Yandex DNS yönlendirmesi eklensin mi.</summary>
        public readonly bool UseDns;
        /// <summary>Otomatik taramada denensin mi (false: sadece elle seçilebilir).</summary>
        public readonly bool AutoScan;

        public DpiProfile(string id, string name, string core, bool useDns, bool autoScan)
        {
            Id = id; Name = name; Core = core; UseDns = useDns; AutoScan = autoScan;
        }
    }

    /// <summary>Çalıştırılacak somut komut: profil + ek ayarlarla oluşmuş parametreler.</summary>
    internal sealed class DpiRun
    {
        public readonly DpiProfile Profile;
        public readonly string Args;
        public DpiRun(DpiProfile p, string args) { Profile = p; Args = args; }
    }

    internal sealed class IspInfo
    {
        public string Name = "Bilinmiyor";
        public string Asn = "unknown";
        public string Ip = "";

        public string MaskedIp
        {
            get
            {
                int i = Ip.LastIndexOf('.');
                return i > 0 ? Ip.Substring(0, i) + ".*" : Ip;
            }
        }
    }

    internal sealed class ProbeResult
    {
        public string Host;
        public bool Ok;
        public string Detail;
    }

    /// <summary>
    /// GoodbyeDPI'ı yönetir. Hızlı yol: son çalışan profili hemen açar ve 2-3 sn'lik TLS testiyle doğrular.
    /// Test geçmezse diğer profilleri sırayla dener ve siteleri açan ilkini sağlayıcıya göre hatırlar.
    /// </summary>
    /// <summary>Bekçi testi (--watchtest): ağ durumunu taklit eder, goodbyedpi yerine ping çalıştırır.</summary>
    internal static class EngineSim
    {
        public const int Ok = 0, SitesBlocked = 1, NoNet = 2, DnsBroken = 3, Crash = 4, OneSiteDown = 5;
        public static volatile bool On;
        public static volatile int Mode;
        public static volatile string LastArgs = "";
        public static int Starts;

        public static ProbeResult Probe(string host)
        {
            bool control = host == DpiEngine.ControlHost;
            string detail;
            switch (Mode)
            {
                case NoNet: detail = "DNS HostNotFound"; break;
                // DNS bozuk: başka bir sunucuya geçilince düzelir
                case DnsBroken: detail = DnsPicker.Find(LastArgs) != DnsPicker.Servers[0] ? null : "DNS zaman aşımı"; break;
                case SitesBlocked: detail = control ? null : "TLS kesildi"; break;
                case OneSiteDown: detail = host == "roblox.com" ? "TLS kesildi" : null; break;
                default: detail = null; break;
            }
            Thread.Sleep(20);
            return new ProbeResult { Host = host, Ok = detail == null, Detail = detail ?? "ok" };
        }

        public static DnsServer PickDns(DnsServer[] candidates) { return Mode == NoNet ? null : candidates[0]; }
    }

    internal sealed class DpiEngine : IDisposable
    {
        public const string ControlHost = "www.google.com";
        public const string DefaultTargets = "discord.com, roblox.com";
        private const int ProbeTimeout = 2500, PatientTimeout = 5000;
        private const int StartupCheckMs = 700;

        // Otomatik sıra: GoodbyeDPI-Turkey betikleri (ana + alternatif 1-6) ve upstream modern modlar.
        // Elle seçilebilenler (AutoScan=false) ile -1..-9 hazır modların hepsine ulaşılır.
        // Betiklerdeki -q burada yok: QUIC paketini sessizce düşürür, engelsiz siteler (YouTube, Instagram) de her
        // açılışta cevapsız kalıp TCP'ye geçmeyi bekler. İsteyen Gelişmiş sayfasından açar.
        public static readonly DpiProfile[] Profiles =
        {
            new DpiProfile("tr-std",  "TR Standart + DNS",   "-5 --set-ttl 5",    true,  true),
            new DpiProfile("tr-alt4", "TR Alternatif 4",     "-5",                true,  true),
            new DpiProfile("tr-alt5", "TR Alternatif 5",     "-9",                true,  true),
            new DpiProfile("tr-alt3", "TR Alternatif 3",     "--set-ttl 3",       true,  true),
            new DpiProfile("mod-6",   "Modern 6 + DNS",      "-6",                true,  true),
            new DpiProfile("mod-7",   "Modern 7 + DNS",      "-7",                true,  true),
            new DpiProfile("leg-1",   "Uyumlu (eski) + DNS", "-1",                true,  true),
            new DpiProfile("tr-alt2", "TR Alternatif 2",     "-5",                false, true),
            new DpiProfile("tr-alt6", "TR Alternatif 6",     "-9",                false, true),
            new DpiProfile("tr-alt1", "TR Alternatif 1",     "--set-ttl 3",       false, true),
            new DpiProfile("leg-2",   "Eski mod 2 + DNS",    "-2",                true,  false),
            new DpiProfile("leg-3",   "Eski mod 3 + DNS",    "-3",                true,  false),
            new DpiProfile("leg-4",   "Eski mod 4 + DNS",    "-4",                true,  false),
            new DpiProfile("mod-8",   "Modern 8 + DNS",      "-8",                true,  false),
        };

        private static readonly DpiProfile CustomProfile = new DpiProfile("custom", "Özel parametre", "", false, false);

        private static readonly Dictionary<string, string> KnownIsps = new Dictionary<string, string>
        {
            { "AS9121", "Türk Telekom" }, { "AS47331", "Türk Telekom (TTNet)" }, { "AS20978", "Türk Telekom Mobil" },
            { "AS34984", "Turkcell Superonline" }, { "AS16135", "Turkcell" },
            { "AS15897", "Vodafone Net" }, { "AS15924", "Vodafone" }, { "AS12735", "TurkNet" },
        };

        private readonly object sync = new object();
        private readonly ChildJob job = new ChildJob();
        private Process proc;
        private DpiRun active;
        private CancellationTokenSource cts;
        private bool stopping;
        private int ispBusy;
        private volatile string acceptedProfileId;

        public DpiState State { get; private set; }
        public string StatusText { get; private set; }
        public string SubText { get; private set; }
        public IspInfo Isp { get; private set; }
        public DpiProfile ActiveProfile { get { var a = active; return a != null ? a.Profile : null; } }
        public string ActiveArgs { get { var a = active; return a != null ? a.Args : null; } }
        public List<ProbeResult> LastProbe { get; private set; }

        /// <summary>Durum değişince (arka plan iş parçacığından) tetiklenir.</summary>
        public event Action Changed;

        public DpiEngine()
        {
            State = DpiState.Off;
            StatusText = "Kapalı";
            SubText = "Engelli siteler açılmaz";
            Isp = new IspInfo();
            LastProbe = new List<ProbeResult>();
        }

        private void Notify()
        {
            var h = Changed;
            if (h != null) h();
        }

        private void Set(DpiState s, string text, string sub)
        {
            State = s; StatusText = text; SubText = sub ?? "";
            Log.Info("[{0}] {1}{2}", s, text, string.IsNullOrEmpty(sub) ? "" : " — " + sub);
            Notify();
        }

        /// <summary>Alt yazıyı günceller; tarama iptal edildiyse sessizce geçer.</summary>
        private void Progress(CancellationToken token, string sub)
        {
            if (token.IsCancellationRequested) return;
            SubText = sub;
            Log.Info("  {0}", sub);
            Notify();
        }

        // ---------- Profiller ----------

        public static DpiProfile FindProfile(string id)
        {
            return id == null ? null : Profiles.FirstOrDefault(p => p.Id == id);
        }

        /// <summary>Otomatik denemede sıra: bu sağlayıcıda (yoksa en son) çalışan profil en başta.</summary>
        public static List<DpiProfile> AutoOrder()
        {
            var list = Profiles.Where(p => p.AutoScan).ToList();
            string asn = Settings.Store.Get("lastAsn", null);
            string cached = asn != null ? Settings.Store.Get("profile." + asn, null) : null;
            if (cached == null) cached = Settings.Store.Get("profile.last", null);
            if (cached == null)
            {
                // Eski sürümden kalan sağlayıcı kaydı
                string key = Settings.Store.Keys().FirstOrDefault(k => k.StartsWith("profile.AS", StringComparison.Ordinal));
                if (key != null) cached = Settings.Store.Get(key, null);
            }
            var pref = FindProfile(cached);
            if (pref != null && pref.AutoScan) { list.Remove(pref); list.Insert(0, pref); }
            return list;
        }

        private static List<DpiRun> BuildRuns(DpiOptions opt)
        {
            var runs = new List<DpiRun>();
            foreach (var p in AutoOrder())
            {
                string args = opt.Compose(p);
                // Ek ayarlar yüzünden aynı komuta dönüşen profili iki kez deneme
                if (runs.All(r => r.Args != args)) runs.Add(new DpiRun(p, args));
            }
            return runs;
        }

        // ---------- Hedef siteler ----------

        public static List<string> GetTargets()
        {
            return ParseHosts(Settings.Store.Get("targets", DefaultTargets));
        }

        public static List<string> ParseHosts(string raw, int max = 6)
        {
            var list = new List<string>();
            foreach (string part in (raw ?? "").Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string h = part.Trim().ToLowerInvariant();
                int i = h.IndexOf("://", StringComparison.Ordinal);
                if (i >= 0) h = h.Substring(i + 3);
                i = h.IndexOfAny(new[] { '/', '?', '#', ':' });
                if (i >= 0) h = h.Substring(0, i);
                h = h.Trim('.');
                bool valid = h.Length > 2 && h.Length < 254 && h.Contains(".") &&
                             h.All(c => (c < 128 && char.IsLetterOrDigit(c)) || c == '-' || c == '.');
                if (valid && !list.Contains(h)) list.Add(h);
                if (list.Count >= max) break;
            }
            return list;
        }

        // ---------- Binary çıkarma ----------

        /// <summary>ARM işlemcili Windows (ör. Snapdragon dizüstüler): WinDivert sürücüsü orada yüklenemez.</summary>
        public static bool IsArmWindows()
        {
            foreach (string v in new[] { "PROCESSOR_ARCHITEW6432", "PROCESSOR_ARCHITECTURE" })
            {
                string a = Environment.GetEnvironmentVariable(v) ?? "";
                if (a.StartsWith("ARM", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        /// <summary>
        /// Exe'nin içindeki motor dosyalarını hedef klasöre koyar; eksik ya da bozuk olanı yeniler. İnternetten bir şey inmez.
        /// 64 bit Windows'ta x64, 32 bit Windows 10'da x86 sürümü kullanılır.
        /// </summary>
        public static void ExtractBinaries(string dir)
        {
            if (IsArmWindows())
                throw new InvalidOperationException("ARM işlemcili Windows'ta XR Net'in ağ sürücüsü çalışmıyor. Hızlandırma ayarları yine kullanılabilir.");
            Directory.CreateDirectory(dir);
            var asm = Assembly.GetExecutingAssembly();
            bool x64 = Environment.Is64BitOperatingSystem;
            string prefix = x64 ? "gdpi." : "gdpi32.";
            foreach (string name in new[] { EngineName + ".exe", "WinDivert.dll", x64 ? "WinDivert64.sys" : "WinDivert32.sys" })
            {
                using (var s = asm.GetManifestResourceStream(prefix + name))
                {
                    if (s == null) throw new InvalidOperationException("XRNet.exe eksik ya da bozuk. Son sürümü yeniden indir.");
                    var ms = new MemoryStream();
                    s.CopyTo(ms);
                    PutFile(Path.Combine(dir, name), ms.ToArray());
                }
            }
        }

        /// <summary>Dosya zaten aynıysa dokunmaz. Kilitliyse (kapanmakta olan eski motor, antivirüs taraması) birkaç kez dener.</summary>
        private static void PutFile(string path, byte[] want)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(want)) return;
                    File.WriteAllBytes(path, want);
                    return;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    // Sürücü yüklüyse .sys kilitli olabilir; aynı sürüm zaten yüklü demektir.
                    if (path.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) && File.Exists(path))
                    {
                        Log.Info("Ağ sürücüsü kullanımda, mevcut dosya kullanılacak.");
                        return;
                    }
                    if (attempt == 6)
                    {
                        Log.Info("Motor dosyası yazılamadı: {0}", ex.Message);
                        throw new InvalidOperationException(BlockedText);
                    }
                }
                Thread.Sleep(250 * attempt);
            }
        }

        /// <summary>Motor dosyasının ve sürecinin adı (açık kaynak projenin kendi adı; lisansı NOTICE dosyasında).</summary>
        private const string EngineName = "goodbyedpi";
        private const string EngineStopped = "Bağlantı motoru durdu";
        private static string BlockedText { get { return "XR Net'in dosyaları açılamıyor, antivirüs engelliyor olabilir. Güvenilenlere ekle: " + AppPaths.BinDir; } }

        // ---------- Sağlayıcı ----------

        public static IspInfo DetectIsp()
        {
            var info = new IspInfo();
            try
            {
                var req = (HttpWebRequest)WebRequest.Create("http://ip-api.com/json/?fields=status,isp,org,as,query");
                req.Timeout = 5000; req.ReadWriteTimeout = 5000; req.Proxy = null; req.KeepAlive = false;
                string json;
                using (var resp = req.GetResponse())
                using (var sr = new StreamReader(resp.GetResponseStream()))
                    json = sr.ReadToEnd();
                var d = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(json);
                object v;
                if (d.TryGetValue("status", out v) && (v as string) == "success")
                {
                    string asField = d.ContainsKey("as") ? (d["as"] as string ?? "") : "";
                    string asn = asField.Split(' ')[0];
                    if (asn.StartsWith("AS")) info.Asn = asn;
                    string nice;
                    info.Name = KnownIsps.TryGetValue(info.Asn, out nice) ? nice : (d.ContainsKey("isp") ? (d["isp"] as string ?? "?") : "?");
                    info.Ip = d.ContainsKey("query") ? (d["query"] as string ?? "") : "";
                }
            }
            catch (Exception ex) { Log.Info("Sağlayıcı bulunamadı: {0}", ex.Message); }
            return info;
        }

        /// <summary>Sağlayıcıyı arka planda bulur; bağlanmayı bekletmez.</summary>
        private void BeginIspLookup()
        {
            if (Interlocked.Exchange(ref ispBusy, 1) == 1) return;
            Task.Run(() =>
            {
                try
                {
                    var info = DetectIsp();
                    if (info.Asn == "unknown") return;
                    Isp = info;
                    Settings.Store.Set("lastAsn", info.Asn);
                    string accepted = acceptedProfileId;
                    if (accepted != null) Settings.Store.Set("profile." + info.Asn, accepted);
                    Notify();
                }
                finally { Interlocked.Exchange(ref ispBusy, 0); }
            });
        }

        // ---------- Erişim testi ----------

        [DllImport("dnsapi.dll", EntryPoint = "DnsFlushResolverCache")]
        private static extern bool DnsFlushResolverCache();

        /// <summary>Windows DNS önbelleğini temizler (engelli cevap önbellekte kalmasın).</summary>
        public static void FlushDns()
        {
            try { if (DnsFlushResolverCache()) return; }
            catch (Exception) { }
            Proc.Run(Proc.System32("ipconfig.exe"), "/flushdns", 8000);
        }

        /// <summary>Zaman aşımında bağlantıyı başka iş parçacığından kapatabilmek için.</summary>
        private sealed class ProbeState
        {
            private readonly object l = new object();
            private TcpClient client;
            private bool aborted;
            public volatile string Stage = "DNS";

            public bool Attach(TcpClient c)
            {
                lock (l)
                {
                    if (aborted) { c.Close(); return false; }
                    client = c;
                    return true;
                }
            }

            public void Abort()
            {
                lock (l)
                {
                    aborted = true;
                    if (client != null) { try { client.Close(); } catch { } client = null; }
                }
            }
        }

        /// <summary>
        /// Hızlı erişim testi: DNS + TCP 443 + TLS el sıkışması (sertifika doğrulamalı). Sayfa indirilmez,
        /// hiçbir uygulama açılmaz. DPI'nin baktığı şey tam olarak bu el sıkışmasıdır; geçiyorsa site açılır.
        /// </summary>
        public static ProbeResult Probe(string host, int timeoutMs)
        {
            return ProbeAll(new[] { host }, timeoutMs)[0];
        }

        private static ProbeResult ProbeCore(string host, int timeoutMs, ProbeState st)
        {
            if (EngineSim.On) { st.Abort(); return EngineSim.Probe(host); }
            var r = new ProbeResult { Host = host };
            try
            {
                IPAddress[] addrs = Dns.GetHostAddresses(host);
                IPAddress ip = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? addrs.FirstOrDefault();
                if (ip == null) { r.Detail = "DNS boş"; return r; }
                if (IsBogus(ip)) { r.Detail = "DNS engeli (" + ip + ")"; return r; }
                st.Stage = "TCP";
                var client = new TcpClient(ip.AddressFamily) { NoDelay = true };
                if (!st.Attach(client)) { r.Detail = "iptal"; return r; }
                client.Connect(ip, 443);
                st.Stage = "TLS";
                using (var ssl = new SslStream(client.GetStream(), false))
                {
                    ssl.ReadTimeout = timeoutMs;
                    ssl.WriteTimeout = timeoutMs;
                    ssl.AuthenticateAsClient(host, null, SslProtocols.Tls12 | SslProtocols.Tls11 | SslProtocols.Tls, false);
                    r.Ok = true;
                    r.Detail = "ok";
                }
            }
            catch (SocketException ex) { r.Detail = st.Stage + " " + ex.SocketErrorCode; }
            catch (AuthenticationException) { r.Detail = "TLS sertifika geçersiz (engel sayfası)"; }
            catch (IOException) { r.Detail = "TLS kesildi"; }
            catch (ObjectDisposedException) { r.Detail = "iptal"; }
            catch (Exception ex) { r.Detail = st.Stage + " " + ex.GetType().Name; }
            finally { st.Abort(); }
            return r;
        }

        /// <summary>Sağlayıcı DNS'inin engelli sitelere verdiği sahte (yerel/boş) adresler.</summary>
        private static bool IsBogus(IPAddress ip)
        {
            if (ip.AddressFamily != AddressFamily.InterNetwork) return IPAddress.IsLoopback(ip);
            byte[] b = ip.GetAddressBytes();
            return b[0] == 0 || b[0] == 127 || b[0] == 10 || (b[0] == 169 && b[1] == 254) ||
                   (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
        }

        /// <summary>Siteleri paralel test eder; toplam süre en fazla timeoutMs. Bitmeyen bağlantılar kapatılır.</summary>
        public static List<ProbeResult> ProbeAll(IEnumerable<string> hosts, int timeoutMs)
        {
            var list = hosts.ToList();
            var states = list.Select(h => new ProbeState()).ToArray();
            var tasks = list.Select((h, i) => Task.Run(() => ProbeCore(h, timeoutMs, states[i]))).ToArray();
            try { Task.WaitAll(tasks, timeoutMs); } catch (AggregateException) { }
            var res = new List<ProbeResult>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                if (tasks[i].Status == TaskStatus.RanToCompletion) { res.Add(tasks[i].Result); continue; }
                string stage = states[i].Stage;
                states[i].Abort();
                res.Add(new ProbeResult { Host = list[i], Ok = false, Detail = stage + " zaman aşımı" });
            }
            return res;
        }

        // ---------- Başlat / durdur ----------
        //
        // Eşzamanlılık kuralları:
        //  * Her çalıştırma kendi CancellationToken'ı ile çalışır; Stop() token'ı iptal eder.
        //  * Yeni çalıştırma, öncekinin görevi bitene kadar bekler (ikisi aynı anda süreç başlatamaz).
        //  * Durum değişikliği ve süreç ataması lock(sync) altında, iptal kontrolüyle birlikte yapılır:
        //    Stop()'tan sonra eski çalıştırma ne durum yazabilir ne de yeni süreç bırakabilir.

        private Task runTask;
        private CancellationToken procToken;

        /// <summary>Kayıtlı moda göre erişimi açar. waitForNetwork: açılışta internet gelene kadar bekle.</summary>
        public void Start(bool waitForNetwork) { Start(waitForNetwork, false); }

        /// <summary>onlyIfWanted: bekçinin çağrısı; kullanıcı bu arada Kapat'a bastıysa hiçbir şey yapmaz.</summary>
        private void Start(bool waitForNetwork, bool onlyIfWanted)
        {
            Task previous;
            CancellationToken token;
            lock (sync)
            {
                if (State == DpiState.Working || disposed) return;
                if (onlyIfWanted && !wantOn) return;
                if (!onlyIfWanted) lock (crashTimes) crashTimes.Clear();
                wantOn = true;
                cts = new CancellationTokenSource();
                token = cts.Token;
                previous = runTask;
                State = DpiState.Working;
            }
            acceptedProfileId = null;
            HookWatch();
            ScheduleWatch(WatchOkMs);
            Set(DpiState.Working, "Bağlanıyor", "Hazırlanıyor");
            var task = Task.Run(() =>
            {
                if (previous != null) { try { previous.Wait(30000); } catch { } }
                try { Run(token, waitForNetwork); }
                catch (OperationCanceledException)
                {
                    StopProcess(token);
                    FinishIfCurrent(token, DpiState.Off, "Kapalı", "İşlem iptal edildi");
                }
                catch (Exception ex)
                {
                    StopProcess(token);
                    Log.Info("Hata: {0}", ex);
                    FinishIfCurrent(token, DpiState.Error, "Başlatılamadı", ex.Message);
                }
            });
            lock (sync) { runTask = task; }
        }

        public void Cancel()
        {
            lock (sync) { if (cts != null) cts.Cancel(); }
        }

        public void Stop()
        {
            lock (sync) wantOn = false;
            ScheduleWatch(Timeout.Infinite);
            Cancel();
            StopProcess();
            acceptedProfileId = null;
            // Kilit altında: iptal edilmiş çalıştırmanın geç gelen "açık" yazısı bunu ezemez (Finish de kilit altında yazar).
            lock (sync) Set(DpiState.Off, "Kapalı", "Erişim koruması kapatıldı");
        }

        /// <summary>Durum yazar; çalıştırma iptal edildiyse hiçbir şey yazmadan iptal fırlatır.</summary>
        private void Finish(CancellationToken token, DpiState s, string text, string sub)
        {
            // Set kilit içinde: Changed/Log.Added dinleyicileri sadece BeginInvoke yapar, kilitlenme olmaz.
            lock (sync)
            {
                token.ThrowIfCancellationRequested();
                Set(s, text, sub);
            }
        }

        /// <summary>İptal/hata sonrası: durum hâlâ bu çalıştırmaya aitse günceller.</summary>
        private void FinishIfCurrent(CancellationToken token, DpiState s, string text, string sub)
        {
            lock (sync)
            {
                if (cts == null || cts.Token != token) return;
                if (s == DpiState.Off && State != DpiState.Working) return;
                Set(s, text, sub);
            }
        }

        private void Run(CancellationToken token, bool waitForNetwork)
        {
            var clock = Stopwatch.StartNew();
            var opt = DpiOptions.Load();
            if (!EngineSim.On)
            {
                KillOrphans();
                WarnConflicts();
                ExtractBinaries(AppPaths.BinDir);
                try { opt.WriteBlacklistFile(AppPaths.BinDir); }
                catch (Exception ex) { Log.Info("Site listesi yazılamadı: {0}", ex.Message); }
            }

            if (waitForNetwork && !WaitForNetwork(token)) return;
            BeginIspLookup();

            var targets = GetTargets();
            if (targets.Count == 0) targets = ParseHosts(DefaultTargets);
            var hosts = new List<string> { ControlHost };
            hosts.AddRange(targets);
            string key = string.Join(",", targets);

            bool manual = opt.Mode != ConnectMode.Auto;
            List<DpiRun> runs;
            if (opt.Mode == ConnectMode.Custom) runs = new List<DpiRun> { new DpiRun(CustomProfile, opt.CustomArgs.Trim()) };
            else if (opt.Mode == ConnectMode.Profile)
            {
                var p = FindProfile(opt.ProfileId) ?? Profiles[0];
                runs = new List<DpiRun> { new DpiRun(p, opt.Compose(p)) };
            }
            else runs = BuildRuns(opt);
            // Hangi DNS bütün adları (Roblox'un resim sunucusu dahil) tam çözüyorsa onu kullan. Özel komuta dokunulmaz.
            dnsAuto = opt.Mode != ConnectMode.Custom && opt.Dns == "auto";
            if (dnsAuto && runs.Any(r => DnsPicker.Find(r.Args) != null))
            {
                var server = DnsPicker.Pick(DnsPicker.Servers) ?? dnsNow;
                if (server != dnsNow) Log.Info("DNS: {0} ({1}:{2})", server.Name, server.V4, server.Port);
                dnsNow = server;
                runs = runs.Select(r => new DpiRun(r.Profile, DnsPicker.Swap(r.Args, server))).ToList();
            }

            // 1) Hızlı yol: ilk adayı hemen aç, erişim hemen gelsin; testi arkasından yap.
            var first = runs[0];
            Progress(token, "Açılıyor: " + first.Profile.Name);
            string err;
            if (!StartProcess(first, token, out err))
            {
                Finish(token, DpiState.Error, "Bağlantı açılamadı", err);
                return;
            }
            Finish(token, DpiState.On, "Erişim açık", "Hızlı kontrol yapılıyor…");
            var res = Measure(first, hosts);
            token.ThrowIfCancellationRequested();
            int score = Score(res), known = KnownScore(first.Profile, key);
            if (!manual && score < targets.Count && score < known && (score < 0 || known != int.MaxValue))
            {
                // Bu ayar daha önce çalıştı ya da internetin kendisi cevap vermedi: çoğu zaman hat o an yavaştır
                // (açılış, uyku dönüşü). Bütün profilleri taramadan önce daha sabırlı bir kez daha bak.
                Finish(token, DpiState.On, "Erişim açık", "Hat yavaş, bir daha bakılıyor…");
                var again = Measure(first, hosts, PatientTimeout);
                token.ThrowIfCancellationRequested();
                if (Score(again) >= score) { res = again; score = Score(again); }
                if (!res[0].Ok && !RawNetUp())
                {
                    // Hat yok: taramak bir şey değiştirmez, bekçi internet gelince kendisi açar
                    StopProcess(token);
                    Finish(token, DpiState.Error, "İnternet yok", "Gelince kendiliğinden açılacak");
                    return;
                }
            }
            if (manual || score == targets.Count || (score > 0 && score >= known))
            {
                Accept(token, first, res, clock, key, !manual);
                return;
            }

            // 2) İlk aday yetmedi: diğer profilleri dene.
            Finish(token, DpiState.Working, "Daha uygun ayar aranıyor",
                string.Format("{0}: {1}/{2} site açıldı, diğer profiller deneniyor", first.Profile.Name, Math.Max(0, score), targets.Count));
            DpiRun best = score > 0 ? first : null;
            int bestScore = score;
            var bestRes = res;
            bool anyControl = res[0].Ok;
            for (int i = 1; i < runs.Count; i++)
            {
                token.ThrowIfCancellationRequested();
                var r = runs[i];
                Progress(token, string.Format("Profil {0}/{1} deneniyor: {2}", i + 1, runs.Count, r.Profile.Name));
                if (!StartProcess(r, token, out err)) { Log.Info("    {0} başlatılamadı: {1}", r.Profile.Id, err); continue; }
                res = Measure(r, hosts);
                token.ThrowIfCancellationRequested();
                if (res[0].Ok) anyControl = true;
                int s = Score(res);
                if (s == targets.Count) { Accept(token, r, res, clock, key, true); return; }
                if (s > bestScore) { bestScore = s; best = r; bestRes = res; }
            }

            // 3) Tam çözen yok: en çok siteyi açanı bırak.
            if (best != null && bestScore > 0)
            {
                if (!ReferenceEquals(active, best) && !StartProcess(best, token, out err))
                {
                    Finish(token, DpiState.Error, "Bağlantı açılamadı", err);
                    return;
                }
                Accept(token, best, bestRes, clock, key, true);
                return;
            }
            StopProcess(token);
            if (!anyControl && !Probe(ControlHost, ProbeTimeout).Ok)
                Finish(token, DpiState.Error, "İnternet yok", "Önce internet bağlantını kontrol et");
            else
                Finish(token, DpiState.Error, "Çözüm bulunamadı", "Test siteleri hiçbir profille açılmadı. Adresleri kontrol et ya da Gelişmiş'ten başka ayar dene.");
        }

        /// <summary>İnternet gelene kadar bekler (süre sınırı yok: Wi-Fi geç bağlansa da kendiliğinden açılır).
        /// Ağ değişince hemen tekrar bakar. DNS bozuk ama hat çalışıyorsa ~15 sn sonra devam eder
        /// (goodbyedpi'ın Yandex DNS yönlendirmesi bunu zaten düzeltir).</summary>
        private bool WaitForNetwork(CancellationToken token)
        {
            Progress(token, "İnternet bekleniyor");
            var sw = Stopwatch.StartNew();
            bool told = false;
            int rawOnly = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (Probe(ControlHost, 3000).Ok) return true;
                if (RawNetUp()) { if (++rawOnly >= 3) { Log.Info("  Hat var ama DNS cevap vermiyor, yine de açılıyor"); return true; } }
                else rawOnly = 0;
                if (!told && sw.Elapsed.TotalSeconds > 60)
                {
                    told = true;
                    Progress(token, "İnternet bekleniyor · gelince otomatik açılacak");
                }
                WaitHandle.WaitAny(new[] { token.WaitHandle, netEvent }, 3000);
            }
        }

        /// <summary>DNS önbelleğini temizleyip kontrol sitesi + hedefleri paralel test eder.</summary>
        private static List<ProbeResult> Measure(DpiRun run, List<string> hosts, int timeoutMs = ProbeTimeout)
        {
            FlushDns();
            var sw = Stopwatch.StartNew();
            var res = ProbeAll(hosts, timeoutMs);
            Log.Info("    {0} ({1} ms): {2}", run.Profile.Id, sw.ElapsedMilliseconds,
                string.Join(", ", res.Select(r => r.Host + ":" + (r.Ok ? "ok" : r.Detail))));
            return res;
        }

        /// <summary>İnternet (kontrol sitesi) çalışıyorsa açılan hedef sayısı, çalışmıyorsa -1.</summary>
        private static int Score(List<ProbeResult> res)
        {
            return res[0].Ok ? res.Skip(1).Count(r => r.Ok) : -1;
        }

        /// <summary>Bu profilin aynı site listesiyle daha önce aldığı kısmi sonuç (kapalı bir site varsa her seferinde tüm profilleri taramamak için).</summary>
        private static int KnownScore(DpiProfile p, string key)
        {
            string v = Settings.Store.Get("score." + p.Id, null);
            if (v == null) return int.MaxValue;
            int bar = v.IndexOf('|');
            int n;
            if (bar < 0 || v.Substring(bar + 1) != key || !int.TryParse(v.Substring(0, bar), out n)) return int.MaxValue;
            return n;
        }

        private void Accept(CancellationToken token, DpiRun run, List<ProbeResult> res, Stopwatch clock, string key, bool remember)
        {
            token.ThrowIfCancellationRequested();
            var targetRes = res.Skip(1).ToList();
            int ok = targetRes.Count(r => r.Ok);
            if (remember)
            {
                Settings.Store.Set("profile.last", run.Profile.Id);
                Settings.Store.Set("score." + run.Profile.Id, ok + "|" + key);
                if (Isp.Asn != "unknown") Settings.Store.Set("profile." + Isp.Asn, run.Profile.Id);
                acceptedProfileId = run.Profile.Id;
            }
            LastProbe = targetRes;
            watchHosts = res.Select(r => r.Host).ToList();
            watchOk = ok;
            failStreak = 0;
            partialStreak = 0;
            netDown = false;
            string text = ok == targetRes.Count ? "Erişim açık" : !res[0].Ok ? "İnternet yanıt vermiyor" : ok == 0 ? "Açık, siteler açılmadı" : "Kısmen açık";
            Finish(token, DpiState.On, text, string.Format("{0}/{1} test sitesi açık · {2:0.0} sn'de bağlandı",
                ok, targetRes.Count, clock.Elapsed.TotalSeconds));
        }

        /// <summary>Motoru başlatır; önce dosyalarını denetler, eksik ya da bozuksa exe'nin içinden yeniler. İptal edilmiş çalıştırmada yeni süreç bırakmaz (OperationCanceledException).</summary>
        private bool StartProcess(DpiRun run, CancellationToken token, out string error)
        {
            error = null;
            StopProcess(token);
            token.ThrowIfCancellationRequested();
            string exe = Path.Combine(AppPaths.BinDir, EngineName + ".exe");
            string procArgs = run.Args;
            if (EngineSim.On)
            {
                // Test: goodbyedpi yerine zararsız ping; "çöküyor" modunda ~2 sn sonra kendiliğinden kapanır
                EngineSim.LastArgs = run.Args;
                Interlocked.Increment(ref EngineSim.Starts);
                exe = Proc.System32("ping.exe");
                procArgs = EngineSim.Mode == EngineSim.Crash ? "-n 3 127.0.0.1" : "-n 900 127.0.0.1";
            }
            else
            {
                try { ExtractBinaries(AppPaths.BinDir); }
                catch (Exception ex) { error = ex.Message; return false; }
            }
            var psi = new ProcessStartInfo(exe, procArgs)
            {
                WorkingDirectory = AppPaths.BinDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            var output = new List<string>();
            Process np;
            try { np = Process.Start(psi); }
            catch (Exception ex)
            {
                Log.Info("    Motor başlatılamadı: {0}", ex.Message);
                error = BlockedText; // dosya az önce yerine kondu: ya silindi ya da çalışması engellendi
                return false;
            }
            job.Add(np);
            DataReceivedEventHandler onData = (s, e) =>
            {
                if (e.Data == null) return;
                lock (output) { if (output.Count < 60) output.Add(e.Data); }
            };
            np.OutputDataReceived += onData;
            np.ErrorDataReceived += onData;
            np.BeginOutputReadLine();
            np.BeginErrorReadLine();
            try { np.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }

            // Hatalı parametre veya sürücü sorunu olursa goodbyedpi hemen kapanır.
            if (np.WaitForExit(StartupCheckMs))
            {
                string text;
                lock (output) text = string.Join(" | ", output.Where(l => l.Trim().Length > 0).Reverse().Take(4).Reverse());
                text = System.Text.RegularExpressions.Regex.Replace(text, EngineName + @"(\.exe)?", "motor", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                Log.Info("    Motor kapandı (kod {0}): {1}", np.ExitCode, text);
                error = text.IndexOf("filter", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("driver", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Ağ sürücüsü açılamadı. Antivirüs engelliyor olabilir ya da başka bir DPI programı çalışıyor."
                    : "Bağlantı motoru hemen kapandı: " + (text.Length > 0 ? text : "parametreleri kontrol et");
                np.Dispose();
                return false;
            }
            np.EnableRaisingEvents = true;
            np.Exited += OnProcessExited;
            bool cancelled;
            lock (sync)
            {
                cancelled = token.IsCancellationRequested;
                if (!cancelled) { proc = np; active = run; procToken = token; stopping = false; }
            }
            if (cancelled)
            {
                // Başlatma sürerken Durdur'a basıldı: yeni süreci sahipsiz bırakma
                KillQuietly(np);
                throw new OperationCanceledException(token);
            }
            Log.Info("    Parametreler: {0}", run.Args);
            return true;
        }

        private void OnProcessExited(object sender, EventArgs e)
        {
            var dead = sender as Process;
            DpiRun run;
            CancellationToken token;
            lock (sync)
            {
                if (stopping || dead == null || dead != proc) return;
                run = active;
                token = procToken;
                proc = null;
            }
            try { dead.Dispose(); } catch { }
            if (State != DpiState.On || run == null || token.IsCancellationRequested) return;

            // Sürekli çöküyorsa (antivirüs vb.) sonsuz döngüye girme: 2 dakikada 5'ten fazlaysa dur, bekçi sonra yeniden dener.
            bool tooMany;
            lock (crashTimes)
            {
                var now = DateTime.UtcNow;
                crashTimes.Enqueue(now);
                while (crashTimes.Count > 0 && now - crashTimes.Peek() > TimeSpan.FromMinutes(2)) crashTimes.Dequeue();
                tooMany = crashTimes.Count > 5;
            }
            if (tooMany)
            {
                Log.Info("Motor 2 dakikada 5 kez kapandı, yeniden başlatma bekletiliyor");
                SetErrorIfCurrent(token, EngineStopped, "Sürekli kapanıyor (antivirüs engelliyor olabilir). Birkaç dakika sonra tekrar denenecek.");
                return;
            }
            Log.Info("Motor beklenmedik şekilde kapandı, yeniden başlatılıyor");
            try
            {
                string err;
                if (!StartProcess(run, token, out err)) SetErrorIfCurrent(token, EngineStopped, err);
            }
            catch (OperationCanceledException) { }
        }

        private void SetErrorIfCurrent(CancellationToken token, string text, string sub)
        {
            lock (sync)
            {
                if (token.IsCancellationRequested || State == DpiState.Off) return;
                Set(DpiState.Error, text, sub);
            }
        }

        /// <summary>Çalışan goodbyedpi sürecini kapatır. token verilirse sadece o çalıştırmanın sürecini kapatır.</summary>
        private void StopProcess(CancellationToken? onlyFor = null)
        {
            Process p;
            lock (sync)
            {
                if (proc == null) return;
                if (onlyFor.HasValue && procToken != onlyFor.Value) return;
                p = proc; proc = null; active = null; stopping = true;
            }
            KillQuietly(p);
        }

        private static void KillQuietly(Process p)
        {
            try { if (!p.HasExited) { p.Kill(); p.WaitForExit(3000); } }
            catch (Exception ex) { Log.Info("Motor durdurulamadı: {0}", ex.Message); }
            finally { p.Dispose(); }
        }

        /// <summary>Önceki çökmeden kalmış, bizim klasörümüzdeki goodbyedpi süreçlerini kapatır.</summary>
        private static void KillOrphans()
        {
            foreach (var p in Process.GetProcessesByName(EngineName))
            {
                try
                {
                    string path = p.MainModule.FileName;
                    if (path.StartsWith(AppPaths.BinDir, StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(2000); }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }

        /// <summary>Kullanıcının eski GoodbyeDPI kurulumu çalışıyorsa uyarır (iki WinDivert filtresi çakışır).</summary>
        private static void WarnConflicts()
        {
            foreach (var p in Process.GetProcessesByName(EngineName))
            {
                try
                {
                    string path = "";
                    try { path = p.MainModule.FileName; } catch { }
                    if (!path.StartsWith(AppPaths.BinDir, StringComparison.OrdinalIgnoreCase))
                        Log.Info("UYARI: Başka bir DPI programı çalışıyor ({0}). Çakışma olabilir; o kurulumu kapatman önerilir.", path == "" ? "servis" : path);
                }
                finally { p.Dispose(); }
            }
        }

        // ---------- Bekçi: açıkken bağlantıyı izler, kopunca kendini toparlar ----------
        //
        //  * 30 sn'de bir (ağ değişince / uykudan dönünce birkaç sn içinde) kontrol sitesi + hedefler denenir.
        //    Her şey yolundaysa hiçbir şey yapılmaz, günlüğe de yazılmaz.
        //  * İnternet tamamen gittiyse (IP'ye bile bağlanılamıyorsa) sadece beklenir.
        //  * Sadece bazı siteler takıldıysa (diğerleri açık): ayar çalışıyor demektir, tarama yapılıp açık bağlantılar
        //    koparılmaz. Üç tur üst üste kapalıysa goodbyedpi bir kez yenilenir, düzelmezse "Kısmen açık" kabul edilir.
        //  * İnternet var ama siteler/DNS tamamen takıldıysa: 5 sn sonra bir daha bakılır (anlık takılma olabilir);
        //    yine kötüyse goodbyedpi yeniden başlatılır (DNS hatasıysa yedek Yandex sunucusuna geçilir);
        //    o da yetmezse baştan en uygun profil aranır.
        //  * Hata durumunda takılı kalınmaz: hat gelince kendiliğinden yeniden denenir.

        internal static int WatchOkMs = 30000, WatchRetryMs = 5000;
        internal static TimeSpan ErrorRetrySlow = TimeSpan.FromMinutes(5), ErrorRetryFast = TimeSpan.FromSeconds(15);
        private const int WatchProbeMs = 4000, PartialPatience = 3;
        private const int DnsCheckEvery = 10; // sağlıklıyken kaç turda bir DNS'in eksiksizliğine bakılır (~5 dk)
        private static readonly IPEndPoint[] RawTargets =
        {
            new IPEndPoint(IPAddress.Parse("1.1.1.1"), 443),
            new IPEndPoint(IPAddress.Parse("8.8.8.8"), 443),
            new IPEndPoint(IPAddress.Parse("77.88.8.8"), 443),
        };

        private readonly AutoResetEvent netEvent = new AutoResetEvent(false);
        private readonly Queue<DateTime> crashTimes = new Queue<DateTime>();
        private Timer watchTimer;
        private bool watchHooked, disposed;
        private int watchBusy;
        private volatile bool wantOn;
        private volatile bool dnsAuto;
        private DnsServer dnsNow = DnsPicker.Servers[0];
        private int dnsRound;
        private volatile bool quickCheck;
        private int failStreak, partialStreak;
        private bool netDown;
        private DateTime lastAutoStart = DateTime.MinValue;
        private List<string> watchHosts;
        private int watchOk;

        /// <summary>DNS kullanmadan, doğrudan IP'ye TCP ile hat var mı bakar (3 sn).</summary>
        public static bool RawNetUp()
        {
            if (EngineSim.On) return EngineSim.Mode != EngineSim.NoNet;
            var clients = RawTargets.Select(ep => new TcpClient(AddressFamily.InterNetwork)).ToArray();
            try
            {
                var tasks = RawTargets.Select((ep, i) => clients[i].ConnectAsync(ep.Address, ep.Port)).ToList();
                var sw = Stopwatch.StartNew();
                while (tasks.Count > 0)
                {
                    int left = 3000 - (int)sw.ElapsedMilliseconds;
                    if (left <= 0) return false;
                    int i = Task.WaitAny(tasks.ToArray(), left);
                    if (i < 0) return false;
                    if (tasks[i].Status == TaskStatus.RanToCompletion) return true;
                    tasks.RemoveAt(i);
                }
                return false;
            }
            catch (Exception) { return false; }
            finally
            {
                foreach (var c in clients) { try { c.Close(); } catch { } }
            }
        }

        private void HookWatch()
        {
            lock (sync)
            {
                if (disposed) return;
                if (watchTimer == null) watchTimer = new Timer(_ => WatchTick(), null, Timeout.Infinite, Timeout.Infinite);
                if (watchHooked) return;
                watchHooked = true;
            }
            try
            {
                NetworkChange.NetworkAddressChanged += OnNetChanged;
                NetworkChange.NetworkAvailabilityChanged += OnNetAvailability;
                SystemEvents.PowerModeChanged += OnPowerMode;
            }
            catch (Exception ex) { Log.Info("Ağ olayları dinlenemedi: {0}", ex.Message); }
        }

        private void ScheduleWatch(int ms)
        {
            lock (sync)
            {
                if (watchTimer == null || disposed) return;
                try { watchTimer.Change(ms, Timeout.Infinite); } catch (ObjectDisposedException) { }
            }
        }

        private void OnNetChanged(object sender, EventArgs e)
        {
            netEvent.Set();
            quickCheck = true;
            if (wantOn) ScheduleWatch(4000);
        }

        private void OnNetAvailability(object sender, NetworkAvailabilityEventArgs e) { OnNetChanged(sender, e); }

        private void OnPowerMode(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume) return;
            Log.Info("Uykudan dönüldü, bağlantı kontrol edilecek");
            netEvent.Set();
            quickCheck = true;
            if (wantOn) ScheduleWatch(5000);
        }

        private void WatchTick()
        {
            if (Interlocked.Exchange(ref watchBusy, 1) == 1) return;
            quickCheck = false;
            int next = WatchOkMs;
            try { next = WatchOnce(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Info("Bekçi hatası: {0}", ex.Message); }
            finally
            {
                Interlocked.Exchange(ref watchBusy, 0);
                // Kontrol sürerken ağ değiştiyse bir sonraki kontrolü erkene al
                if (quickCheck) next = Math.Min(next, 4000);
                if (wantOn) ScheduleWatch(next);
            }
        }

        private void WatchStatus(CancellationToken token, string text, string sub)
        {
            lock (sync)
            {
                if (token.IsCancellationRequested || State != DpiState.On) return;
                Set(DpiState.On, text, sub);
            }
        }

        /// <summary>
        /// Test siteleri açıkken de DNS bir adı eksik çözmeye başlamış olabilir (Roblox resimleri kaybolur). Daha iyisi varsa
        /// GoodbyeDPI o sunucuyla yenilenir; açık bağlantılar kopmaz, GoodbyeDPI yalnız yeni bağlantıların ilk paketine dokunur.
        /// </summary>
        private void CheckDns(DpiRun run, CancellationToken token)
        {
            var used = dnsAuto ? DnsPicker.Find(run.Args) : null;
            if (used == null || DnsPicker.ActiveIsComplete() || DnsPicker.ActiveIsComplete()) return; // tek kayıp paket yanıltmasın
            // Aynı porttaki sunucuların cevabı da GoodbyeDPI'a takılır, sadece farklı porttakiler sınanabilir
            var best = DnsPicker.Pick(DnsPicker.Servers.Where(s => s.Port != used.Port).ToArray());
            if (best == null || !DnsPicker.IsComplete(best)) return;
            Log.Info("Bekçi: {0} bazı adları eksik çözüyor, {1} kullanılacak", used.Name, best.Name);
            dnsNow = best;
            string err;
            if (!StartProcess(new DpiRun(run.Profile, DnsPicker.Swap(run.Args, best)), token, out err)) SetErrorIfCurrent(token, EngineStopped, err);
            FlushDns();
        }

        /// <summary>Bir kontrol turu; dönen değer bir sonraki kontrole kadar beklenecek ms.</summary>
        private int WatchOnce()
        {
            if (!wantOn) return WatchOkMs;
            Task rt;
            DpiState st;
            CancellationToken token;
            DpiRun run;
            List<string> hosts;
            lock (sync) { rt = runTask; st = State; token = procToken; run = active; hosts = watchHosts; }
            if (rt != null && !rt.IsCompleted) return WatchOkMs; // bağlanma/tarama sürüyor

            if (st == DpiState.Error)
            {
                if (!RawNetUp()) return WatchRetryMs * 2;
                // "İnternet yok" ise hat gelir gelmez; diğer hatalarda (çözüm yok, sürücü) seyrek dene.
                TimeSpan wait = StatusText == "İnternet yok" ? ErrorRetryFast : ErrorRetrySlow;
                if (DateTime.UtcNow - lastAutoStart < wait) return WatchOkMs;
                lastAutoStart = DateTime.UtcNow;
                if (!wantOn) return WatchOkMs;
                Log.Info("Bekçi: hata durumundan tekrar bağlanılıyor");
                Start(false, true);
                return WatchOkMs;
            }
            if (st != DpiState.On || run == null || hosts == null || token.IsCancellationRequested) return WatchOkMs;

            var res = ProbeAll(hosts, WatchProbeMs);
            token.ThrowIfCancellationRequested();
            int ok = res.Skip(1).Count(r => r.Ok);
            if (res[0].Ok && ok >= watchOk)
            {
                if (failStreak > 0 || partialStreak > 0 || netDown || ok > watchOk)
                {
                    Log.Info("Bekçi: bağlantı normale döndü");
                    LastProbe = res.Skip(1).ToList();
                    WatchStatus(token, ok == res.Count - 1 ? "Erişim açık" : "Kısmen açık",
                        string.Format("{0}/{1} test sitesi açık · bağlantı toparlandı", ok, res.Count - 1));
                }
                failStreak = 0;
                partialStreak = 0;
                watchOk = ok;
                netDown = false;
                if (++dnsRound % DnsCheckEvery == 0) CheckDns(run, token);
                return WatchOkMs;
            }

            string why = string.Join(", ", res.Where(r => !r.Ok).Select(r => r.Host + ":" + r.Detail));
            if (!res[0].Ok && !RawNetUp())
            {
                if (!netDown)
                {
                    netDown = true;
                    Log.Info("Bekçi: internet kesildi ({0}), geri gelmesi bekleniyor", why);
                    WatchStatus(token, "İnternet kesildi", "Geri gelince otomatik toparlanacak…");
                }
                return WatchRetryMs;
            }

            if (res[0].Ok && ok > 0 && !netDown && failStreak == 0)
            {
                partialStreak++;
                Log.Info("Bekçi: bazı siteler kapalı, tur {0}: {1}", partialStreak, why);
                if (partialStreak < PartialPatience) return WatchRetryMs * 2;
                if (partialStreak == PartialPatience)
                {
                    WatchStatus(token, "Bağlantı toparlanıyor", "Kısa sürer…");
                    FlushDns();
                    string perr;
                    if (!StartProcess(run, token, out perr)) SetErrorIfCurrent(token, EngineStopped, perr);
                    return WatchRetryMs;
                }
                // Yenilemek de yetmedi: büyük ihtimalle sitenin kendi sorunu. Açılınca durum kendiliğinden düzelir.
                partialStreak = 0;
                watchOk = ok;
                LastProbe = res.Skip(1).ToList();
                WatchStatus(token, "Kısmen açık", string.Format("{0}/{1} test sitesi açık · {2} cevap vermiyor. Kapatıp açınca başka ayarlar denenir.", ok, res.Count - 1,
                    string.Join(", ", res.Skip(1).Where(r => !r.Ok).Select(r => r.Host))));
                return WatchOkMs;
            }

            // Hat var: sorun DNS'te ya da DPI aşmada.
            if (netDown) { netDown = false; failStreak = 1; } // kesinti sonrası beklemeden onarıma geç
            failStreak++;
            Log.Info("Bekçi: sorun {0}/3: {1}", failStreak, why);
            if (failStreak == 1) return WatchRetryMs; // anlık takılma olabilir, bir daha bak

            if (failStreak == 2)
            {
                string args = run.Args;
                bool dnsIssue = res.Any(r => !r.Ok && r.Detail.StartsWith("DNS", StringComparison.Ordinal));
                var used = dnsIssue ? DnsPicker.Find(args) : null;
                if (used != null)
                {
                    // Elle Yandex seçildiyse sadece Yandex'in diğer sunucusuna geçilir
                    var others = DnsPicker.Servers.Where(s => s != used && (dnsAuto || s.Name.StartsWith("Yandex", StringComparison.Ordinal))).ToArray();
                    var next = DnsPicker.Pick(others) ?? others[0];
                    args = DnsPicker.Swap(args, next);
                    dnsNow = next;
                    Log.Info("Bekçi: DNS sunucusu değiştiriliyor ({0})", next.Name);
                }
                WatchStatus(token, "Bağlantı toparlanıyor", "Yeniden bağlanıyor…");
                FlushDns();
                string err;
                if (!StartProcess(new DpiRun(run.Profile, args), token, out err))
                {
                    SetErrorIfCurrent(token, EngineStopped, err);
                    return WatchOkMs;
                }
                return WatchRetryMs;
            }

            // Yeniden başlatma da yetmedi: en uygun ayarı baştan ara (mevcut profil yine ilk denenir).
            Log.Info("Bekçi: yeniden başlatma yetmedi, en uygun ayar baştan aranıyor");
            failStreak = 0;
            lastAutoStart = DateTime.UtcNow;
            lock (sync)
            {
                // Kullanıcı bu arada kapattıysa ya da süreç değiştiyse dokunma
                if (!wantOn || token.IsCancellationRequested) return WatchOkMs;
                if (cts != null) cts.Cancel();
            }
            StopProcess();
            Start(false, true);
            return WatchOkMs;
        }

        /// <summary>Test: süreci 'beklenmedik şekilde' öldürür (çökme taklidi).</summary>
        internal void SimKill()
        {
            Process p;
            lock (sync) p = proc;
            if (p != null) { try { p.Kill(); } catch { } }
        }

        // ---------- Eski GoodbyeDPI servisi ----------

        public const string LegacyService = "GoodbyeDPI";

        /// <summary>Eski .cmd kurulumundan kalan GoodbyeDPI servisi çalışıyor mu?</summary>
        public static bool LegacyServiceRunning()
        {
            try
            {
                using (var sc = new ServiceController(LegacyService))
                    return sc.Status == ServiceControllerStatus.Running || sc.Status == ServiceControllerStatus.StartPending;
            }
            catch (InvalidOperationException) { return false; } // servis yok
        }

        /// <summary>Eski servis kurulu ve çalışıyor ya da açılışta başlayacak durumda mı (devre dışı değilse)?</summary>
        public static bool LegacyServiceInstalled()
        {
            try
            {
                using (var sc = new ServiceController(LegacyService))
                    return sc.Status != ServiceControllerStatus.Stopped || sc.StartType != ServiceStartMode.Disabled;
            }
            catch (InvalidOperationException) { return false; }
        }

        /// <summary>
        /// Eski GoodbyeDPI servisini durdurur ve sistemden kaldırır. Önce ayarı geri yüklenebilir .reg olarak
        /// ProgramData\XRNet altına yedekler (çift tıklayıp yeniden kurabilirsin). Servisin dosyalarına dokunmaz.
        /// </summary>
        public static string RemoveLegacyService()
        {
            string backup = Path.Combine(AppPaths.DataDir, "eski-dpi-servisi-yedek-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".reg");
            string output;
            int code = Proc.Run(Proc.System32("reg.exe"), "export \"HKLM\\SYSTEM\\CurrentControlSet\\Services\\" + LegacyService + "\" \"" + backup + "\" /y", 15000, out output);
            if (code != 0 || !File.Exists(backup)) throw new InvalidOperationException("Servis yedeklenemedi, kaldırma iptal: " + output.Trim());
            using (var sc = new ServiceController(LegacyService))
            {
                if (sc.Status != ServiceControllerStatus.Stopped && sc.Status != ServiceControllerStatus.StopPending) sc.Stop();
                sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(15));
            }
            code = Proc.Run(Proc.System32("sc.exe"), "delete " + LegacyService, 15000, out output);
            if (code != 0) throw new InvalidOperationException("Servis silinemedi: " + output.Trim());
            Log.Info("Eski DPI servisi kaldırıldı. Yedek: {0}", backup);
            return backup;
        }

        public void Dispose()
        {
            wantOn = false;
            bool hooked;
            lock (sync)
            {
                disposed = true;
                hooked = watchHooked;
                watchHooked = false;
                if (watchTimer != null) { watchTimer.Dispose(); watchTimer = null; }
            }
            if (hooked)
            {
                try
                {
                    NetworkChange.NetworkAddressChanged -= OnNetChanged;
                    NetworkChange.NetworkAvailabilityChanged -= OnNetAvailability;
                    SystemEvents.PowerModeChanged -= OnPowerMode;
                }
                catch (Exception) { }
            }
            Cancel();
            StopProcess();
            job.Dispose();
        }
    }
}
