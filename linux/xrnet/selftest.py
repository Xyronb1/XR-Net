"""Kendi kendini test: paket bolme, DNS, kurallar, ayarlar, API. --live ile gercek siteler de denenir."""
import errno
import json
import os
import re
import socket
import ssl
import struct
import sys
import tempfile
import threading
import time

from . import common, desync, dns, firewall, probe

_fails = []
_passes = [0]


def check(cond, name):
    if cond:
        _passes[0] += 1
        print("PASS " + name)
    else:
        _fails.append(name)
        print("FAIL " + name)


def client_hello(host):
    ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    inc, out = ssl.MemoryBIO(), ssl.MemoryBIO()
    obj = ctx.wrap_bio(inc, out, server_hostname=host)
    try:
        obj.do_handshake()
    except ssl.SSLWantReadError:
        pass
    return out.read()


def records(data):
    """TLS kayitlarinin yuklerini sirayla dondurur."""
    out, p = [], 0
    while p + 5 <= len(data):
        n = struct.unpack_from("!H", data, p + 3)[0]
        out.append(data[p + 5:p + 5 + n])
        p += 5 + n
    return out, p == len(data)


def through_pair(fn):
    """fn(gonderen_soket) ile gonderilen veriyi gercek bir TCP baglantisinin karsi ucundan toplar."""
    ls = socket.socket()
    ls.bind(("127.0.0.1", 0))
    ls.listen(1)
    a = socket.create_connection(ls.getsockname())
    b, _ = ls.accept()
    ls.close()
    got = []

    def reader():
        b.settimeout(3)
        try:
            while True:
                d = b.recv(65536)
                if not d:
                    break
                got.append(d)
        except OSError:
            pass

    t = threading.Thread(target=reader)
    t.start()
    try:
        fn(a)
    finally:
        a.close()
    t.join(5)
    b.close()
    return b"".join(got)


def offline():
    hello = client_hello("discord.com")
    host, off = desync.parse_sni(hello)
    check(host == "discord.com" and hello[off:off + 11] == b"discord.com", "SNI bulundu (%s @%d)" % (host, off))
    check(desync.parse_sni(b"GET / HTTP/1.1\r\n")[0] is None, "TLS olmayan veride SNI yok")
    check(desync.parse_sni(hello[:off - 3])[0] is None, "Yarim ClientHello cokertmiyor")
    check(desync.tls_record_complete(hello) and not desync.tls_record_complete(hello[:-1]), "Kayit tamamlik kontrolu")

    new, cut = desync.split_record(hello, off + 5)
    recs, exact = records(new)
    check(len(recs) == 2 and exact and recs[0] + recs[1] == hello[5:] and cut == off + 5,
          "TLS kaydi SNI ortasindan ikiye bolundu")

    for name, m in [("dokunmadan", {}), ("parcala sni", {"split": "sni"}), ("parcala 1", {"split": "1"}),
                    ("ters sira", {"disorder": True, "split": "1"}), ("ters sira SNI", {"disorder": True, "split": "midsni"})]:
        got = through_pair(lambda s, m=m: desync.send_tls(s, hello, m))
        check(got == hello, "Gonderim bozulmadan ulasti: " + name)
    for _pid, pname, m, _, _ in desync.PROFILES:
        if m.get("fake"):
            continue
        got = through_pair(lambda s, m=m: desync.send_tls(s, hello, m))
        recs, exact = records(got)
        check(exact and b"".join(recs) == hello[5:], "Profil veri butunlugu: " + pname)

    class Wire(object):
        def __init__(self):
            self.sent = []

        def setsockopt(self, *args):
            pass

        def sendall(self, data):
            self.sent.append(bytes(data))
    wire = Wire()
    desync.send_tls(wire, hello, desync.find_profile("tr-rec")[2])
    check(len(wire.sent) == 1 and len(records(wire.sent[0])[0]) == 2, "tr-rec: kayit bolundu, tek parcada gitti")

    req = b"GET /x HTTP/1.1\r\nHost: discord.com\r\nAccept: */*\r\n\r\n"
    got = through_pair(lambda s: desync.send_http(s, req, {"host_case": True, "host_mix": True, "http_split": True}))
    check(b"hoSt:" in got and got.lower() == req.lower() and b"discord.com" not in got,
          "HTTP Host hilesi (%r)" % got[16:40])
    got = through_pair(lambda s: desync.send_http(s, req, {"host_case": False, "host_nospace": True, "http_split": False}))
    check(b"\r\nHost:discord.com\r\n" in got, "HTTP bosluksuz Host")

    for n in (1, 50, 517, 3000):
        check(len(desync.fake_payload(n)) == n, "Sahte paket boyu %d" % n)
    check(desync.describe({}) == "paketlere dokunma" or "HTTP" in desync.describe({}), "Yontem ozeti")
    check(len({p[0] for p in desync.PROFILES}) == len(desync.PROFILES), "Profil kimlikleri benzersiz")

    txid, q = dns.build_query("cdn.discordapp.com", 1)
    check(dns.question_name(q) == ("cdn.discordapp.com", 1), "DNS sorgusu kuruldu/okundu")
    resp = (q[:2] + b"\x81\x80" + b"\x00\x01\x00\x02\x00\x00\x00\x00" + q[12:] +
            b"\xc0\x0c\x00\x01\x00\x01\x00\x00\x01\x2c\x00\x04" + bytes([162, 159, 128, 233]) +
            b"\xc0\x0c\x00\x1c\x00\x01\x00\x00\x01\x2c\x00\x10" + bytes(15) + b"\x01")
    check(dns.answer_ips(resp) == [("162.159.128.233", 300), ("::1", 300)], "DNS cevabindan IP'ler")
    check(dns.answer_ips(resp[:30]) == [], "Bozuk DNS cevabi cokertmiyor")
    check(dns.parse_upstream("77.88.8.8:1253") == [("77.88.8.8", 1253)], "DNS adresi 1.2.3.4:port")
    check(dns.parse_upstream("1.2.3") == [] and dns.parse_upstream("1.1.1.1:99999") == [], "Gecersiz DNS reddedildi")

    check(common.parse_hosts("https://Discord.com/app, roblox.com roblox.com ;x") == ["discord.com", "roblox.com"],
          "Site listesi temizlendi")
    check(common.host_in_list("cdn.discordapp.com", ["discordapp.com"]) and
          not common.host_in_list("notdiscord.com", ["discord.com"]), "Alt alan eslesmesi")

    nft = firewall.Nft()
    t = nft._table("ip", True, True, True)
    check("redirect to :%d" % common.DNS_PORT in t and "@targets redirect to :%d" % common.PROXY_PORT in t
          and "meta mark 0x%08x return" % common.MARK in t and "udp dport 443 ip daddr @targets reject" in t,
          "nftables kurallari (liste modu)")
    t = nft._table("ip6", False, False, True)
    check("redirect to :%d" % common.DNS_PORT not in t and "tcp dport { 80, 443, 2053, 2083, 2087, 2096, 8443 } redirect" in t and "fc00::/7" in t,
          "nftables kurallari (tum siteler, IPv6)")
    t = nft._table("ip6", True, True, True, nat=False)
    check("nat_out" not in t and "@targets reject" in t and "udp dport 53 reject" in t, "IPv6 NAT yoksa engelleme kurali")
    check(firewall.public_ip("162.159.128.233") == "162.159.128.233" and firewall.public_ip("2606:4700::1") == "2606:4700::1"
          and all(firewall.public_ip(x) is None for x in ("127.0.0.1", "192.168.1.1", "10.0.0.5", "::1", "fe80::1",
                                                          "0.0.0.0", "1.2.3.4 }; flush ruleset", "x")),
          "Hedef IP dogrulama (ozel/yerel/enjeksiyon reddi)")

    dns_test()
    proxy_test()
    line_test()
    watch_test()
    tweak_test()
    sysdns_test()
    api_test()
    update_test()


