using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace XRNet
{
    /// <summary>GoodbyeDPI'ın sorguları yönlendirebileceği bir DNS sunucusu (sağlayıcının dinlemediği, 53 dışı port).</summary>
    internal sealed class DnsServer
    {
        public const int QuicPort = 443;
        public readonly string Name, V4;
        public readonly int Port;
        /// <summary>
        /// goodbyedpi parametreleri. 443. porttaki sunucuyla QUIC de kapatılır (-q): GoodbyeDPI o porttan gelen ve DNS cevabına
        /// benzeyen her paketi atar; QUIC paketleri şifreli, yani rastgele olduğundan 32'de biri benzer ve %3 kayıp olurdu.
        /// </summary>
        public readonly string Args;

        public DnsServer(string name, string v4, string v6, int port)
        {
            Name = name; V4 = v4; Port = port;
            Args = (port == QuicPort ? "-q " : "") + string.Format("--dns-addr {0} --dns-port {2} --dnsv6-addr {1} --dnsv6-port {2}", v4, v6, port);
        }
    }

    /// <summary>
    /// Hangi DNS'in tam cevap verdiğini ölçer. GoodbyeDPI bütün sorguları tek sunucuya çevirir; o sunucu tek bir adı
    /// eksik çözerse o ad hiç açılmaz. Roblox resimleri (tr.rbxcdn.com) tam bu yüzden yüklenmiyordu: Yandex bu ada
    /// IP'siz cevap veriyor. OpenDNS ayrıca sorana yakın sunucuyu döndürür; Quad9 ve Yandex ile Roblox resimleri, TikTok
    /// ve Steam 10 ms yerine 50-75 ms uzaktaki sunuculardan geliyordu (2026-12-23 ölçümü).
    /// </summary>
    internal static class DnsPicker
    {
        public static readonly DnsServer[] Servers =
        {
            new DnsServer("OpenDNS",   "208.67.222.222", "2620:119:35::35",     443),
            new DnsServer("OpenDNS 2", "208.67.220.220", "2620:119:53::53",     443),
            new DnsServer("Quad9",    "9.9.9.10",       "2620:fe::10",          9953),
            new DnsServer("Quad9 2",  "149.112.112.10", "2620:fe::fe:10",       9953),
            new DnsServer("Yandex",   "77.88.8.8",      "2a02:6b8::feed:0ff",   1253),
            new DnsServer("Yandex 2", "77.88.8.1",      "2a02:6b8:0:1::feed:0ff", 1253),
        };

        /// <summary>Roblox'un resim sunucusu; oyun simgeleri, avatarlar ve eşya görselleri buradan gelir.</summary>
        public const string RobloxImages = "tr.rbxcdn.com";
        private static readonly string[] Names = { "discord.com", "www.roblox.com", RobloxImages };
        private const int WaitMs = 900;
        /// <summary>53. porta giden sorguyu GoodbyeDPI o an kullandığı sunucuya çevirir; adresin kendisi önemsiz.</summary>
        private static readonly DnsServer Redirected = new DnsServer("yönlendirilen", "1.1.1.1", "::1", 53);

        /// <summary>Parametrelerde geçen bilinen sunucu; yoksa null (özel DNS ya da yönlendirme yok).</summary>
        public static DnsServer Find(string args) { return Servers.FirstOrDefault(s => args.Contains(s.Args)); }

        /// <summary>Parametrelerdeki bilinen sunucuyu verilenle değiştirir; bilinen sunucu yoksa dokunmaz.</summary>
        public static string Swap(string args, DnsServer to)
        {
            var from = Find(args);
            return from == null || to == null ? args : args.Replace(from.Args, to.Args);
        }

        /// <summary>
        /// Sunucuları aynı anda sınar, bütün adlara IP verenlerden listede en öndekini döndürür. Hiçbiri cevap vermediyse null.
        /// </summary>
        public static DnsServer Pick(DnsServer[] candidates)
        {
            if (EngineSim.On) return EngineSim.PickDns(candidates);
            var got = Ask(candidates);
            int best = got.Count == 0 ? 0 : got.Values.Max();
            return best == 0 ? null : candidates.First(c => got.ContainsKey(c) && got[c] == best);
        }

        /// <summary>Sunucu bütün adlara IP veriyor mu.</summary>
        public static bool IsComplete(DnsServer s)
        {
            if (EngineSim.On) return true;
            int n;
            return Ask(new[] { s }).TryGetValue(s, out n) && n == Names.Length;
        }

        /// <summary>
        /// GoodbyeDPI çalışırken kullandığı DNS sağlam mı. O sunucuya doğrudan sorulamaz: GoodbyeDPI kendi yönlendirmediği
        /// sorgunun cevabını aynı porttan gelince atar, sağlam sunucu susuyor görünür.
        /// </summary>
        public static bool ActiveIsComplete() { return IsComplete(Redirected); }

        /// <summary>
        /// Her sorgu kendi soketinden gider: GoodbyeDPI yönlendirdiği sorgunun kaynak portunu ilk cevapta unutur, aynı porttan
        /// giden diğer sorguların cevabını atar. Tek soketle sağlam DNS hep eksik görünüyor, bekçi boşuna sunucu değiştiriyordu.
        /// </summary>
        private static Dictionary<DnsServer, int> Ask(DnsServer[] servers)
        {
            var score = new Dictionary<DnsServer, int>();
            var waiting = new Dictionary<Socket, KeyValuePair<DnsServer, int>>(); // soket -> sunucu, sorgu kimliği
            var clock = Stopwatch.StartNew();
            try
            {
                int id = new Random().Next(1, 60000);
                foreach (var s in servers)
                    foreach (var name in Names)
                    {
                        var sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                        waiting[sock] = new KeyValuePair<DnsServer, int>(s, ++id);
                        try { sock.SendTo(BuildQuery(name, id), new IPEndPoint(IPAddress.Parse(s.V4), s.Port)); }
                        catch (SocketException) { Drop(waiting, sock); }
                    }
                var buf = new byte[4096];
                while (waiting.Count > 0)
                {
                    int left = WaitMs - (int)clock.ElapsedMilliseconds;
                    if (left <= 0) break;
                    var ready = new List<Socket>(waiting.Keys);
                    Socket.Select(ready, null, null, left * 1000);
                    foreach (var sock in ready)
                    {
                        var asked = waiting[sock];
                        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                        int n;
                        try { n = sock.ReceiveFrom(buf, ref from); }
                        catch (SocketException) { Drop(waiting, sock); continue; } // "port kapalı" cevabı: bu sorgu düştü
                        if (n < 12 || ((buf[0] << 8) | buf[1]) != asked.Value || !((IPEndPoint)from).Address.Equals(IPAddress.Parse(asked.Key.V4))) continue;
                        Drop(waiting, sock);
                        int have;
                        score.TryGetValue(asked.Key, out have);
                        score[asked.Key] = have + (HasAddress(buf, n) ? 1 : 0);
                        if (asked.Key == servers[0] && score[servers[0]] == Names.Length) return score; // ilk tercih tam: diğerlerini bekleme
                    }
                }
            }
            catch (SocketException) { }
            finally { foreach (var sock in waiting.Keys) sock.Dispose(); }
            return score;
        }

        private static void Drop(Dictionary<Socket, KeyValuePair<DnsServer, int>> waiting, Socket sock)
        {
            waiting.Remove(sock);
            sock.Dispose();
        }

        internal static byte[] BuildQuery(string name, int id)
        {
            var q = new List<byte> { (byte)(id >> 8), (byte)id, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in name.Split('.'))
            {
                q.Add((byte)label.Length);
                q.AddRange(Encoding.ASCII.GetBytes(label));
            }
            q.AddRange(new byte[] { 0, 0, 1, 0, 1 });
            return q.ToArray();
        }

        /// <summary>Cevapta en az bir gerçek IPv4 adresi var mı (yalnız takma ad dönen eksik cevaplar elenir).</summary>
        internal static bool HasAddress(byte[] d, int len)
        {
            if (len < 12 || (d[3] & 15) != 0) return false;
            int p = 12;
            for (int i = (d[4] << 8) | d[5]; i > 0; i--) p = SkipName(d, p, len) + 4;
            for (int i = (d[6] << 8) | d[7]; i > 0; i--)
            {
                p = SkipName(d, p, len);
                if (p + 10 > len) return false;
                int type = (d[p] << 8) | d[p + 1], size = (d[p + 8] << 8) | d[p + 9];
                p += 10;
                if (type == 1 && size == 4 && p + 4 <= len && d[p] != 0 && d[p] != 127) return true;
                p += size;
            }
            return false;
        }

        private static int SkipName(byte[] d, int p, int len)
        {
            while (p < len)
            {
                if (d[p] == 0) return p + 1;
                if ((d[p] & 0xC0) == 0xC0) return p + 2;
                p += 1 + d[p];
            }
            return len;
        }
    }
}
