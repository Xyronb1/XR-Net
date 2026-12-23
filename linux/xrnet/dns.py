"""DNS: zehirlenmemis cozumleme ve DNS yonlendirici.

GoodbyeDPI'in --dns-addr 77.88.8.8 --dns-port 1253 secenegi gibi, sistemin 53. porta giden DNS
sorgulari guvenlik duvariyla buraya yonlendirilir ve 53 disi porttan dinleyen bir DNS'e (saglayici bu
portlari kurcalamaz) iletilir. Listedeki sitelerin cevaplarindaki IP'ler, sadece o IP'lere hile uygulansin
diye guvenlik duvarina bildirilir.
"""
import os
import random
import select
import socket
import struct
import threading
import time

from . import common
from .common import log

YANDEX = [("77.88.8.8", 1253), ("77.88.8.1", 1253)]
QUAD9 = [("9.9.9.10", 9953), ("149.112.112.10", 9953)]      # filtresiz Quad9
# OpenDNS sorana YAKIN sunucuyu dondurur. Quad9 ve Yandex oyle yapmadigi icin Roblox resimleri, TikTok, Steam 10 ms
# yerine 50-75 ms uzaktaki sunuculardan geliyordu (2026-12-23 olcumu); onlar yedek.
OPENDNS = [("208.67.222.222", 443), ("208.67.220.220", 443)]
AUTO = [OPENDNS[0], QUAD9[0], OPENDNS[1], YANDEX[0]]        # uc ayri sirket: biri kapaliysa digeri
# Bir sunucu adi eksik cozerse sorulacaklar (53 disi port: saglayici araya giremez)
SECOND_OPINION = OPENDNS + QUAD9
HEDGE = 0.25            # bir sunucu bu kadar surede cevap vermezse siradaki de sorulur (sn)
CACHE_MAX, CACHE_TTL_MIN, CACHE_TTL_MAX, CACHE_STALE = 2000, 30, 900, 3600
CACHE_GRACE = 300       # omru yeni biten cevap bu sure boyunca hemen verilir, tazesi arkadan sorulur (sn)


def parse_upstream(text):
    """'1.2.3.4:5353' veya '1.2.3.4' -> [(ip, port)]; gecersizse []."""
    out = []
    for part in (text or "").replace(",", " ").split():
        host, port = part, 53
        if part.count(":") == 1:
            host, p = part.split(":")
            try:
                port = int(p)
            except ValueError:
                continue
        try:
            socket.inet_aton(host)
        except OSError:
            continue
        if host.count(".") == 3 and 0 < port < 65536:
            out.append((host, port))
    return out


def system_upstreams():
    """Sistemin gercek DNS sunuculari (systemd-resolved'in arkasindakiler dahil); 127.x haric."""
    out = []
    for path in ("/run/systemd/resolve/resolv.conf", "/etc/resolv.conf", "/run/NetworkManager/resolv.conf"):
        try:
            with open(path) as f:
                for line in f:
                    parts = line.split()
                    if len(parts) >= 2 and parts[0] == "nameserver":
                        ip = parts[1]
                        if ip.count(".") == 3 and not ip.startswith("127.") and (ip, 53) not in out:
                            out.append((ip, 53))
        except OSError:
            continue
        if out:
            break
    return out or [("1.1.1.1", 53)]


# ---------------------------------------------------------------- mesaj

def build_query(name, qtype=1):
    txid = random.randint(0, 0xFFFF)
    q = struct.pack("!HHHHHH", txid, 0x0100, 1, 0, 0, 0)
    for label in name.rstrip(".").split("."):
        b = label.encode("ascii")
        q += struct.pack("B", len(b)) + b
    return txid, q + b"\x00" + struct.pack("!HH", qtype, 1)


def _skip_name(buf, off):
    while True:
        n = buf[off]
        if n == 0:
            return off + 1
        if n & 0xC0 == 0xC0:
            return off + 2
        off += 1 + n