def _udp_dns(reply):
    """Yerel DNS sunucusu: reply(sorgu) cevabi dondurur, None ise susar. (soket, sayac) verir."""
    s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    s.bind(("127.0.0.1", 0))
    count = [0]

    def loop():
        while True:
            try:
                q, addr = s.recvfrom(4096)
                count[0] += 1
                r = reply(q)
                if r:
                    s.sendto(r, addr)
            except OSError:
                return
    t = threading.Thread(target=loop)
    t.daemon = True
    t.start()
    return s, count


def _dns_answer(q, ip, ttl=300):
    return (q[:2] + b"\x81\x80\x00\x01\x00\x01\x00\x00\x00\x00" + q[12:] + b"\xc0\x0c\x00\x01\x00\x01" +
            struct.pack("!IH", ttl, 4) + socket.inet_aton(ip))


def dns_test():
    silent, _ = _udp_dns(lambda q: None)
    good, asked = _udp_dns(lambda q: _dns_answer(q, "1.2.3.4"))
    refuse, _ = _udp_dns(lambda q: q[:2] + b"\x81\x85" + q[4:])
    up = [s.getsockname() for s in (silent, good, refuse)]
    try:
        _, q = dns.build_query("ornek.test")
        t0 = time.monotonic()
        r = dns.exchange(q, [up[0], up[1]], 2.0)
        took = time.monotonic() - t0
        check(r is not None and took < 1.0, "Susan DNS digerini bekletmedi (%.2f sn)" % took)
        check(dns.exchange(q, [up[2], up[1]], 2.0) == _dns_answer(q, "1.2.3.4"), "REFUSED diyen DNS atlandi")

        alias, _ = _udp_dns(lambda q: q[:2] + b"\x81\x80\x00\x01\x00\x01\x00\x00\x00\x00" + q[12:] +
                            b"\xc0\x0c\x00\x05\x00\x01\x00\x00\x00\x14\x00\x02\xc0\x12")
        old, dns.SECOND_OPINION = dns.SECOND_OPINION, [up[1]]
        f = dns.Forwarder(0)
        f.upstreams = [alias.getsockname()]
        check(dns.answer_ips(f.answer(q) or b"") == [("1.2.3.4", 300)], "IP'siz (eksik) cevap baska DNS'ten tamamlandi")
        dns.SECOND_OPINION = [up[0]]
        f.clear_cache()
        check(dns.dangling(f.answer(q)), "Tamamlayan yoksa eldeki cevap verildi")
        dns.SECOND_OPINION = old
        alias.close()

        f = dns.Forwarder(0)
        f.upstreams, f.fallback, f.watch = [up[0]], lambda: [up[1]], ["engelli.test"]
        check(dns.answer_ips(f.answer(q) or b"") == [("1.2.3.4", 300)], "Asil DNS susunca yedekten cevap geldi")
        n = asked[0]
        _, q2 = dns.build_query("ornek.test")
        r = f.answer(q2)
        check(asked[0] == n and r[:2] == q2[:2], "Ayni soru onbellekten cevaplandi")
        _, qb = dns.build_query("cdn.engelli.test")
        spare = asked[0]
        check(f.answer(qb) is None and asked[0] == spare, "Listedeki site yedek DNS'e sorulmadi")
        with f.cache_lock:
            for k, (a, _fresh, stale) in list(f.cache.items()):
                f.cache[k] = (a, 0, stale)
        f.fallback = lambda: []
        check(dns.answer_ips(f.answer(q) or b"") == [("1.2.3.4", 5)], "Kaynaklar susunca eski cevap verildi")
        with f.cache_lock:
            for k, (a, _fresh, stale) in list(f.cache.items()):
                f.cache[k] = (a, time.monotonic() - 1, stale)
        f.upstreams, n, t0 = [up[1]], asked[0], time.monotonic()
        check(dns.answer_ips(f.answer(q) or b"") == [("1.2.3.4", 5)] and time.monotonic() - t0 < 0.05,
              "Omru yeni biten cevap bekletmeden verildi")
        time.sleep(0.4)
        check(asked[0] == n + 1 and dns.answer_ips(f.answer(q) or b"")[0][1] > 200, "Tazesi arkadan alindi")
        f.clear_cache()
        n, got = asked[0], []
        ts = [threading.Thread(target=lambda: got.append(f.answer(q))) for _ in range(8)]
        for t in ts:
            t.start()
        for t in ts:
            t.join()
        check(len([g for g in got if g]) == 8 and asked[0] - n <= 2, "Ayni anda gelen ayni soru tekrar sorulmadi (%d)" % (asked[0] - n))
    finally:
        for s in (silent, good, refuse):
            s.close()


