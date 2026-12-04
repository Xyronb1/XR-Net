using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Threading;
using System.Threading.Tasks;

namespace XRNet
{
    internal enum SpeedPhase { Idle, Ping, Download, Upload, Done, Failed }

    /// <summary>Basit hız ölçer: ping/jitter (1.1.1.1), indirme ve yükleme (speed.cloudflare.com).</summary>
    internal sealed class SpeedTest
    {
        private const string DownUrl = "https://speed.cloudflare.com/__down?bytes=50000000";
        private const string UpUrl = "https://speed.cloudflare.com/__up";

        public SpeedPhase Phase { get; private set; }
        public double PingMs { get; private set; }
        public double JitterMs { get; private set; }
        public double DownMbps { get; private set; }
        public double UpMbps { get; private set; }
        /// <summary>Gösterge için anlık değer (Mbps).</summary>
        public double LiveMbps { get; private set; }
        public string Error { get; private set; }

        public event Action Changed;

        private void Raise() { var h = Changed; if (h != null) h(); }

        public bool Running { get { return Phase == SpeedPhase.Ping || Phase == SpeedPhase.Download || Phase == SpeedPhase.Upload; } }

        public void Start()
        {
            if (Running) return;
            PingMs = JitterMs = DownMbps = UpMbps = LiveMbps = 0;
            Error = null;
            Task.Run(() =>
            {
                try
                {
                    Phase = SpeedPhase.Ping; Raise();
                    MeasurePing();
                    Phase = SpeedPhase.Download; Raise();
                    DownMbps = Transfer(false, 4, 8000);
                    LiveMbps = 0;
                    Phase = SpeedPhase.Upload; Raise();
                    try { UpMbps = Transfer(true, 3, 7000); }
                    catch (Exception ex) { Log.Info("Yükleme testi başarısız: {0}", ex.Message); UpMbps = 0; }
                    LiveMbps = 0;
                    Phase = SpeedPhase.Done;
                    Log.Info("Hız testi: ping {0:0} ms, jitter {1:0} ms, indirme {2:0.0} Mbps, yükleme {3:0.0} Mbps", PingMs, JitterMs, DownMbps, UpMbps);
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                    Phase = SpeedPhase.Failed;
                    Log.Info("Hız testi başarısız: {0}", ex.Message);
                }
                Raise();
            });
        }

        private void MeasurePing()
        {
            var samples = new List<double>();
            using (var ping = new Ping())
            {
                for (int i = 0; i < 8; i++)
                {
                    try
                    {
                        var r = ping.Send("1.1.1.1", 1500);
                        if (r != null && r.Status == IPStatus.Success) samples.Add(r.RoundtripTime);
                    }
                    catch { }
                    Thread.Sleep(80);
                }
            }
            if (samples.Count == 0) throw new InvalidOperationException("Ping cevabı alınamadı (internet yok veya ICMP engelli)");
            PingMs = samples.Min();
            JitterMs = samples.Count > 1 ? samples.Zip(samples.Skip(1), (a, b) => Math.Abs(a - b)).Average() : 0;
            Raise();
        }

        /// <summary>Paralel akışlarla belirli süre veri aktarır, ilk 1 saniyeyi (TCP ısınması) sayıdan düşer.</summary>
        private double Transfer(bool upload, int streams, int durationMs)
        {
            long total = 0;
            long warmBytes = -1;
            var sw = Stopwatch.StartNew();
            var stopAt = TimeSpan.FromMilliseconds(durationMs);
            Exception lastError = null;
            int finishedOk = 0;

            var workers = Enumerable.Range(0, streams).Select(_ => Task.Run(() =>
            {
                var buf = new byte[64 * 1024];
                new Random().NextBytes(buf);
                while (sw.Elapsed < stopAt)
                {
                    try
                    {
                        var req = (HttpWebRequest)WebRequest.Create(upload ? UpUrl : DownUrl);
                        req.Proxy = null;
                        req.Timeout = 10000;
                        req.ReadWriteTimeout = 10000;
                        req.KeepAlive = true;
                        req.UserAgent = "XRNet-SpeedTest";
                        if (upload)
                        {
                            const int size = 8 * 1024 * 1024;
                            req.Method = "POST";
                            req.ContentType = "application/octet-stream";
                            req.ContentLength = size;
                            req.AllowWriteStreamBuffering = false;
                            using (var s = req.GetRequestStream())
                            {
                                int sent = 0;
                                while (sent < size && sw.Elapsed < stopAt)
                                {
                                    int n = Math.Min(buf.Length, size - sent);
                                    s.Write(buf, 0, n);
                                    sent += n;
                                    Interlocked.Add(ref total, n);
                                }
                                if (sent < size) { req.Abort(); break; }
                            }
                            using (req.GetResponse()) { }
                        }
                        else
                        {
                            using (var resp = req.GetResponse())
                            using (Stream s = resp.GetResponseStream())
                            {
                                int n;
                                while (sw.Elapsed < stopAt && (n = s.Read(buf, 0, buf.Length)) > 0)
                                    Interlocked.Add(ref total, n);
                                if (sw.Elapsed >= stopAt) req.Abort();
                            }
                        }
                        Interlocked.Increment(ref finishedOk);
                    }
                    catch (Exception ex)
                    {
                        if (sw.Elapsed < stopAt) { lastError = ex; Thread.Sleep(200); }
                    }
                }
            })).ToArray();

            double warmSeconds = 1.0;
            while (!Task.WaitAll(workers, 150))
            {
                double secs = sw.Elapsed.TotalSeconds;
                long now = Interlocked.Read(ref total);
                if (warmBytes < 0 && secs >= warmSeconds) warmBytes = now;
                if (secs > 0.3)
                {
                    LiveMbps = warmBytes >= 0 && secs > warmSeconds + 0.2
                        ? (now - warmBytes) * 8 / (secs - warmSeconds) / 1e6
                        : now * 8 / secs / 1e6;
                    Raise();
                }
            }
            double elapsed = sw.Elapsed.TotalSeconds;
            long bytes = Interlocked.Read(ref total);
            if (bytes == 0) throw lastError ?? new InvalidOperationException("Veri aktarılamadı");
            if (warmBytes >= 0 && elapsed > warmSeconds + 0.5) return (bytes - warmBytes) * 8 / (elapsed - warmSeconds) / 1e6;
            return bytes * 8 / elapsed / 1e6;
        }
    }
}