def question_name(buf):
    """Sorgudaki ilk ismin metni ve tipi; bozuk paket icin (None, 0)."""
    try:
        off, labels = 12, []
        while True:
            n = buf[off]
            if n == 0:
                off += 1
                break
            if n & 0xC0:
                return None, 0
            labels.append(buf[off + 1:off + 1 + n].decode("ascii", "ignore"))
            off += 1 + n
        qtype = struct.unpack_from("!H", buf, off)[0]
        return ".".join(labels).lower(), qtype
    except (IndexError, struct.error):
        return None, 0


def answer_ips(buf):
    """Cevaptaki A/AAAA kayitlari: [(ip, ttl)]."""
    out = []
    try:
        qd, an = struct.unpack_from("!HH", buf, 4)
        off = 12
        for _ in range(qd):
            off = _skip_name(buf, off) + 4
        for _ in range(an):
            off = _skip_name(buf, off)
            rtype, _cls, ttl, rlen = struct.unpack_from("!HHIH", buf, off)
            off += 10
            rdata = buf[off:off + rlen]
            off += rlen
            if rtype == 1 and rlen == 4:
                out.append((socket.inet_ntop(socket.AF_INET, rdata), ttl))
            elif rtype == 28 and rlen == 16:
                out.append((socket.inet_ntop(socket.AF_INET6, rdata), ttl))
    except (IndexError, struct.error, ValueError, OSError):
        pass
    return out


def with_ttl(buf, ttl):
    """Cevabin kopyasi; kayit omurleri en cok ttl saniye."""
    out = bytearray(buf)
    try:
        qd, an = struct.unpack_from("!HH", buf, 4)
        off = 12
        for _ in range(qd):
            off = _skip_name(buf, off) + 4
        for _ in range(an):
            off = _skip_name(buf, off)
            _t, _c, old, rlen = struct.unpack_from("!HHIH", buf, off)
            struct.pack_into("!I", out, off + 4, min(old, ttl))
            off += 10 + rlen
    except (IndexError, struct.error):
        pass
    return bytes(out)


def min_ttl(buf):
    """Cevap kayitlarinin en kisa omru (sn); kayit yoksa ya da okunamazsa 0."""
    try:
        qd, an = struct.unpack_from("!HH", buf, 4)
        off, ttls = 12, []
        for _ in range(qd):
            off = _skip_name(buf, off) + 4
        for _ in range(an):
            off = _skip_name(buf, off)
            _t, _c, ttl, rlen = struct.unpack_from("!HHIH", buf, off)
            ttls.append(ttl)
            off += 10 + rlen
        return min(ttls) if ttls else 0
    except (IndexError, struct.error):
        return 0


def dangling(resp):
    """Eksik cevap: A sorgusuna takma ad (CNAME) donmus ama IP yok. Yandex, Roblox'un resim sunucusuna
    (tr.rbxcdn.com) boyle cevap verdigi icin resimler yuklenmiyordu."""
    if resp is None or resp[3] & 0x0F != 0 or resp[2] & 0x02:
        return False
    return struct.unpack_from("!H", resp, 6)[0] > 0 and question_name(resp)[1] == 1 and not answer_ips(resp)


def _answered(resp):
    """Tam sonuc mu: NOERROR ya da 'boyle bir site yok'. SERVFAIL/REFUSED ve eksik cevapta digerine sorulur."""
    return resp is not None and resp[3] & 0x0F in (0, 3) and not dangling(resp)