def proxy_test():
    """DPI taklidi: tek kayitta gelen ClientHello kesilir/yutulur, bolunmus olan cevaplanir."""
    from . import proxy
    hello = client_hello("discord.com")
    mode = ["cut"]
    seen = []
    ls = socket.socket()
    ls.bind(("127.0.0.1", 0))
    ls.listen(16)

    def serve(c):
        try:
            data = b""
            c.settimeout(0.3)
            try:
                while len(data) < len(hello):
                    more = c.recv(16384)
                    if not more:
                        break
                    data += more
            except socket.timeout:
                pass
            seen.append(data)
            if mode[0] == "slow":
                time.sleep(1.2)
                c.sendall(b"\x16\x03\x03\x00\x01\x02")
            elif len(records(data)[0]) > 1:
                c.sendall(b"\x16\x03\x03\x00\x01\x02")
            elif mode[0] == "silent":
                time.sleep(3)
        except OSError:
            pass
        finally:
            c.close()

    def loop():
        while True:
            try:
                c, _ = ls.accept()
            except OSError:
                return
            t = threading.Thread(target=serve, args=(c,))
            t.daemon = True
            t.start()
    t = threading.Thread(target=loop)
    t.daemon = True
    t.start()

    old = proxy.HEDGE, proxy.RACE_LIMIT
    proxy.HEDGE, proxy.RACE_LIMIT = 0.5, 4.0
    dst = ls.getsockname()

    def attempt(px):
        up, reply = px._first_exchange(proxy.dial(dst, socket.AF_INET), hello, dst, socket.AF_INET, "discord.com")
        if up:
            up.close()
        return reply
    try:
        for m in ("cut", "silent"):
            mode[0] = m
            px = proxy.Proxy(0)
            px.configure({}, True, ["discord.com"])     # hicbir sey yapmayan yontemle basla
            check((attempt(px) or b"")[:1] == b"\x16", "DPI %s: siradaki yontemle acildi" % m)
            n = len(seen)
            check(attempt(px) is not None and len(seen) == n + 1, "DPI %s: tutan yontem hatirlandi" % m)
        mode[0] = "slow"
        px.configure({}, True, ["discord.com"])
        t0 = time.monotonic()
        check(attempt(px) is not None and time.monotonic() - t0 < 1.6, "Geciken cevap calisan baglantiyi dusurmedi")
        mode[0] = "cut"
        px.configure({}, True, ["discord.com"], retry=False)
        n = len(seen)
        check(attempt(px) is None and len(seen) == n + 1, "Elle secilen yontemde baska yontem denenmedi")
        v6_fallback_test(dst, hello)
    finally:
        proxy.HEDGE, proxy.RACE_LIMIT = old
        ls.close()


