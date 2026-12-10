"""Kendi kendini test: paket bolme, DNS, kurallar, ayarlar, API. --live ile gercek siteler de denenir."""
import json
import os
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
    check("redirect to :%d" % common.DNS_PORT not in t and "tcp dport { 80, 443 } redirect" in t and "fc00::/7" in t,
          "nftables kurallari (tum siteler, IPv6)")
    t = nft._table("ip6", True, True, True, nat=False)
    check("nat_out" not in t and "@targets reject" in t and "udp dport 53 reject" in t, "IPv6 NAT yoksa engelleme kurali")
    check(firewall.public_ip("162.159.128.233") == "162.159.128.233" and firewall.public_ip("2606:4700::1") == "2606:4700::1"
          and all(firewall.public_ip(x) is None for x in ("127.0.0.1", "192.168.1.1", "10.0.0.5", "::1", "fe80::1",
                                                          "0.0.0.0", "1.2.3.4 }; flush ruleset", "x")),
          "Hedef IP dogrulama (ozel/yerel/enjeksiyon reddi)")

    tweak_test()
    sysdns_test()
    api_test()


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
    finally:
        srv.shutdown()
        srv.server_close()


def live():
    up = dns.YANDEX
    ips = dns.resolve("discord.com", up)
    check(bool(ips), "Yandex 1253 DNS cozdu: %s" % ips[:2])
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
