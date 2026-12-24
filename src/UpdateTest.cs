using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace XRNet
{
    /// <summary>
    /// Güncelleyici testi (--updatetest dosya): yerel bir sunucudan deneme anahtarıyla imzalı yayın sunar. Bozuk imza, yanlış özet,
    /// yarım indirme, sunucu yok ve erteleme kuralı sınanır. Yönetici ve internet gerekmez.
    /// </summary>
    internal static class UpdateTest
    {
        private static readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>();
        private static int cutAfter = -1, cuts;

        public static int Run(string outFile)
        {
            var report = new StringBuilder();
            int fails = 0;
            Action<bool, string> check = (ok, name) => { report.AppendLine((ok ? "PASS " : "FAIL ") + name); if (!ok) fails++; };
            AppPaths.LogOverride = outFile + ".log";
            string folder = AppPaths.InstallOverride = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outFile)), "updatetest-" + Guid.NewGuid().ToString("N"));
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            new Thread(() => Serve(listener)) { IsBackground = true }.Start();
            Updater.BaseUrl = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
            try
            {
                using (var key = new RSACryptoServiceProvider(2048, new CspParameters(24)))
                {
                    key.PersistKeyInCsp = false;
                    UpdateManifest.TestModulus = Convert.ToBase64String(key.ExportParameters(false).Modulus);
                    var body = new byte[300000];
                    new Random(7).NextBytes(body);

                    var up = new Updater();
                    check(!up.Check(3000) && up.Found == null, "Yayın yokken (404) sorun çıkarmıyor");
                    Publish(key, "99.0.0", body, body);
                    check(up.Check(3000) && up.Found != null && up.Found.Name == "99.0.0" && up.Step == UpdateStep.Available, "Yeni sürüm bulundu");
                    string got = up.Download(up.Found);
                    check(File.ReadAllBytes(got).SequenceEqual(body) && up.Progress == 1, "İndi ve özeti tuttu");
                    File.WriteAllBytes(got, new byte[body.Length]);
                    check(File.ReadAllBytes(up.Download(up.Found)).SequenceEqual(body), "Klasördeki bozuk dosya yeniden indirildi");

                    File.Delete(got); cutAfter = 100000; cuts = 1;
                    check(File.ReadAllBytes(up.Download(up.Found)).SequenceEqual(body), "Yarıda kesilen indirme yeniden denendi");
                    File.Delete(got); cuts = 100;
                    check(Throws<Exception>(() => up.Download(up.Found)) && !File.Exists(got), "Hep yarım gelen dosya kabul edilmedi");
                    cuts = 0;

                    Publish(key, "99.0.0", body, new byte[body.Length]);
                    check(Throws<InvalidDataException>(() => up.Download(up.Found)) && !File.Exists(got), "Özeti tutmayan dosya reddedildi");
                    Publish(key, "99.0.0", body, new byte[body.Length + 5]);
                    check(Throws<InvalidDataException>(() => up.Download(up.Found)) && !File.Exists(got), "Fazla gelen dosya reddedildi");
                    Publish(key, AppPaths.Version, body, body);
                    up.Install(false, false);
                    check(SpinWait.SpinUntil(() => up.Found == null && up.Step == UpdateStep.None, 5000), "Güncelle'ye basınca sürüm yayından kalkmış: ekran takılı kalmıyor");

                    var fresh = new Updater();
                    Publish(key, AppPaths.Version, body, body);
                    check(fresh.Check(3000) && fresh.Found == null, "Aynı sürüm için uyarmıyor");
                    Publish(key, "0.9.0", body, body);
                    check(fresh.Check(3000) && fresh.Found == null, "Eski sürüme döndürmüyor");
                    Publish(key, "99.0.0", body, body);
                    Files["/latest/download/update.json"][20] ^= 1;
                    check(!fresh.Check(3000) && fresh.Found == null, "Değiştirilmiş bilgi reddedildi");
                    Publish(key, "99.0.0", body, body);
                    Files["/latest/download/update.json.sig"] = Encoding.ASCII.GetBytes("bozuk!");
                    check(!fresh.Check(3000) && fresh.Found == null, "Bozuk imza reddedildi");
                    using (var other = new RSACryptoServiceProvider(2048, new CspParameters(24)))
                    {
                        other.PersistKeyInCsp = false;
                        Publish(other, "99.0.0", body, body);
                        check(!fresh.Check(3000) && fresh.Found == null, "Başka anahtarın imzası reddedildi");
                    }
                    UpdateManifest.TestModulus = null;
                    Publish(key, "99.0.0", body, body);
                    check(!fresh.Check(3000) && fresh.Found == null, "Gerçek anahtar deneme imzasını kabul etmiyor");
                    listener.Stop();
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    check(!fresh.Check(8000) && clock.ElapsedMilliseconds < 9000, "Sunucuya ulaşılamayınca beklemede kalmıyor");
                }

                var info = new UpdateInfo { Version = new Version(1, 8, 0), History = new[] { "1.4.0", "1.5.0", "1.6.0", "1.7.0", "1.8.0", "1.8.0", "1.9.0" }.Select(v => new Version(v)).ToArray() };
                check(info.Behind(new Version(1, 4, 0)) == 4 && info.Behind(new Version(1, 5, 0)) == 3 && info.Behind(new Version(1, 7, 0)) == 1, "Atlanan güncellemeler doğru sayıldı");
                for (int n = 1; n <= 4; n++)
                {
                    var next = new UpdateInfo { Version = new Version(90 + n, 0, 0), History = Enumerable.Range(91, n).Select(v => new Version(v, 0, 0)).ToArray() };
                    check(next.Forced == (n == 4) && next.Left == Math.Max(0, 3 - n), n + ". güncelleme " + (n == 4 ? "zorunlu" : "ertelenebilir"));
                }
                check(!new UpdateInfo { Version = new Version(91, 0, 0), History = new Version[0] }.Forced, "Geçmiş boşsa zorunlu sayılmıyor");
            }
            catch (Exception ex) { check(false, "Beklenmeyen hata: " + ex); }
            finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
            report.AppendLine(fails == 0 ? "SONUÇ: TÜMÜ GEÇTİ" : "SONUÇ: " + fails + " HATA");
            File.WriteAllText(outFile, report.ToString(), Encoding.UTF8);
            return fails == 0 ? 0 : 1;
        }

        private static bool Throws<T>(Action a) where T : Exception
        {
            try { a(); return false; }
            catch (T) { return true; }
        }

        private static void Publish(RSACryptoServiceProvider key, string version, byte[] promised, byte[] served)
        {
            string hash;
            using (var sha = SHA256.Create()) hash = BitConverter.ToString(sha.ComputeHash(promised)).Replace("-", "").ToLowerInvariant();
            var json = Encoding.UTF8.GetBytes("{\"format\":1,\"tag\":\"v" + version + "\",\"platforms\":{\"windows\":{\"version\":\"" + version +
                "\",\"file\":\"XRNet.exe\",\"size\":" + promised.Length + ",\"sha256\":\"" + hash + "\",\"notes\":[\"deneme\"],\"history\":[\"" + version + "\"]}}}");
            Files["/latest/download/update.json"] = json;
            Files["/latest/download/update.json.sig"] = Encoding.ASCII.GetBytes(Convert.ToBase64String(key.SignData(json, "SHA256")));
            Files["/download/v" + version + "/XRNet.exe"] = served;
        }

        private static void Serve(TcpListener listener)
        {
            while (true)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); }
                catch (SocketException) { return; }
                catch (InvalidOperationException) { return; }
                using (c)
                {
                    try
                    {
                        var s = c.GetStream();
                        var reader = new StreamReader(s, Encoding.ASCII);
                        string path = reader.ReadLine().Split(' ')[1];
                        while (!string.IsNullOrEmpty(reader.ReadLine())) { }
                        byte[] body;
                        bool found = Files.TryGetValue(path, out body);
                        if (!found) body = new byte[0];
                        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (found ? "200 OK" : "404 Not Found") + "\r\nConnection: close\r\nContent-Length: " + body.Length + "\r\n\r\n");
                        s.Write(head, 0, head.Length);
                        bool cut = cuts > 0 && body.Length > cutAfter && cutAfter > 0;
                        if (cut) cuts--;
                        s.Write(body, 0, cut ? cutAfter : body.Length);
                    }
                    catch (IOException) { }
                }
            }
        }
    }
}