def exchange(query, upstreams, timeout=2.0):
    """Sorguyu sunuculara kademeli yollar (biri gecikirse digeri de sorulur); ilk gecerli cevap kazanir.

    Hepsi hata dondurduyse hata cevabini, hepsi sustuysa None dondurur. timeout toplam suredir.
    """
    txid, pending, socks, refused = query[:2], list(upstreams), {}, None
    start = time.monotonic()
    next_send = start
    try:
        while True:
            now = time.monotonic()
            if now - start >= timeout:
                return refused
            if pending and (now >= next_send or not socks):
                host, port = pending.pop(0)
                s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
                try:
                    common.mark_socket(s)
                    s.setblocking(False)
                    s.sendto(query, (host, port))
                    socks[s] = host
                except OSError:
                    s.close()
                    continue
                next_send = now + HEDGE
            if not socks and not pending:
                return refused
            end = start + timeout
            wait = max(0.0, (min(end, next_send) if pending else end) - time.monotonic())
            for s in select_readable(list(socks), wait):
                try:
                    data, src = s.recvfrom(4096)
                except OSError:
                    socks.pop(s)
                    s.close()
                    continue
                if src[0] != socks[s] or len(data) < 12 or data[:2] != txid:
                    continue
                if _answered(data):
                    return data
                refused = data
                socks.pop(s)
                s.close()
    finally:
        for s in socks:
            s.close()


def select_readable(socks, timeout):
    """Okunabilir soketler; poll() 1024 dosya tanimlayici sinirina takilmaz (select'te sinir var)."""
    if hasattr(select, "poll"):
        p, by_fd = select.poll(), {}
        for s in socks:
            p.register(s.fileno(), select.POLLIN | select.POLLPRI)
            by_fd[s.fileno()] = s
        return [by_fd[fd] for fd, _ in p.poll(timeout * 1000)]
    if not socks:
        time.sleep(timeout)
        return []
    r, _, x = select.select(socks, [], socks, timeout)
    return list(set(r) | set(x))


def resolve(host, upstreams, timeout=2.0, v6=False):
    """Belirtilen DNS sunucusuyla A (ve istenirse AAAA) kayitlarini cozer. upstreams None ise sistem."""
    if upstreams is None:
        try:
            fam = 0 if v6 else socket.AF_INET
            infos = socket.getaddrinfo(host, 443, fam, socket.SOCK_STREAM)
            return list(dict.fromkeys(i[4][0] for i in infos))
        except OSError:
            return []
    ips = []
    for qtype in ((1, 28) if v6 else (1,)):
        _, q = build_query(host, qtype)
        r = exchange(q, upstreams, timeout)
        if r:
            ips.extend(ip for ip, _ in answer_ips(r) if ip not in ips)
    return ips


# ---------------------------------------------------------------- yonlendirici