def v6_fallback_test(dst, hello):
    """IPv6'si disari cikmayan agda ayni sitenin IPv4'une gecilir; uygulama baglantinin koptugunu gormez."""
    from . import proxy
    old = proxy.original_dst, proxy.firewall.public_ip, proxy.dial
    tried = []

    def dial(to, family, timeout=proxy.CONNECT_TIMEOUT):
        tried.append(family)
        if family == socket.AF_INET6:
            raise OSError(errno.ENETUNREACH, "yol yok")
        return old[2](to, family, timeout)

    class Conn6(object):
        """Uygulamanin IPv6 baglantisi gibi gorunen yerel soket."""
        family = socket.AF_INET6

        def __init__(self, s):
            self.s = s

        def __getattr__(self, name):
            return getattr(self.s, name)
    proxy.original_dst = lambda c: ("2a02:26f0:cb00::1", dst[1])
    proxy.firewall.public_ip = lambda ip: ip
    proxy.dial = dial
    try:
        px = proxy.Proxy(0)
        px.configure({"tlsrec": True, "split": "sni"}, True, ["discord.com"])
        px.resolve4 = lambda host: [dst[0]] if host == "discord.com" else []
        for n, want in ((1, [socket.AF_INET6, socket.AF_INET]), (2, [socket.AF_INET])):
            del tried[:]
            a, b = socket.socketpair()
            px.sem.acquire()
            t = threading.Thread(target=px._handle, args=(Conn6(b),))
            t.daemon = True
            t.start()
            a.settimeout(4)
            a.sendall(hello)
            try:
                got = a.recv(100)
            except OSError:
                got = b""
            a.close()
            check(got[:1] == b"\x16" and tried == want, "Bozuk IPv6: %d. baglanti IPv4'ten acildi" % n)
    finally:
        proxy.original_dst, proxy.firewall.public_ip, proxy.dial = old


def line_test():
    """Hat olcumu: cevap eslestirme, kayip sayimi, ping'e kapali ag kayip sayilmaz, bakan yoksa durur."""
    from . import linemon
    req = linemon.echo_request(7, 300)
    check(linemon._checksum(req) == 0, "Ping paketi saglama toplami dogru")
    rep = b"\0" + req[1:]
    check(linemon.is_reply(rep, False, 1, 300) and not linemon.is_reply(rep, False, 1, 301) and not linemon.is_reply(req, False, 7, 300),
          "Ping cevabi sira numarasiyla eslesti")
    ip = b"\x45" + b"\0" * 19
    check(linemon.is_reply(ip + rep, True, 7, 300) and not linemon.is_reply(ip + rep, True, 8, 300), "Baska programin ping cevabi sayilmadi")
    old, linemon.IDLE = linemon.IDLE, 1.5
    try:
        answers = [None, None, 12.0, None, 14.0]
        m = linemon.LineMonitor(lambda host, seq: answers.pop(0) if answers else 9.0)
        m.snapshot()
        real, linemon.time = linemon.time, _FastTime()
        try:
            for _ in range(40):
                snap = m.snapshot()
                if len(snap["samples"]) >= 3:
                    break
                time.sleep(0.05)
        finally:
            linemon.time = real
        check(snap["samples"][:3] == [12.0, None, 14.0], "Ilk cevaptan onceki sessizlik kayip sayilmadi, sonraki sayildi")
        time.sleep(3.0)
        check(not m.running, "Arayuz bakmayinca ping durdu")

        def denied(host, seq):
            raise OSError("izin yok")
        m = linemon.LineMonitor(denied)
        m.snapshot()
        time.sleep(0.2)
        check(m.snapshot()["usable"] is False and not m.running, "Ping izni yoksa olcum kapandi")
    finally:
        linemon.IDLE = old


class _FastTime(object):
    """Testte bir saniyelik araligi kisaltir."""
    monotonic = staticmethod(time.monotonic)

    @staticmethod
    def sleep(sec):
        time.sleep(min(sec, 0.02))


