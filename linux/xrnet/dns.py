"""DNS: zehirlenmemis cozumleme ve DNS yonlendirici.

GoodbyeDPI'in --dns-addr 77.88.8.8 --dns-port 1253 secenegi gibi, sistemin 53. porta giden DNS
sorgulari guvenlik duvariyla buraya yonlendirilir ve Yandex'in 1253 portuna (saglayici bu portu
kurcalamaz) iletilir. Listedeki sitelerin cevaplarindaki IP'ler, sadece o IP'lere hile uygulansin
diye guvenlik duvarina bildirilir.
"""
import os
import random
import socket
import struct
import threading

from . import common
from .common import log

YANDEX = [("77.88.8.8", 1253), ("77.88.8.1", 1253)]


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


def exchange(query, upstreams, timeout=2.0):
    """Sorguyu sirayla ust sunuculara yollar; ilk gecerli cevabi dondurur (yoksa None)."""
    txid = query[:2]
    for host, port in upstreams:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        try:
            common.mark_socket(s)
            s.settimeout(timeout)
            s.sendto(query, (host, port))
            while True:
                data, src = s.recvfrom(4096)
                if src[0] == host and len(data) >= 12 and data[:2] == txid:
                    return data
        except OSError:
            continue
        finally:
            s.close()
    return None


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
        self.upstreams = list(YANDEX)
        self.watch = []                 # IP'si ogrenilecek alan adlari
        self.on_ips = None              # callback(list of ip)
        self.socks = []
        self.sem = threading.BoundedSemaphore(128)
        self.running = False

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
            resp = exchange(data, list(self.upstreams), 2.0)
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
