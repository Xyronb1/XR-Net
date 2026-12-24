using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace XRNet
{
    internal static class Program
    {
        private const string MutexName = "Global\\XRNet.SingleInstance";
        private const string ShowEventName = "Global\\XRNet.Show";

        [STAThread]
        private static int Main(string[] args)
        {
            AppPaths.Ensure();
            ConfigureNetworking();

            string screenshotDir = ArgValue(args, "--screenshot");
            string selfTestFile = ArgValue(args, "--selftest");
            bool tray = args.Contains("--tray");

            if (args.Contains("--help") || args.Contains("-h"))
            {
                MessageBox.Show("XRNet.exe [--tray]\n\n--tray  Pencereyi açmadan tepside başlat (başlangıç görevi bunu kullanır).",
                    "XR Net", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            if (selfTestFile != null) return SelfTest.Run(selfTestFile);
            string benchFile = ArgValue(args, "--animbench");
            if (benchFile != null) return AnimBench.Run(benchFile);
            string tweakTestFile = ArgValue(args, "--tweaktest");
            if (tweakTestFile != null) return TweakTest.Run(tweakTestFile);
            string watchTestFile = ArgValue(args, "--watchtest");
            if (watchTestFile != null) return WatchTest.Run(watchTestFile);
            string updateTestFile = ArgValue(args, "--updatetest");
            if (updateTestFile != null) return UpdateTest.Run(updateTestFile);

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => Fatal(e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Fatal(e.ExceptionObject as Exception);

            if (screenshotDir != null)
            {
                using (var f = new MainForm(false, true))
                {
                    f.StartPosition = FormStartPosition.Manual;
                    f.Location = new System.Drawing.Point(-4000, -4000);
                    f.Shown += (s, e) => { f.SaveScreens(screenshotDir); f.Close(); };
                    Application.Run(f);
                }
                return 0;
            }

            if (!IsAdmin())
            {
                MessageBox.Show("XR Net ağ sürücüsünü (WinDivert) kullandığı için yönetici olarak çalışmalı.\nSağ tık > Yönetici olarak çalıştır.",
                    "XR Net", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }

            bool created, resume = false;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created) created = ReplaceOlder(mutex, out resume);
                if (!created)
                {
                    // Zaten açık (ör. başlangıçta tepside): pencereyi öne getir. Ön plan iznini kullanıcının
                    // az önce başlattığı bu süreç verir; yoksa Windows pencereyi arkada açar.
                    AllowSetForegroundWindow(-1);
                    try { using (var ev = EventWaitHandle.OpenExisting(ShowEventName)) ev.Set(); } catch { }
                    return 0;
                }
                Log.Info("XR Net {0} başladı{1}", AppPaths.Version, tray ? " (tepside)" : "");
                resume |= args.Contains("--connect"); // güncelleme zorunluyken kapalı bekleyen bağlantı
                Updater.Finish();
                using (var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName))
                using (var form = new MainForm(tray, false, resume))
                {
                    var listener = new Thread(() =>
                    {
                        while (true)
                        {
                            showEvent.WaitOne();
                            if (form.IsDisposed) return;
                            try { form.BeginInvoke((Action)form.ShowFromTray); } catch { return; }
                        }
                    }) { IsBackground = true };
                    listener.Start();
                    Application.Run(form);
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        /// <summary>Çalışan kopya daha eskiyse onu kapatıp kilidi devralır. resume: eskisi bağlıydı.</summary>
        private static bool ReplaceOlder(Mutex mutex, out bool resume)
        {
            resume = false;
            var older = Takeover.OlderCopies();
            if (older.Count == 0) return false;
            resume = Takeover.WasConnected();
            foreach (var old in older)
                using (old)
                {
                    Log.Info("Eski sürüm kapatılıyor, yerine {0} geçiyor", AppPaths.Version);
                    if (!Takeover.Close(old)) return false;
                }
            try { return mutex.WaitOne(5000); }
            catch (AbandonedMutexException) { return true; } // eski kopya kilidi bırakmadan kapandı; kilit artık bizde
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        private static void ConfigureNetworking()
        {
            try { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12 | (SecurityProtocolType)12288; }
            catch (NotSupportedException) { ServicePointManager.SecurityProtocol = SecurityProtocolType.Tls12; }
            ServicePointManager.DnsRefreshTimeout = 0;      // DNS yönlendirmesi devreye girince eski cevap kullanılmasın
            ServicePointManager.DefaultConnectionLimit = 32;
            ServicePointManager.Expect100Continue = false;
            // Paralel site testleri ve takılan DNS çağrıları iş parçacığı havuzunu bekletmesin
            int w, io; ThreadPool.GetMinThreads(out w, out io); ThreadPool.SetMinThreads(Math.Max(w, 32), Math.Max(io, 32));
        }

        private static string ArgValue(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        public static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static void Fatal(Exception ex)
        {
            Log.Info("Beklenmeyen hata: {0}", ex);
            MessageBox.Show("Beklenmeyen bir hata oldu:\n" + (ex != null ? ex.Message : "?") + "\n\nAyrıntı: " + AppPaths.LogFile,
                "XR Net", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    /// <summary>
    /// Bekçi testi: gerçek sürücü yerine ping çalıştırıp ağ durumlarını taklit eder (yönetici gerekmez).
    /// Senaryolar: internet geç gelir, kesilip geri gelir, DNS takılır, siteler kapanır, goodbyedpi sürekli çöker, kapat.
    /// </summary>
    internal static class WatchTest
    {
        public static int Run(string outFile)
        {
            var sb = new StringBuilder();
            int fails = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Action<bool, string> check = (ok, msg) =>
            {
                sb.AppendLine(string.Format("{0} [{1,5:0.0}s] {2}", ok ? "PASS" : "FAIL", clock.Elapsed.TotalSeconds, msg));
                if (!ok) fails++;
            };
            Func<Func<bool>, int, bool> waitFor = (cond, ms) =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < ms) { if (cond()) return true; Thread.Sleep(100); }
                return cond();
            };

            AppPaths.LogOverride = outFile + ".log";
            try { File.Delete(AppPaths.LogOverride); } catch { }
            DpiEngine.WatchOkMs = 1200;
            DpiEngine.WatchRetryMs = 400;
            DpiEngine.ErrorRetryFast = TimeSpan.FromSeconds(1);
            DpiEngine.ErrorRetrySlow = TimeSpan.FromSeconds(3);
            EngineSim.On = true;

            using (var e = new DpiEngine())
            {
                Func<string> st = () => e.State + " | " + e.StatusText + " | " + e.SubText;

                // 1) Açılışta internet yok: hata verip durmamalı, beklemeli; gelince kendiliğinden açılmalı
                EngineSim.Mode = EngineSim.NoNet;
                e.Start(true);
                Thread.Sleep(2500);
                check(e.State == DpiState.Working && e.SubText.StartsWith("İnternet bekleniyor"), "İnternet yokken bekliyor -> " + st());
                EngineSim.Mode = EngineSim.Ok;
                check(waitFor(() => e.State == DpiState.On && e.StatusText == "Erişim açık", 15000), "İnternet gelince kendiliğinden açıldı -> " + st());

                // 2) Her şey yolundayken bekçi hiçbir şeye dokunmamalı
                int starts = EngineSim.Starts;
                Thread.Sleep(4000);
                check(EngineSim.Starts == starts && e.State == DpiState.On, "Sağlıklıyken yeniden başlatma yok (" + (EngineSim.Starts - starts) + ") -> " + st());

                // 3) İnternet kesilip geri gelir
                EngineSim.Mode = EngineSim.NoNet;
                check(waitFor(() => e.StatusText == "İnternet kesildi", 6000), "Kesinti fark edildi -> " + st());
                EngineSim.Mode = EngineSim.Ok;
                check(waitFor(() => e.StatusText == "Erişim açık" && e.SubText.Contains("toparlandı"), 8000), "İnternet gelince toparlandı -> " + st());

                // 4) DNS takılır: goodbyedpi yeniden başlatılıp başka sunucuya geçmeli
                bool hasDns = DnsPicker.Find(EngineSim.LastArgs) == DnsPicker.Servers[0];
                sb.AppendLine("INFO Profil komutu: " + EngineSim.LastArgs);
                EngineSim.Mode = EngineSim.DnsBroken;
                if (hasDns)
                {
                    check(waitFor(() => DnsPicker.Find(EngineSim.LastArgs) == DnsPicker.Servers[1], 10000), "DNS takılınca yedek sunucuya geçti -> " + EngineSim.LastArgs);
                    check(waitFor(() => e.StatusText == "Erişim açık" && e.SubText.Contains("toparlandı"), 8000), "DNS sonrası toparlandı -> " + st());
                }
                else sb.AppendLine("INFO Profilde DNS yönlendirmesi yok, DNS senaryosu atlandı");
                EngineSim.Mode = EngineSim.Ok;
                waitFor(() => e.State == DpiState.On && e.StatusText == "Erişim açık", 15000);

                // 4b) Tek site kapanır, diğeri açık: tarama yok, en çok bir yenileme, "Kısmen açık"; site dönünce düzelir
                starts = EngineSim.Starts;
                EngineSim.Mode = EngineSim.OneSiteDown;
                check(waitFor(() => e.StatusText == "Kısmen açık", 12000), "Tek site kapanınca kısmen açık kaldı -> " + st());
                Thread.Sleep(3000);
                check(EngineSim.Starts - starts <= 1 && e.State == DpiState.On, "Tek site için tarama yapılmadı (yenileme: " + (EngineSim.Starts - starts) + ") -> " + st());
                EngineSim.Mode = EngineSim.Ok;
                check(waitFor(() => e.StatusText == "Erişim açık", 8000), "Site dönünce tam açığa geçti -> " + st());

                // 5) Siteler hiçbir ayarla açılmaz: yeniden başlat -> baştan tara -> hata; sonra kendiliğinden tekrar dener
                EngineSim.Mode = EngineSim.SitesBlocked;
                check(waitFor(() => e.State == DpiState.Error, 30000), "Siteler kapanınca önce onarım, sonra tarama denendi -> " + st());
                EngineSim.Mode = EngineSim.Ok;
                check(waitFor(() => e.State == DpiState.On && e.StatusText == "Erişim açık", 20000), "Hatada takılı kalmadı, kendiliğinden yeniden bağlandı -> " + st());

                // 6) goodbyedpi sürekli çöker: sonsuz döngü yerine durup sonra tekrar denemeli
                EngineSim.Mode = EngineSim.Crash;
                e.SimKill();
                check(waitFor(() => e.State == DpiState.Error && e.StatusText == "Bağlantı motoru durdu", 30000), "Sürekli çökme sınırlandı -> " + st());
                EngineSim.Mode = EngineSim.Ok;
                check(waitFor(() => e.State == DpiState.On, 20000), "Çökme sonrası kendiliğinden yeniden açıldı -> " + st());

                // 7) Kapat: bekçi bir daha açmamalı, süreç kalmamalı
                e.Stop();
                starts = EngineSim.Starts;
                Thread.Sleep(4000);
                check(e.State == DpiState.Off && EngineSim.Starts == starts, "Kapatınca kapalı kaldı -> " + st());
            }
            EngineSim.On = false;
            sb.AppendLine(fails == 0 ? "SONUÇ: TÜMÜ GEÇTİ" : "SONUÇ: " + fails + " HATA");
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
            return fails == 0 ? 0 : 1;
        }
    }

    /// <summary>Yönetici gerektirmeyen parçaları test eder ve sonucu dosyaya yazar.</summary>
    internal static class SelfTest
    {
        public static int Run(string outFile)
        {
            var sb = new StringBuilder();
            int fails = 0;
            Action<bool, string> check = (ok, msg) => { sb.AppendLine((ok ? "PASS " : "FAIL ") + msg); if (!ok) fails++; };

            // Adres ayrıştırma
            var hosts = DpiEngine.ParseHosts("https://Discord.com/app, roblox.com;  x, bad host!, www.example.org:443/path");
            check(hosts.SequenceEqual(new[] { "discord.com", "roblox.com", "www.example.org" }), "ParseHosts -> " + string.Join(",", hosts));
            check(DpiEngine.Profiles.Select(p => p.Id).Distinct().Count() == DpiEngine.Profiles.Length, DpiEngine.Profiles.Length + " benzersiz profil");
            check(DpiEngine.Profiles.Count(p => p.AutoScan) == 10, "Otomatik taramada 10 profil");
            var modesets = DpiEngine.Profiles.SelectMany(p => DpiOptions.Tokenize(p.Core)).Where(t => t.Length == 2 && char.IsDigit(t[1])).Distinct().OrderBy(t => t);
            check(string.Join("", modesets) == "-1-2-3-4-5-6-7-8-9", "Profillerle -1..-9 hazır modların hepsine ulaşılıyor");

            // goodbyedpi.exe --help çıktısındaki her seçenek menüde var mı
            string[] helpFlags =
            {
                "-p", "-q", "-r", "-s", "-a", "-m", "-f", "-k", "-n", "-e", "-w", "--port", "--ip-id", "--dns-addr", "--dns-port",
                "--dnsv6-addr", "--dnsv6-port", "--dns-verb", "--blacklist", "--allow-no-sni", "--frag-by-sni", "--set-ttl", "--auto-ttl",
                "--min-ttl", "--wrong-chksum", "--wrong-seq", "--native-frag", "--reverse-frag", "--fake-from-hex", "--fake-gen",
                "--fake-resend", "--max-payload", "-1", "-2", "-3", "-4", "-5", "-6", "-7", "-8", "-9"
            };
            var missing = helpFlags.Where(h => DpiOptions.Flags.All(f => f.Flag != h)).ToList();
            check(missing.Count == 0 && DpiOptions.Flags.Length == helpFlags.Length, "Motor seçenekleri eksiksiz (" + DpiOptions.Flags.Length + "/" + helpFlags.Length + ")" + (missing.Count > 0 ? " eksik: " + string.Join(" ", missing) : ""));

            // Motor dosyaları exe'nin içinden çıkar; silinen ya da bozulan kendiliğinden yenilenir
            string engineDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outFile)), "motor-" + Guid.NewGuid().ToString("N"));
            try
            {
                DpiEngine.ExtractBinaries(engineDir);
                Func<string> state = () => string.Join(",", Directory.GetFiles(engineDir).OrderBy(f => f).Select(f => Path.GetFileName(f) + new FileInfo(f).Length));
                string whole = state(), exe = Directory.GetFiles(engineDir, "*.exe")[0], dll = Directory.GetFiles(engineDir, "*.dll")[0];
                check(Directory.GetFiles(engineDir).Length == 3, "Motor dosyaları exe'nin içinden çıktı: " + whole);
                File.Delete(exe); File.WriteAllBytes(dll, new byte[10]);
                DpiEngine.ExtractBinaries(engineDir);
                check(state() == whole, "Silinen ve bozulan motor dosyası kendiliğinden yenilendi");
                File.WriteAllBytes(exe, new byte[10]);
                var busy = new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(700); busy.Dispose(); });
                DpiEngine.ExtractBinaries(engineDir);
                check(state() == whole, "Kısa süre kilitli kalan dosya beklenip yenilendi");
                File.WriteAllBytes(exe, new byte[10]);
                string text = "";
                using (new FileStream(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    try { DpiEngine.ExtractBinaries(engineDir); } catch (InvalidOperationException ex) { text = ex.Message; }
                check(text.Contains("antivirüs"), "Hep engellenen dosyada ne yapılacağı yazıyor -> " + text);
            }
            catch (Exception ex) { check(false, "Motor dosyaları: " + ex.Message); }
            finally { try { Directory.Delete(engineDir, true); } catch (Exception) { } }

            // Özel parametre doğrulama
            Action<string, bool> args = (a, valid) =>
            {
                string err = DpiOptions.ValidateArgs(a);
                check((err == null) == valid, "ValidateArgs \"" + a + "\" -> " + (err ?? "geçerli"));
            };
            args("-9 --dns-addr 77.88.8.8 --dns-port 1253", true);
            args("-5 --auto-ttl --max-payload --frag-by-sni", true);
            args("-5 --auto-ttl=1-4-10 --max-payload 1200", true);
            args("-e 2 --blacklist blacklist.txt --allow-no-sni", true);
            args("-9 --foo", false);
            args("--set-ttl", false);
            args("--set-ttl 999", false);
            args("--port ?", false);
            args("--fake-from-hex 16030", false);
            args("-9 & calc", false);
            args("", false);

            // Komut oluşturma
            var o = new DpiOptions();
            check(o.Compose(DpiEngine.FindProfile("tr-std")) == "-5 --set-ttl 5 " + DnsPicker.Servers[0].Args + DpiOptions.VoicePorts, "Compose tr-std -> " + o.Compose(DpiEngine.FindProfile("tr-std")));
            check(DnsPicker.Servers.All(s => DpiOptions.ValidateArgs("-5 -q " + s.Args) == null), "DNS sunucularının parametreleri geçerli");
            check(DnsPicker.Servers.All(s => (s.Port == DnsServer.QuicPort) == s.Args.StartsWith("-q ", StringComparison.Ordinal))
                && !DnsPicker.Swap("-5 " + DnsPicker.Servers[0].Args, DnsPicker.Servers[2]).Contains("-q"), "443. porttaki DNS'le QUIC kapalı, diğerlerinde açık");
            check(DnsPicker.Swap("-5 " + DpiOptions.YandexDns, DnsPicker.Servers[0]) == "-5 " + DnsPicker.Servers[0].Args
                && DnsPicker.Swap("-5 --dns-addr 1.2.3.4", DnsPicker.Servers[0]) == "-5 --dns-addr 1.2.3.4", "DNS sunucusu değiştirme (özel adrese dokunmaz)");
            var q = DnsPicker.BuildQuery("tr.rbxcdn.com", 7);
            var head = new byte[] { 0, 7, 0x81, 0x80, 0, 1, 0, 1, 0, 0, 0, 0 }.Concat(q.Skip(12));
            var alias = head.Concat(new byte[] { 0xC0, 12, 0, 5, 0, 1, 0, 0, 0, 20, 0, 2, 0xC0, 15 }).ToArray();
            var real = head.Concat(new byte[] { 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 20, 0, 4, 99, 84, 152, 87 }).ToArray();
            check(!DnsPicker.HasAddress(alias, alias.Length) && DnsPicker.HasAddress(real, real.Length) && !DnsPicker.HasAddress(real, 40), "IP'siz DNS cevabı eksik sayılıyor");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var best = DnsPicker.Pick(DnsPicker.Servers);
            sb.AppendLine("INFO DNS seçimi: " + (best == null ? "cevap yok" : best.Name + ", Roblox resimleri " + (DnsPicker.IsComplete(best) ? "çözülüyor" : "ÇÖZÜLMÜYOR")) + ", " + clock.ElapsedMilliseconds + " ms");
            check(o.Compose(DpiEngine.FindProfile("tr-alt1")) == "--set-ttl 3" + DpiOptions.VoicePorts, "Compose tr-alt1 (DNS'siz) -> " + o.Compose(DpiEngine.FindProfile("tr-alt1")));
            o = new DpiOptions { Dns = "custom", DnsAddr = "1.1.1.1", DnsPort = "5353", Quic = true, MaxPayload = true, BlacklistOn = true };
            string c1 = o.Compose(DpiEngine.FindProfile("leg-1"));
            check(c1 == "-1 --dns-addr 1.1.1.1 --dns-port 5353 -q --max-payload --blacklist blacklist.txt" + DpiOptions.VoicePorts && DpiOptions.ValidateArgs(c1) == null, "Compose ek ayarlar -> " + c1);
            o = new DpiOptions { Dns = "off" };
            string c2 = o.Compose(DpiEngine.FindProfile("tr-alt5"));
            check(c2 == "-9" + DpiOptions.VoicePorts, "Compose -9 (QUIC zaten içinde) -> " + c2);
            check(new DpiOptions { Dns = "custom", DnsAddr = "1.2.3" }.Validate() != null, "Hatalı özel DNS reddedildi");
            check(new DpiOptions { BlacklistOn = true, Blacklist = " , x" }.Validate() != null, "Boş site listesi reddedildi");
            check(DpiEngine.ParseHosts(DpiOptions.DefaultBlacklist, 5000).Count == 7, "Varsayılan site listesi 7 adres");
            foreach (var p in DpiEngine.Profiles)
                if (DpiOptions.ValidateArgs(new DpiOptions().Compose(p)) != null) check(false, "Profil komutu geçersiz: " + p.Id);

            // Gömülü binary'ler
            string tmp = Path.Combine(Path.GetTempPath(), "xrnet-selftest-bin");
            try
            {
                DpiEngine.ExtractBinaries(tmp);
                var files = Directory.GetFiles(tmp).Select(f => Path.GetFileName(f) + ":" + new FileInfo(f).Length);
                check(Directory.GetFiles(tmp).Length == 3, "Binary çıkarma -> " + string.Join(", ", files));
                DpiEngine.ExtractBinaries(tmp); // ikinci kez: aynı içerik, yazmadan geçmeli
                check(true, "Binary ikinci çıkarma (değişiklik yok)");
            }
            catch (Exception ex) { check(false, "Binary çıkarma: " + ex.Message); }
            finally { try { Directory.Delete(tmp, true); } catch { } }

            // Ağ
            var isp = DpiEngine.DetectIsp();
            check(isp.Asn != "unknown", "Sağlayıcı -> " + isp.Name + " / " + isp.Asn + " / " + isp.MaskedIp);
            DpiEngine.FlushDns();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var control = DpiEngine.Probe(DpiEngine.ControlHost, 2500);
            check(control.Ok, "TLS testi kontrol sitesi " + control.Host + " -> " + control.Detail + " (" + sw.ElapsedMilliseconds + " ms)");
            sw.Restart();
            var bad = DpiEngine.Probe("expired.badssl.com", 2500);
            check(!bad.Ok, "Geçersiz sertifika reddedildi -> " + bad.Detail + " (" + sw.ElapsedMilliseconds + " ms)");
            sw.Restart();
            var none = DpiEngine.Probe("yok-boyle-bir-site-xrnet.invalid", 2500);
            check(!none.Ok && sw.ElapsedMilliseconds < 3500, "Olmayan site hızlı reddedildi -> " + none.Detail + " (" + sw.ElapsedMilliseconds + " ms)");
            sw.Restart();
            foreach (var r in DpiEngine.ProbeAll(DpiEngine.ParseHosts(DpiEngine.DefaultTargets), 2500))
                sb.AppendLine("INFO Şu anki test " + r.Host + " -> " + (r.Ok ? "açılıyor " : "AÇILMIYOR ") + r.Detail);
            check(sw.ElapsedMilliseconds < 3500, "Paralel site testi " + sw.ElapsedMilliseconds + " ms");
            sw.Restart();
            bool raw = DpiEngine.RawNetUp();
            check(raw && sw.ElapsedMilliseconds < 3500, "DNS'siz hat kontrolü -> " + raw + " (" + sw.ElapsedMilliseconds + " ms)");

            // Hızlandırma durum okuma
            TweakManager.Refresh();
            foreach (var t in TweakManager.All)
                sb.AppendLine(string.Format("INFO Tweak {0,-16} {1,-8} {2}", t.Id, t.Status, t.Current));
            check(TweakManager.All.Count == 35, "35 hızlandırma ayarı");
            check(TweakManager.All.Select(t => t.Id).Distinct().Count() == 35, "Ayar kimlikleri benzersiz");
            check(TweakManager.All.All(t => t.Status != TweakStatus.Unknown), "Tüm ayarlar okunabildi");
            sb.AppendLine("INFO Bu cihazda olmayan ayar: " + string.Join(", ", TweakManager.All.Where(t => t.Status == TweakStatus.Unsupported).Select(t => t.Id)));
            sb.AppendLine("INFO 64 bit Windows: " + Environment.Is64BitOperatingSystem + ", 64 bit süreç: " + Environment.Is64BitProcess + ", ARM: " + DpiEngine.IsArmWindows());
            check(Environment.Is64BitProcess == Environment.Is64BitOperatingSystem, "Süreç mimarisi işletim sistemiyle aynı");
            check(!string.IsNullOrEmpty(TweakManager.TcpValue("AutoTuningLevelLocal")), "PowerShell TCP okuma -> " + TweakManager.TcpValue("AutoTuningLevelLocal"));

            // GoodbyeDPI her kaynak porttan sadece ilk cevabı geçirir; DNS kontrolü buna rağmen tam görmeli
            using (var once = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
            {
                var seen = new System.Collections.Generic.HashSet<int>();
                var fake = new Thread(() =>
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    try
                    {
                        while (true)
                        {
                            var ask = once.Receive(ref from);
                            if (!seen.Add(from.Port)) continue;
                            ask[2] = 0x81; ask[3] = 0x80; ask[7] = 1;
                            var answer = ask.Concat(new byte[] { 0xC0, 12, 0, 1, 0, 1, 0, 0, 0, 60, 0, 4, 9, 9, 9, 9 }).ToArray();
                            once.Send(answer, answer.Length, from);
                        }
                    }
                    catch (SocketException) { }
                    catch (ObjectDisposedException) { }
                }) { IsBackground = true };
                fake.Start();
                var local = new DnsServer("yerel", "127.0.0.1", "::1", ((IPEndPoint)once.Client.LocalEndPoint).Port);
                sb.AppendLine("INFO Şu an kullanılan DNS tam mı: " + DnsPicker.ActiveIsComplete());
                check(DnsPicker.IsComplete(local) && DnsPicker.IsComplete(local), "DNS kontrolü GoodbyeDPI'ın port kuralında yanılmıyor");
            }

            // Güncelleme: çalışan kopyanın eski olduğu sürüm numarasından anlaşılır
            var self = System.Reflection.Assembly.GetExecutingAssembly();
            var mine = self.GetName().Version;
            check(mine.ToString(3) == AppPaths.Version, "Exe'nin sürüm bilgisi -> " + mine);
            check(!Takeover.IsOlder(self.Location, mine) && Takeover.IsOlder(self.Location, new Version(99, 0)), "Eski kopya ayırt ediliyor");
            check(Theme.F(9f).Name == "Roboto" && Theme.N(9f).Name.StartsWith("Roboto Condensed"), "Yazı tipleri exe'den yüklendi -> " + Theme.F(9f).Name + ", " + Theme.N(9f).Name);

            sb.AppendLine("INFO Başlangıç görevi var mı: " + Startup.IsPinned());
            sb.AppendLine(fails == 0 ? "SONUÇ: TÜMÜ GEÇTİ" : "SONUÇ: " + fails + " HATA");
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
            return fails == 0 ? 0 : 1;
        }
    }

    /// <summary>Yönetici testi: eksik ayarları uygular, uygulandı mı bakar, sonra yedekten geri alır ve ilk hale
    /// döndü mü bakar. Uygulamanın kendi yedek kaydına dokunmaz (kullanıcının önceki ayarları korunur).</summary>
    internal static class TweakTest
    {
        public static int Run(string outFile)
        {
            var sb = new StringBuilder();
            int fails = 0;
            TweakManager.Refresh();
            var targets = TweakManager.All.Where(t => t.Status == TweakStatus.Missing).ToList();
            var snaps = new System.Collections.Generic.Dictionary<string, string>();
            foreach (var t in targets)
            {
                snaps[t.Id] = t.Snapshot();
                try { t.Apply(); }
                catch (Exception ex) { fails++; sb.AppendLine("FAIL uygula " + t.Id + ": " + ex.Message); }
            }
            TweakManager.Refresh();
            foreach (var t in targets)
            {
                bool ok = t.Status == TweakStatus.Applied;
                if (!ok) fails++;
                sb.AppendLine((ok ? "PASS uygulandı " : "FAIL uygulanmadı ") + t.Id + " " + snaps[t.Id] + " -> " + (t.Current.Length > 0 ? t.Current : t.Snapshot()));
            }
            foreach (var t in targets)
            {
                try { t.Restore(snaps[t.Id]); }
                catch (Exception ex) { fails++; sb.AppendLine("FAIL geri al " + t.Id + ": " + ex.Message); }
            }
            TweakManager.Refresh();
            foreach (var t in targets)
            {
                string now = t.Snapshot();
                bool ok = now == snaps[t.Id];
                if (!ok) fails++;
                sb.AppendLine((ok ? "PASS geri döndü " : "FAIL geri dönmedi ") + t.Id + " " + now);
            }
            sb.AppendLine(fails == 0 ? "SONUÇ: TÜMÜ GEÇTİ (" + targets.Count + " ayar)" : "SONUÇ: " + fails + " HATA");
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
            return fails == 0 ? 0 : 1;
        }
    }

    /// <summary>Animasyonun kare hızını ve karelerin ne kadar eşit aralıklı olduğunu ölçer (yönetici gerekmez).</summary>
    internal static class AnimBench
    {
        public static int Run(string outFile)
        {
            Application.EnableVisualStyles();
            var form = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                Location = new System.Drawing.Point(0, 0), Size = new System.Drawing.Size(260, 260), Opacity = 0.02, BackColor = Theme.Bg, TopMost = true };
            var go = new HatPanel { Dock = DockStyle.Fill };
            form.Controls.Add(go);
            var sw = new System.Diagnostics.Stopwatch();
            int startFrames = 0;
            var painted = new System.Collections.Generic.List<double>();
            HatPanel.Painted = () => { if (sw.IsRunning) painted.Add(sw.Elapsed.TotalMilliseconds); };
            form.Shown += (s, e) =>
            {
                go.Mode = GoMode.Busy;
                startFrames = Animator.Frames; sw.Start();
                var t = new System.Windows.Forms.Timer { Interval = 3000 };
                t.Tick += (s2, e2) => { t.Stop(); sw.Stop(); form.Close(); };
                t.Start();
            };
            Application.Run(form);
            double secs = sw.Elapsed.TotalSeconds;
            // Tek kare çizim maliyeti (ms): 120 kez bitmap'e çiz
            double paintMs;
            using (var f2 = new Form { Size = new System.Drawing.Size(260, 260) })
            using (var g2 = new HatPanel { Size = new System.Drawing.Size(236, 236), Mode = GoMode.Busy })
            using (var bmp = new System.Drawing.Bitmap(236, 236))
            {
                f2.Controls.Add(g2);
                var pw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 120; i++) g2.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, 236, 236));
                paintMs = pw.Elapsed.TotalMilliseconds / 120;
            }
            var gaps = painted.Zip(painted.Skip(1), (a, b) => b - a).Skip(5).ToList();
            double mean = gaps.Average(), jitter = Math.Sqrt(gaps.Average(v => (v - mean) * (v - mean)));
            string text = string.Format("sure={0:0.00}s kare={1} fps={2:0.0} kare_cizim_ms={3:0.00} aralik_ms={4:0.0} sapma_ms={5:0.00} en_uzun_ms={6:0.0}",
                secs, Animator.Frames - startFrames, (Animator.Frames - startFrames) / secs, paintMs, mean, jitter, gaps.Max());
            File.WriteAllText(outFile, text);
            return 0;
        }
    }
}