def watch_test():
    """Bekci: hat kopmasi, tek site kapanmasi, tamamen kapanma ve Kapat; ag taklit edilir."""
    from . import engine
    net = {"line": True, "down": ()}
    runs = []

    def fake_all(hosts, method, upstreams, timeout=0, method_for=None):
        time.sleep(0.01)
        return [probe.Result(h, net["line"] and h not in net["down"], "taklit") for h in hosts]

    def fake_one(host, *_a):
        return fake_all([host], None, None)[0]
    saved = [(probe, k, getattr(probe, k)) for k in ("probe_all", "tls_probe", "raw_net_up")]
    saved += [(engine, k, getattr(engine, k)) for k in ("WATCH_OK", "WATCH_RETRY", "ERROR_RETRY_FAST", "ERROR_RETRY_SLOW")]
    saved += [(dns, "flush_system_cache", dns.flush_system_cache), (dns, "resolve", dns.resolve)]
    probe.probe_all, probe.tls_probe, probe.raw_net_up = fake_all, fake_one, lambda *_a: net["line"]
    engine.WATCH_OK, engine.WATCH_RETRY, engine.ERROR_RETRY_FAST, engine.ERROR_RETRY_SLOW = 0.2, 0.05, 0.2, 0.5
    dns.flush_system_cache, dns.resolve = lambda: None, lambda *_a, **_k: []

    eng = engine.Engine(common.Store(), firewall.Null(), None, None)
    eng._isp_lookup = lambda: None
    apply = eng._apply
    eng._apply = lambda *a: (runs.append(a[1].pid), apply(*a))

    def wait(cond, sec=8.0):
        end = time.monotonic() + sec
        while time.monotonic() < end:
            if cond():
                return True
            time.sleep(0.02)
        return False
    try:
        net["line"] = False
        eng.start(wait_network=True)
        time.sleep(0.4)
        check(eng.state == "working" and eng.sub == "İnternet bekleniyor", "Internet yokken bekliyor")
        net["line"] = True
        check(wait(lambda: eng.state == "on" and eng.status == "Erişim açık" and eng.results), "Internet gelince acildi")
        n = len(runs)
        time.sleep(1.0)
        check(len(runs) == n, "Her sey yolundayken bekci dokunmadi")
        eng.fw._present = lambda: len(runs) > n         # baska program kurallari sildi; yeniden kurulunca yerinde
        check(wait(lambda: len(runs) == n + 1) and eng.state == "on", "Silinen guvenlik duvari kurallari yeniden kuruldu")
        time.sleep(0.6)
        check(len(runs) == n + 1, "Kurallar bir kez kuruldu")
        eng.fw._present = lambda: True
        n = len(runs)
        net["line"] = False
        check(wait(lambda: eng.status == "İnternet kesildi"), "Kesinti fark edildi")
        net["line"] = True
        check(wait(lambda: eng.status == "Erişim açık") and len(runs) == n, "Kesintiden taramasiz toparlandi")
        net["down"] = ("roblox.com",)
        check(wait(lambda: eng.status == "Kısmen açık") and len(runs) == n, "Tek site kapaninca tarama yapilmadi")
        net["down"] = ()
        check(wait(lambda: eng.status == "Erişim açık"), "Site donunce tam aciga gecti")
        net["down"] = ("discord.com", "roblox.com")
        check(wait(lambda: eng.state == "error"), "Hepsi kapaninca bastan arandi (%s)" % eng.status)
        net["down"] = ()
        check(wait(lambda: eng.state == "on" and eng.status == "Erişim açık"), "Hatada takili kalmadi")
        eng.stop()
        n = len(runs)
        time.sleep(0.8)
        check(eng.state == "off" and len(runs) == n, "Kapatinca kapali kaldi")
    finally:
        eng.stop(quiet=True)
        for mod, k, v in saved:
            setattr(mod, k, v)


def tweak_test():
    from . import tweaks
    d = tempfile.mkdtemp(prefix="xrnet-sysctl-")
    vals = {"net.core.default_qdisc": "pfifo_fast", "net.ipv4.tcp_congestion_control": "cubic",
            "net.ipv4.tcp_available_congestion_control": "reno cubic bbr",
            "net.core.rmem_max": "212992", "net.core.wmem_max": "33554432",
            "net.ipv4.tcp_rmem": "4096 131072 6291456", "net.ipv4.tcp_wmem": "4096 16384 4194304",
            "net.ipv4.tcp_fastopen": "1", "net.ipv4.tcp_syn_retries": "6"}
    for k, v in vals.items():
        p = os.path.join(d, k.replace(".", "/"))
        os.makedirs(os.path.dirname(p), exist_ok=True)
        with open(p, "w") as f:
            f.write(v + "\n")
    old = tweaks.SYSCTL_DIR
    tweaks.SYSCTL_DIR = d
    try:
        check(len(tweaks.ALL) == 35 and len({t.id for t in tweaks.ALL}) == 35, "35 benzersiz hizlandirma ayari")
        check(tweaks.wide_range("1024 65535", "10240 65535") and not tweaks.wide_range("32768 60999", "10240 65535"),
              "Port araligi kontrolu")
        done, skipped = tweaks.apply({"bbr", "wmem_max", "tcp_rmem", "fastopen", "syn"})
        check(done == 5, "Hizlandirma uygulandi (%d/5)" % done)
        check(tweaks.read_sysctl("net.ipv4.tcp_congestion_control") == "bbr", "BBR acildi")
        check(tweaks.read_sysctl("net.core.wmem_max") == "33554432", "Zaten buyuk deger kuculmedi")
        check(tweaks.read_sysctl("net.ipv4.tcp_rmem") == "4096 131072 16777216", "Tampon buyutuldu")
        st = {s["id"]: s for s in tweaks.status()}
        check(st["fastopen"]["applied"] and not st["mtu"]["supported"], "Durum: uygulandi / desteklenmiyor")
        tweaks.revert(None)
        check(all(tweaks.read_sysctl(k) == v for k, v in vals.items()), "Geri al ilk degerleri geri yazdi")
    finally:
        tweaks.SYSCTL_DIR = old