class Forwarder(object):
    """127.0.0.1:DNS_PORT ve [::1]:DNS_PORT uzerinde UDP DNS yonlendirici."""

    def __init__(self, port=common.DNS_PORT):
        self.port = port
        self.upstreams = list(AUTO)
        self.watch = []                 # IP'si ogrenilecek alan adlari
        self.on_ips = None              # callback(list of ip)
        self.socks = []
        self.sem = threading.BoundedSemaphore(128)
        self.running = False
        self.fallback = system_upstreams    # asil sunucular susarsa sorulacaklar
        self.cache = {}                     # soru -> (cevap, taze_bitis, eski_bitis)
        self.cache_lock = threading.Lock()
        self.asking = {}                    # su an sorulan soru -> bitince kurulan Event

    def clear_cache(self):
        with self.cache_lock:
            self.cache.clear()

    def answer(self, data):
        """Onbellekten ya da sunuculardan cevap; kaynaklar bir an susarsa suresi gecmis cevap verilir."""
        key, now = data[2:], time.monotonic()
        with self.cache_lock:
            hit = self.cache.get(key)
            if hit and now < hit[1]:
                return data[:2] + with_ttl(hit[0], int(hit[1] - now) + 1)[2:]
            waiting = self.asking.get(key)
            if waiting is None:
                self.asking[key] = threading.Event()
        if hit and now < hit[1] + CACHE_GRACE:
            # Omru yeni bitti: uygulama beklemesin, tazesi arkadan gelsin
            if waiting is None:
                t = threading.Thread(target=self._lookup, args=(data, key, hit))
                t.daemon = True
                t.start()
            return data[:2] + with_ttl(hit[0], 5)[2:]
        if waiting is not None:
            # Ayni soru zaten soruluyor: ikinci kez disari gitmesin
            waiting.wait(4.5)
            with self.cache_lock:
                hit = self.cache.get(key)
            if hit and time.monotonic() < hit[1]:
                return data[:2] + hit[0][2:]
            return self._ask(data, key, hit)
        return self._lookup(data, key, hit)

    def _lookup(self, data, key, hit):
        try:
            return self._ask(data, key, hit)
        finally:
            with self.cache_lock:
                done = self.asking.pop(key, None)
            if done:
                done.set()

    def _ask(self, data, key, hit):
        now = time.monotonic()
        stale = data[:2] + with_ttl(hit[0], 5)[2:] if hit and now < hit[2] else None
        ups = list(self.upstreams)
        resp = exchange(data, ups, 2.0)
        if dangling(resp):
            full = exchange(data, [u for u in SECOND_OPINION if u not in ups], 1.5)
            if _answered(full):
                resp = full
            elif stale:
                return stale
        elif not _answered(resp):
            if stale:
                return stale
            name, _ = question_name(data)
            # Listedeki siteye yedekten sorulmaz: saglayicinin DNS'i sahte adres verir, o da ogrenilirdi
            if not (name and common.host_in_list(name, self.watch)):
                spare = [u for u in list(self.fallback()) + [("1.1.1.1", 53)] if u not in ups]
                resp = exchange(data, list(dict.fromkeys(spare)), 2.0) or resp
            if not _answered(resp):
                return resp
        ttl = min_ttl(resp)
        if ttl > 0 and not resp[2] & 0x02:      # kesik (TC) cevap saklanmaz: soru TCP'den tekrar gelir
            with self.cache_lock:
                if len(self.cache) >= CACHE_MAX:
                    self.cache.clear()
                self.cache[key] = (resp, now + max(CACHE_TTL_MIN, min(ttl, CACHE_TTL_MAX)), now + CACHE_STALE)
        return resp

    def start(self):
        for fam, addr in ((socket.AF_INET, "127.0.0.1"), (socket.AF_INET6, "::1")):
            try:
                s = socket.socket(fam, socket.SOCK_DGRAM)
                s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                if fam == socket.AF_INET6:
                    s.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
                s.bind((addr, self.port))
                self.socks.append(s)
            except OSError as e:
                if fam == socket.AF_INET:
                    raise
                log("IPv6 DNS dinleyicisi açılamadı (%s), sadece IPv4", e)
        self.running = True
        for s in self.socks:
            t = threading.Thread(target=self._loop, args=(s,), name="dns")
            t.daemon = True
            t.start()

    def _loop(self, s):
        while self.running:
            try:
                data, addr = s.recvfrom(4096)
            except OSError:
                if not self.running:
                    return
                continue
            if len(data) < 12 or not self.sem.acquire(False):
                continue
            t = threading.Thread(target=self._handle, args=(s, data, addr))
            t.daemon = True
            t.start()

    def _handle(self, s, data, addr):
        try:
            resp = self.answer(data)
            if resp is None:
                return
            name, _ = question_name(data)
            if name and self.on_ips and common.host_in_list(name, self.watch):
                ips = [ip for ip, _ in answer_ips(resp)]
                if ips:
                    self.on_ips(ips)
            s.sendto(resp, addr)
        except OSError:
            pass
        finally:
            self.sem.release()

    def stop(self):
        self.running = False
        for s in self.socks:
            try:
                s.close()
            except OSError:
                pass
        self.socks = []


def flush_system_cache():
    """Sistemin DNS onbellegini temizler (systemd-resolved, nscd, dnsmasq)."""
    if not common.IS_LINUX:
        return
    for cmd in (["resolvectl", "flush-caches"], ["systemd-resolve", "--flush-caches"]):
        if common.which(cmd[0]):
            code, _ = common.run(cmd, timeout=5)
            if code == 0:
                break
    if common.which("nscd"):
        common.run(["nscd", "-i", "hosts"], timeout=5)
    if os.path.exists("/run/dnsmasq") or common.which("dnsmasq"):
        common.run(["pkill", "-HUP", "-x", "dnsmasq"], timeout=5)
