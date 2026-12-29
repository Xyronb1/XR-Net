using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace XRNet
{
    /// <summary>İmzası doğrulanmış yayın bilgisi.</summary>
    internal sealed class UpdateInfo
    {
        public Version Version;
        public string Tag, File, Sha256;
        /// <summary>Sürümün GitHub sayfası; kullanıcı "GitHub'da gör"e basınca tarayıcıda açılır.</summary>
        public string Page { get { return Web.Home + "/releases/" + (Tag == null ? "latest" : "tag/" + Tag); } }
        public long Size;
        public string[] Notes;
        /// <summary>Bugüne kadar yayınlanan sürümler; kaç güncelleme atlandığı buradan sayılır.</summary>
        public Version[] History;
        public string Name { get { return Version.ToString(3); } }

        /// <summary>İlk üç güncelleme ertelenebilir, dördüncüsü yayınlandığı an zorunlu olur.</summary>
        public const int MaxLater = 3;

        /// <summary>Verilen sürüm kaç güncelleme geride (en az 1).</summary>
        public int Behind(Version current) { return Math.Max(1, History.Where(v => v > current && v <= Version).Distinct().Count()); }
        public bool Forced { get { return Behind(new Version(AppPaths.Version)) > MaxLater; } }
        /// <summary>Bundan sonra daha kaç güncelleme ertelenebilir.</summary>
        public int Left { get { return Math.Max(0, MaxLater - Behind(new Version(AppPaths.Version))); } }
    }

    /// <summary>update.json: hangi platformda hangi sürüm var. İmzası tutmayan dosyaya hiç bakılmaz.</summary>
    internal static class UpdateManifest
    {
        // Özel anahtar repoda değil (tools\yayinla.ps1). Burada sadece doğrulamaya yarayan açık anahtar durur.
        private const string PublicModulus =
            "r/ORm07LK029S3a5dDK3a9mkqA+ITsccW+JUYqkC6EJFPYtwODZCM+3Hx5Ks3q8d5EM/uTQfLVWjwTfrR8GmZh9XCKStd1rI" +
            "Ai4bXSvB4fVUQoXQnGZrWzs2FycsLNJizSHfnSQ0HOuhIfhjLp2xoVDKrjmORRqwQD77I6mQXSYK9oH9o+Cqx7sz71PwvD7J" +
            "CaiHqbmdLpv6D4s814NruKbJMU3BenE0hwDjgACWurq8DhxFjg0kKeyQISI/DhGfLcyzbzuqjGgPqydz79Uj/ksNolwU9eCi" +
            "Cbkvg5OqRtl7GvlklrM/211mJ/PSy/xdvVXXAFOrHBPifrr4eYSwImpXcI93B9izYvHRPMqN3I3dKeVVoW4kDR+Hvj3z+6+s" +
            "LQ44stWoKsZ3dyGYmzPlEGCLEFOJhuSYZfciwtDTsDftFEwIZwUSKDQNVeZq9yXscjXzW2Y427x4tPVDanVBFvVHI7GrCr/h" +
            "3g7cDxGhPu0gbuqNX93/PrmhZRBL0Pr1";
        /// <summary>Sadece --updatetest: deneme anahtarı.</summary>
        internal static string TestModulus;

        public static UpdateInfo Read(byte[] json, string signature, string platform)
        {
            if (!Verify(json, signature)) throw new InvalidDataException("Güncelleme bilgisinin imzası tutmuyor");
            var root = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(json));
            if (Convert.ToInt32(root["format"]) != 1) throw new InvalidDataException("Güncelleme bilgisi bu sürümün tanımadığı biçimde");
            var p = (Dictionary<string, object>)((Dictionary<string, object>)root["platforms"])[platform];
            var info = new UpdateInfo
            {
                Tag = (string)root["tag"],
                Version = new Version((string)p["version"]),
                File = (string)p["file"],
                Size = Convert.ToInt64(p["size"]),
                Sha256 = ((string)p["sha256"]).ToLowerInvariant(),
                Notes = ((object[])p["notes"]).Select(n => n.ToString()).ToArray(),
                History = ((object[])p["history"]).Select(v => new Version((string)v)).ToArray()
            };
            if (!Regex.IsMatch(info.File, @"^[A-Za-z0-9._-]+$") || !Regex.IsMatch(info.Tag, @"^v[0-9.]+$") || info.Size <= 0 || info.Size > 200L << 20)
                throw new InvalidDataException("Güncelleme bilgisi geçersiz");
            return info;
        }

        private static bool Verify(byte[] data, string signature)
        {
            byte[] sig;
            try { sig = Convert.FromBase64String(signature.Trim()); }
            catch (FormatException) { return false; }
            using (var rsa = new RSACryptoServiceProvider(new CspParameters(24))) // 24: SHA-256 bilen sağlayıcı
            {
                rsa.PersistKeyInCsp = false;
                rsa.ImportParameters(new RSAParameters { Modulus = Convert.FromBase64String(TestModulus ?? PublicModulus), Exponent = new byte[] { 1, 0, 1 } });
                return rsa.VerifyData(data, "SHA256", sig);
            }
        }
    }

    internal enum UpdateStep { None, Available, Downloading, Installing, Failed }

    /// <summary>
    /// GitHub'daki yeni sürümü bulur, arka planda indirir ve kurar. İndirilen exe açılınca Takeover çalışan sürümü kapatıp
    /// yerine geçer; yönetici yetkisi bu süreçten geçtiği için Windows bir daha sormaz.
    /// </summary>
    internal sealed class Updater
    {
        internal static string BaseUrl = "https://github.com/Xyronb1/XR-Net/releases/";
        private const int DownloadTries = 3, StartWaitMs = 45000, RefreshMs = 10000;

        /// <summary>Program Files altında: buraya sadece yöneticiler yazabilir, indirilen dosya kurulmadan değiştirilemez.</summary>
        internal static string Folder { get { return Path.Combine(AppPaths.InstallDir, "guncelleme"); } }

        private int busy;

        /// <summary>Durum değişti (herhangi bir iş parçacığından gelir).</summary>
        public event Action Changed;
        public UpdateInfo Found { get; private set; }
        public UpdateStep Step { get; private set; }
        /// <summary>İndirilen oran, 0..1.</summary>
        public double Progress { get; private set; }
        public string Error { get; private set; }

        /// <summary>GitHub'a bakar. Cevap doğrulandıysa true (yeni sürüm varsa Found dolar); ulaşılamadıysa false.</summary>
        public bool Check(int timeoutMs)
        {
            return busy != 0 || Refresh(timeoutMs);
        }

        private bool Refresh(int timeoutMs)
        {
            try
            {
                var clock = Stopwatch.StartNew();
                byte[] json = Fetch(BaseUrl + "latest/download/update.json", timeoutMs, 1 << 20, null);
                byte[] sig = Fetch(BaseUrl + "latest/download/update.json.sig", Math.Max(1000, timeoutMs - (int)clock.ElapsedMilliseconds), 1 << 16, null);
                var info = UpdateManifest.Read(json, Encoding.ASCII.GetString(sig), "windows");
                bool newer = info.Version > new Version(AppPaths.Version);
                if (newer && (Found == null || Found.Version != info.Version)) Log.Info("Yeni sürüm var: {0}", info.Name);
                bool failed = newer && Step == UpdateStep.Failed && Found != null && Found.Version == info.Version;
                Found = newer ? info : null;
                if (busy == 0) Set(!newer ? UpdateStep.None : failed ? UpdateStep.Failed : UpdateStep.Available);
                return true;
            }
            catch (Exception ex)
            {
                Log.Info("Güncelleme kontrolü yapılamadı: {0}", ex.Message);
                return false;
            }
        }

        /// <summary>En son sürümü arka planda indirir, doğrular ve başlatır; o da bu süreci kapatıp yerine geçer.</summary>
        public void Install(bool hidden, bool connect)
        {
            if (Found == null || Interlocked.Exchange(ref busy, 1) != 0) return;
            Progress = 0; Error = null;
            Set(UpdateStep.Downloading);
            Task.Run(() =>
            {
                try
                {
                    Refresh(RefreshMs); // uyarı beklerken daha yenisi çıkmış olabilir; ulaşılamazsa bilinen sürüm indirilir
                    var info = Found;
                    if (info == null) // yayından kaldırılmış: pencere kilidi açar
                    {
                        Interlocked.Exchange(ref busy, 0);
                        Set(UpdateStep.None);
                        return;
                    }
                    string exe = Download(info);
                    Set(UpdateStep.Installing);
                    Launch(exe, info, hidden, connect);
                    throw new InvalidOperationException("Yeni sürüm açıldı ama yerine geçemedi");
                }
                catch (Exception ex)
                {
                    Log.Info("Güncellenemedi: {0}", ex.Message);
                    Error = ex is WebException || ex is IOException ? "İndirilemedi. İnternetini kontrol edip tekrar dene." : ex.Message;
                    Interlocked.Exchange(ref busy, 0);
                    Set(UpdateStep.Failed);
                }
            });
        }

        internal string Download(UpdateInfo info)
        {
            Directory.CreateDirectory(Folder);
            string target = Path.Combine(Folder, "XRNet-" + info.Name + ".exe"), part = target + ".part";
            if (File.Exists(target) && Matches(target, info)) return target;
            string url = BaseUrl + "download/" + info.Tag + "/" + info.File;
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using (var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
                        Fetch(url, 10 * 60 * 1000, info.Size, file);
                    break;
                }
                catch (Exception ex)
                {
                    if (!(ex is WebException || ex is IOException) || attempt == DownloadTries) throw;
                    Log.Info("İndirme yarıda kaldı ({0}), yeniden deneniyor", ex.Message);
                    Thread.Sleep(1500 * attempt);
                }
            }
            if (!Matches(part, info))
            {
                File.Delete(part);
                throw new InvalidDataException("İnen dosya yayınlananla aynı değil, kurulmadı. Biraz sonra tekrar dene.");
            }
            File.Delete(target);
            File.Move(part, target);
            Log.Info("Güncelleme indi ve doğrulandı: {0}", info.Name);
            return target;
        }

        /// <summary>Yeni sürümü başlatır. Başarılıysa geri dönmez: yeni sürüm bu süreci kapatır.</summary>
        private static void Launch(string exe, UpdateInfo info, bool hidden, bool connect)
        {
            string self = Assembly.GetExecutingAssembly().Location;
            if (!InFolder(self)) Settings.Store.Set("updOrigin", self);
            // Dosya son kontrolden çalıştırılana kadar açık tutulur: araya girip değiştirilemez
            using (var hold = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!Matches(hold, info)) throw new InvalidDataException("İnen dosya değişmiş, kurulmadı");
                var psi = new ProcessStartInfo(exe, "--updated" + (hidden ? " --tray" : "") + (connect ? " --connect" : "")) { UseShellExecute = false, WorkingDirectory = Folder };
                Log.Info("{0} başlatılıyor", info.Name);
                using (var p = Process.Start(psi))
                    if (p.WaitForExit(StartWaitMs)) throw new InvalidOperationException("Yeni sürüm açılamadı (kod " + p.ExitCode + ")");
            }
        }

        /// <summary>
        /// Güncellenen sürümün ilk açılışı: kullanıcının açtığı eski exe'nin yerine kendini koyar ki o simge bir daha eskisini
        /// açmasın; eski indirmeleri siler.
        /// </summary>
        public static void Finish()
        {
            Task.Run(() =>
            {
                string self = Assembly.GetExecutingAssembly().Location;
                string origin = Settings.Store.Get("updOrigin", null);
                try
                {
                    var mine = Assembly.GetExecutingAssembly().GetName().Version;
                    if (origin != null && InFolder(self) && File.Exists(origin) && Takeover.IsOlder(origin, mine))
                    {
                        for (int i = 0; ; i++)
                        {
                            try { File.Copy(self, origin, true); break; }
                            catch (IOException) { if (i == 10) throw; Thread.Sleep(500); } // eski süreç dosyayı henüz bırakmadı
                        }
                        Log.Info("Yeni sürüm yerine kondu: {0}", origin);
                    }
                }
                catch (Exception ex) { Log.Info("Eski dosya yenilenemedi ({0}): {1}", origin, ex.Message); }
                try
                {
                    if (!Directory.Exists(Folder)) return;
                    foreach (var f in Directory.GetFiles(Folder))
                        if (!string.Equals(Path.GetFullPath(f), Path.GetFullPath(self), StringComparison.OrdinalIgnoreCase)) File.Delete(f);
                }
                catch (Exception ex) { Log.Info("Eski indirme silinemedi: {0}", ex.Message); }
            });
        }

        private static bool InFolder(string path)
        {
            return Path.GetFullPath(path).StartsWith(Path.GetFullPath(Folder) + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static bool Matches(string path, UpdateInfo info)
        {
            using (var f = File.OpenRead(path)) return Matches(f, info);
        }

        private static bool Matches(Stream s, UpdateInfo info)
        {
            if (s.Length != info.Size) return false;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant() == info.Sha256;
        }

        private void Set(UpdateStep step)
        {
            Step = step;
            var h = Changed;
            if (h != null) h();
        }

        /// <summary>Adresi indirir: target verilirse oraya yazar (limit tam boyuttur), verilmezse içeriği döndürür (limit en fazlasıdır).</summary>
        private byte[] Fetch(string url, int timeoutMs, long limit, Stream target)
        {
            var clock = Stopwatch.StartNew();
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "XRNet";
            req.Timeout = Math.Min(timeoutMs, 20000);
            req.ReadWriteTimeout = Math.Min(timeoutMs, 20000);
            req.CachePolicy = new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            using (var res = req.GetResponse())
            using (var input = res.GetResponseStream())
            {
                var memory = target == null ? new MemoryStream() : null;
                var buffer = new byte[32768];
                long total = 0, shown = 0;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > limit) throw new InvalidDataException("Gelen dosya beklenenden büyük");
                    if (clock.ElapsedMilliseconds > timeoutMs) throw new WebException("Zaman aşımı");
                    (target ?? memory).Write(buffer, 0, n);
                    if (target != null && (clock.ElapsedMilliseconds - shown > 80 || total == limit))
                    {
                        shown = clock.ElapsedMilliseconds;
                        Progress = (double)total / limit;
                        Set(UpdateStep.Downloading);
                    }
                }
                if (target != null && total != limit) throw new WebException("Dosya eksik geldi");
                return memory == null ? null : memory.ToArray();
            }
        }
    }
}