def sysdns_test():
    """Cloudflare DNS: duz resolv.conf yolu gecici dosyada (gercek sisteme dokunmaz)."""
    from . import sysdns
    tmpdir = tempfile.mkdtemp(prefix="xrnet-dns-")
    old_path = sysdns.RESOLV_CONF
    try:
        orig = "# saglayici\nnameserver 192.168.1.1\nsearch lan\noptions edns0\n"
        path = os.path.join(tmpdir, "resolv.conf")
        with open(path, "w") as f:
            f.write(orig)
        sysdns.RESOLV_CONF = path
        sysdns._resolv_apply()
        with open(path) as f:
            new = f.read()
        check("nameserver 1.1.1.1" in new and "nameserver 1.0.0.1" in new and "192.168.1.1" not in new
              and "search lan" in new and "options edns0" in new, "Cloudflare DNS yazildi (resolv.conf)")
        check((sysdns._load_backup() or {}).get("method") == "resolv", "Eski DNS yedeklendi")
        check(sysdns.revert(), "DNS geri alindi")
        with open(path) as f:
            check(f.read() == orig, "resolv.conf birebir eski haline dondu")
        check(sysdns._load_backup() is None and not sysdns.revert(), "Yedek silindi, ikinci geri alma zararsiz")
        if hasattr(os, "symlink") and common.IS_LINUX:
            real = os.path.join(tmpdir, "real.conf")
            with open(real, "w") as f:
                f.write("nameserver 10.0.0.1\n")
            os.remove(path)
            os.symlink(real, path)
            sysdns._resolv_apply()
            check(not os.path.islink(path), "Baglantili resolv.conf dosyayla degisti")
            sysdns.revert()
            check(os.path.islink(path) and os.readlink(path) == real, "Baglanti (symlink) geri kondu")
    finally:
        sysdns.RESOLV_CONF = old_path
        try:
            os.remove(os.path.join(common.VAR_DIR, "sysdns-backup.json"))
        except OSError:
            pass


def api_test():
    from . import server, speedtest, engine
    from urllib.request import Request, urlopen
    from urllib.error import HTTPError
    store = common.Store()
    eng = engine.Engine(store, firewall.Null(), None, None)
    app = server.App(store, eng, speedtest.SpeedTest(), "tok123")
    with socket.socket() as s:       # servis calisirken asil port dolu olabilir: bos port sec
        s.bind(("127.0.0.1", 0))
        port = s.getsockname()[1]
    try:
        srv = server.serve(app, port)
    except OSError as e:
        check(False, "API sunucusu acilamadi: %s" % e)
        return
    base = "http://127.0.0.1:%d" % port

    def call(path, body=None, token="tok123", host=None):
        h = {"Content-Type": "application/json"}
        if token:
            h["X-XRNet-Token"] = token
        if host:
            h["Host"] = host
        req = Request(base + path, data=json.dumps(body).encode() if body is not None else None, headers=h)
        try:
            with urlopen(req, timeout=5) as r:
                return r.status, json.loads(r.read().decode() or "{}") if "json" in r.headers.get("Content-Type", "") else r.read()
        except HTTPError as e:
            return e.code, None

    try:
        code, st = call("/api/state")
        check(code == 200 and st["engine"]["state"] == "off" and st["profiles"], "API durum")
        check(call("/api/state", token=None)[0] == 401, "Belirtecsiz istek reddedildi")
        check(call("/api/state", token="yanlis")[0] == 401, "Yanlis belirtec reddedildi")
        check(call("/api/state", host="evil.com:%d" % port)[0] == 403, "Yabanci Host reddedildi (rebinding)")
        page = call("/")[1].decode("utf-8")
        # Hattaki noktanin izi bu renklerin sonuna saydamlik ekler: kisa yazim (#fff) cizimi durdurur
        check(all(re.search(r"--%s:#[0-9a-f]{6};" % n, page) for n in ("ink", "bad")), "Arayuz renkleri 6 haneli")
        code, _ = call("/api/config", {"config": {"dns": "custom", "dns_custom": "1.2.3"}})
        check(code == 400, "Gecersiz DNS ayari reddedildi")
        code, _ = call("/api/config", {"config": {"mode": "profile", "profile": "tr-dis", "sites": "discord.com x"}})
        check(code == 200 and store.config["profile"] == "tr-dis" and store.config["sites"] == ["discord.com"],
              "Ayar kaydedildi")
        code, _ = call("/api/config", {"config": {"sites": "   "}})
        check(code == 400, "Bos site listesi reddedildi")
        check(call("/api/bilinmeyen", {})[0] == 404, "Bilinmeyen islem")
        code, page = call("/", token=None)
        check(code == 200 and b"XR Net" in page, "Arayuz sayfasi sunuluyor")
        fonts = [p for p in server.STATIC if p.startswith("/fonts/")]
        check(len(fonts) == 4 and all(call(p, token=None)[1][:4] == b"\0\1\0\0" and p.encode() in page for p in fonts),
              "Yazi tipleri sunuluyor ve sayfa onlari kullaniyor")
    finally:
        srv.shutdown()
        srv.server_close()


def _test_key(bits=1024):
    """Deneme icin kucuk bir RSA anahtari: (n, d)."""
    import random

    def prime(size):
        while True:
            p = random.getrandbits(size) | (3 << size - 2) | 1
            if p % 65537 != 1 and all(pow(a, p - 1, p) == 1 for a in (2, 3, 5, 7, 11, 13)):
                return p
    p, q = prime(bits // 2), prime(bits // 2)
    return p * q, pow(65537, -1, (p - 1) * (q - 1)) if sys.version_info >= (3, 8) else _inverse(65537, (p - 1) * (q - 1))


def _inverse(a, m):
    old, r, x, y = a, m, 1, 0
    while r:
        q = old // r
        old, r, x, y = r, old - q * r, y, x - q * y
    return x % m


def update_test():
    """Guncelleyici: yerel sunucudan deneme anahtariyla imzali yayin; bozuk imza, yanlis ozet, yarim indirme, erteleme sayaci."""
    import base64
    import hashlib
    import io
    import tarfile
    from http.server import BaseHTTPRequestHandler, HTTPServer
    from . import VERSION, engine, server, speedtest, updater

    n, d = _test_key()
    size = (n.bit_length() + 7) // 8
    modulus = base64.b64encode(n.to_bytes(size, "big")).decode()
    files, cut = {}, [0]

    class Handler(BaseHTTPRequestHandler):
        def log_message(self, fmt, *args):
            pass

        def do_GET(self):
            body = files.get(self.path)
            self.send_response(200 if body is not None else 404)
            body = body or b""
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            if cut[0] and len(body) > 5000:
                cut[0] -= 1
                body = body[:4000]
            self.wfile.write(body)

    def package(names):
        buf = io.BytesIO()
        with tarfile.open(fileobj=buf, mode="w:gz") as t:
            for name in names:
                info = tarfile.TarInfo(name)
                data = os.urandom(6000)
                info.size = len(data)
                t.addfile(info, io.BytesIO(data))
        return buf.getvalue()

    def publish(version, promised, served=None, history=None):
        raw = json.dumps({"format": 1, "tag": "v" + version, "platforms": {"linux": {
            "version": version, "file": "xrnet-linux.tar.gz", "size": len(promised),
            "sha256": hashlib.sha256(promised).hexdigest(), "notes": ["deneme"], "history": history or [version]}}}).encode()
        tail = b"\x00" + updater.SHA256_PREFIX + hashlib.sha256(raw).digest()
        m = int.from_bytes(b"\x00\x01" + b"\xff" * (size - 2 - len(tail)) + tail, "big")
        files["/latest/download/update.json"] = raw
        files["/latest/download/update.json.sig"] = base64.b64encode(pow(m, d, n).to_bytes(size, "big"))
        files["/download/v%s/xrnet-linux.tar.gz" % version] = promised if served is None else served

    def refused(fn):
        try:
            fn()
        except (updater.UpdateError, OSError):
            return True
        return False

    web = HTTPServer(("127.0.0.1", 0), Handler)
    threading.Thread(target=web.serve_forever, daemon=True).start()
    base = "http://127.0.0.1:%d/" % web.server_port
    store = common.Store()
    eng = engine.Engine(store, firewall.Null(), None, None)
    started, launched = [], []
    eng.start = lambda wait_network=False: started.append(1)
    make = lambda **kw: updater.Updater(store, eng, base, kw.get("modulus", modulus), launched.append)
    good = package(["xrnet-linux/install.sh", "xrnet-linux/xrnet/__init__.py"])
    sleep, updater.time.sleep = time.sleep, lambda s: sleep(0.01)
    try:
        u = make()
        check(not u.check(3) and u.found is None, "Yayin yokken guncelleyici sorun cikarmiyor")
        publish("99.0.0", good)
        check(u.check(3) and u.snapshot()["version"] == "99.0.0" and u.snapshot()["tag"], "Yeni surum bulundu")
        check(os.path.isfile(os.path.join(u.unpack(u.download(u.found)), "install.sh")) and u.progress == 1, "Indi, ozeti tuttu, acildi")
        cut[0] = 1
        check(os.path.getsize(u.download(u.found)) == len(good), "Yarida kesilen indirme yeniden denendi")
        cut[0] = 99
        check(refused(lambda: u.download(u.found)), "Hep yarim gelen dosya kabul edilmedi")
        cut[0] = 0
        publish("99.0.0", good, bytes(len(good)))
        check(refused(lambda: u.download(u.found)), "Ozeti tutmayan dosya reddedildi")
        for bad in ("../disari", "xrnet-linux/../../disari", "/etc/disari"):
            publish("99.0.0", package(["xrnet-linux/install.sh", bad]))
            u.check(3)
            check(refused(lambda: u.unpack(u.download(u.found))), "Klasor disina cikan paket reddedildi (%s)" % bad)
        publish(VERSION, good)
        check(u.check(3) and u.found is None, "Ayni surum icin uyarmiyor")
        publish("0.9.0", good)
        check(u.check(3) and u.found is None, "Eski surume dondurmuyor")
        publish("99.0.0", good)
        files["/latest/download/update.json"] = files["/latest/download/update.json"].replace(b"99.0.0", b"99.0.1")
        check(not u.check(3) and u.found is None, "Degistirilmis bilgi reddedildi")
        publish("99.0.0", good)
        check(not make(modulus=None).check(3), "Gercek anahtar deneme imzasini kabul etmiyor")
        files["/latest/download/update.json.sig"] = b"bozuk"
        check(not u.check(3), "Bozuk imza reddedildi")

        for late in (1, 2, 3):
            publish("%d.0.0" % (90 + late), good, history=["%d.0.0" % (91 + i) for i in range(late)])
            check(u.check(3) and not u.locked and u.snapshot()["left"] == 3 - late, "%d. guncelleme ertelenebilir" % late)
        app = server.App(store, eng, speedtest.SpeedTest(), "x", u)
        eng.state = "on"
        four = ["91.0.0", "92.0.0", "93.0.0", "94.0.0"]
        publish("94.0.0", good, history=[VERSION, "0.9.0"] + four + four)
        check(u.check(3) and u.locked and eng.state == "off" and app.act("toggle", {})[0] == 409 and not started,
              "4. guncelleme ciktigi an kilitledi, erisim acilmiyor")
        check(u.install(), "Kilitliyken guncelleme basladi")
        for _ in range(300):
            if u.step == updater.FAILED:
                break
            sleep(0.01)
        check(launched and store.get_state("resume") is None and u.step == updater.FAILED, "Kurulum geri donmezse hata gosteriliyor")
        check(u.check(3) and u.locked and u.step == updater.FAILED and u.error and not started, "Kurulamayinca kilit suruyor, hata gorunuyor")
        late = make()
        late._loop = lambda connect: started.append(connect)
        late.start(True)
        sleep(0.05)
        check(started == [True], "Zorunluysa bir dahaki acilista once guncellemeye bakiliyor")
        del started[:]
        publish("95.0.0", good, history=four + ["95.0.0"])
        u.launch = lambda root: launched.append(u.found["version"])
        u.install()
        for _ in range(300):
            if u.step == updater.FAILED:
                break
            sleep(0.01)
        check(launched[-1] == "95.0.0", "Guncelle deyince o an en son surum indiriliyor")
        publish(VERSION, good)
        check(u.check(3) and not u.locked and started == [1] and store.get_state("upd_must") is None,
              "Zorunlu surum yayindan kalkinca kilit acildi, erisim geri geldi")
        del started[:]
        publish("94.0.0", good, history=four)
        eng.state = "on"
        u.check(3)
        publish(VERSION, good)
        u.install()
        for _ in range(300):
            if u.step == updater.NONE:
                break
            sleep(0.01)
        sleep(0.05)
        check(not u.locked and u.step == updater.NONE and started == [1], "Guncelle'ye basinca surum yayindan kalkmis: kilit acildi")
        store.set_state("resume", "on")
        store.set_state("resume_to", "99.0.0")
        back = make()
        check(back.resume() == "on" and back.step == updater.FAILED and store.get_state("resume") is None, "Eski surum geri geldiyse hata gosteriliyor")
        store.set_state("resume", "off")
        store.set_state("resume_to", VERSION)
        done = make()
        check(done.resume() == "off" and done.step == updater.NONE, "Basarili guncellemeden sonra hata yok")
    finally:
        updater.time.sleep = sleep
        web.shutdown()
        web.server_close()
        for k in ("upd_must", "resume", "resume_to"):
            store.set_state(k, None)


def live():
    up = dns.YANDEX
    ips = dns.resolve("discord.com", up)
    check(bool(ips), "Yandex 1253 DNS cozdu: %s" % ips[:2])
    f = dns.Forwarder(0)
    for ups, name in ((dns.AUTO, "otomatik"), (dns.OPENDNS, "OpenDNS"), (dns.YANDEX, "yalniz Yandex")):
        f.upstreams = list(ups)
        f.clear_cache()
        ips = dns.answer_ips(f.answer(dns.build_query("tr.rbxcdn.com")[1]) or b"")
        check(bool(ips), "Roblox resim sunucusu cozuldu (%s): %s" % (name, [i[0] for i in ips][:2]))
    r = probe.tls_probe("www.google.com", None, None)
    check(r.ok, "Kontrol sitesi (google) hilesiz: %s" % r.detail)
    r = probe.tls_probe("expired.badssl.com", None, None)
    check(not r.ok, "Suresi dolmus sertifika reddedildi: %s" % r.detail)
    base = probe.tls_probe("discord.com", None, None)
    print("INFO discord.com hilesiz + sistem DNS: %s (%s)" % ("acik" if base.ok else "kapali", base.detail))
    for _pid, name, m, use_dns, _ in desync.PROFILES:
        if m.get("fake") and not desync.fake_supported():
            print("INFO %s: bu sistemde sahte paket yok, atlandi" % name)
            continue
        t0 = time.time()
        res = probe.probe_all(["discord.com", "roblox.com"], m, up if use_dns else None)
        print("INFO %-26s %s  (%d ms)" % (name, "  ".join("%s:%s" % (x.host, "ok" if x.ok else x.detail) for x in res),
                                          int((time.time() - t0) * 1000)))


def main(with_live=False):
    home = tempfile.mkdtemp(prefix="xrnet-test-")
    os.environ["XRNET_HOME"] = home
    common.set_home(home)          # testler gercek /etc ve /var/lib'e dokunmasin
    print("XR Net selftest - Python %s, %s" % (sys.version.split()[0], sys.platform))
    offline()
    if with_live:
        live()
    print("SONUC: %d gecti, %d kaldi%s" % (_passes[0], len(_fails), "" if not _fails else " -> " + ", ".join(_fails)))
    return 0 if not _fails else 1
