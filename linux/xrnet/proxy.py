"""Seffaf TCP proxy: guvenlik duvarinin yonlendirdigi web baglantilarini (common.WEB_PORTS) karsilar.

Asil hedefi SO_ORIGINAL_DST ile ogrenir, ayni hedefe isaretli (MARK) bir baglanti acar, ilk paketi
(ClientHello / HTTP istegi) secili yontemle gonderir, sonra iki yonu oldugu gibi aktarir. Sunucudan cevap
gelmezse (DPI baglantiyi kesti ya da yuttu) uygulama fark etmeden yeni baglantiyla sonraki yontem denenir;
tutan yontem o site icin hatirlanir.
"""
import errno
import socket
import struct
import threading
import time

from . import common, desync, dns, firewall
from .common import log

SO_ORIGINAL_DST = 80
FIRST_WAIT = 0.4         # ilk paketin tamamini bekleme suresi (sn)
CONNECT_TIMEOUT = 20     # zayif hatta SYN 1, 3, 7 ve 15. saniyede yeniden gider
V6_TIMEOUT = 2.0         # IPv6 bu surede baglanmazsa ayni sitenin IPv4'une gecilir
V6_REST = 60.0           # ulasilamayan IPv6 bu kadar sure yeniden denenmez
MAX_CONN = 1500
BUF = 65536
WRITE_TIMEOUT = 120
IDLE_TIMEOUT = 3600      # sessiz bildirim/sohbet baglantilari kopmasin; olu baglantiyi TCP keepalive bulur
OUTAGE = 8.0             # hat yokken baglantiyi reddetmeden once beklenecek sure (sn)
HEDGE = 1.5              # cevap bu kadar gecikirse siradaki yontem de yarisa girer
RACE_LIMIT = 30.0        # butun denemelerin toplam suresi
MAX_ATTEMPTS = 5


def original_dst(conn):
    """REDIRECT edilmeden onceki (ip, port); yonlendirilmemis baglantida None."""
    try:
        if conn.family == socket.AF_INET:
            raw = conn.getsockopt(socket.IPPROTO_IP, SO_ORIGINAL_DST, 16)
            port = struct.unpack_from("!H", raw, 2)[0]
            return socket.inet_ntop(socket.AF_INET, raw[4:8]), port
        raw = conn.getsockopt(socket.IPPROTO_IPV6, SO_ORIGINAL_DST, 28)
        port = struct.unpack_from("!H", raw, 2)[0]
        return socket.inet_ntop(socket.AF_INET6, raw[8:24]), port
    except (OSError, struct.error, ValueError):
        return None


def read_first(conn, port):
    """Istemcinin ilk verisini okur; TLS'te kaydin tamamini (en fazla 16 KB) bekler."""
    conn.settimeout(FIRST_WAIT if port in common.TLS_PORTS else 2.0)
    data = b""
    try:
        data = conn.recv(16384)
        while port in common.TLS_PORTS and data[:1] == b"\x16" and not desync.tls_record_complete(data) and len(data) < 16384:
            more = conn.recv(16384)
            if not more:
                break
            data += more
    except socket.timeout:
        pass
    conn.settimeout(None)
    return data


def keepalive(sock):
    """Karsi taraf sessizce kaybolduysa baglanti ~4 dk'da kapansin."""
    try:
        sock.setsockopt(socket.SOL_SOCKET, socket.SO_KEEPALIVE, 1)
        for name, v in (("TCP_KEEPIDLE", 120), ("TCP_KEEPINTVL", 30), ("TCP_KEEPCNT", 4)):
            if hasattr(socket, name):
                sock.setsockopt(socket.IPPROTO_TCP, getattr(socket, name), v)
    except OSError:
        pass


def dial(dst, family, timeout=CONNECT_TIMEOUT):
    """Hedefe isaretli baglanti. Hat degisirken birkac saniye hic cikis yolu olmaz; o surede reddetmek yerine bekler."""
    end = time.monotonic() + OUTAGE
    while True:
        s = socket.socket(family, socket.SOCK_STREAM)
        try:
            common.mark_socket(s)
            s.settimeout(timeout)
            s.connect(dst)
            return s
        except OSError as e:
            s.close()
            if e.errno != errno.ENETUNREACH or family != socket.AF_INET or time.monotonic() >= end:
                raise
        time.sleep(0.2)


def relay(a, b):
    """Iki soket arasinda veri aktarir; bir taraf kapaninca digerine yazmayi kapatir."""
    peer = {a: b, b: a}
    open_r = {a: True, b: True}
    try:
        while open_r[a] or open_r[b]:
            ready = dns.select_readable([s for s in (a, b) if open_r[s]], IDLE_TIMEOUT)
            if not ready:
                return
            for s in ready:
                data = s.recv(BUF)
                if not data:
                    open_r[s] = False
                    try:
                        peer[s].shutdown(socket.SHUT_WR)
                    except OSError:
                        pass
                    continue
                peer[s].sendall(data)
    except (OSError, ValueError):
        pass


class Proxy(object):
    def __init__(self, port=common.PROXY_PORT):
        self.port = port
        self.method = desync.full_method({})
        self.list_only = True
        self.sites = []
        self.socks = []
        self.running = False
        self.sem = threading.BoundedSemaphore(MAX_CONN)
        self.stats = {"conn": 0, "desync": 0, "fail": 0, "retry": 0}
        self.retry = True               # tutmayan yontemde siradakini dene (elle secilen yontemde kapali)
        self.site_methods = {}          # site -> tutan yontem
        self.resolve4 = lambda host: [] # site -> IPv4 adresleri; motor baglar
        self.v6_rest_until = 0.0

    def configure(self, method, list_only, sites, retry=True):
        self.method = desync.full_method(method)
        self.list_only = list_only
        self.sites = list(sites)
        self.retry = retry
        self.forget()

    def forget(self):
        """Hat degisti: ogrenilenler gecersiz."""
        self.site_methods = {}
        self.v6_rest_until = 0.0

    def plan(self, host):
        """Bu site icin denenecek yontemler; en sonda dokunulmamis istek (None)."""
        first = self.site_methods.get(host, self.method)
        if not self.retry:
            return [first]
        out = [first]
        for m in [self.method] + [desync.full_method(desync.find_profile(p)[2]) for p in desync.RETRY_ORDER]:
            if m not in out and not (m["fake"] and not desync.fake_supported()):
                out.append(m)
        return out[:MAX_ATTEMPTS - 1] + [None]

    def start(self):
        for fam, addr in ((socket.AF_INET, "127.0.0.1"), (socket.AF_INET6, "::1")):
            try:
                s = socket.socket(fam, socket.SOCK_STREAM)
                s.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                if fam == socket.AF_INET6:
                    s.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
                s.bind((addr, self.port))
                s.listen(512)
                self.socks.append(s)
            except OSError as e:
                if fam == socket.AF_INET:
                    raise
                log("IPv6 proxy dinleyicisi açılamadı (%s)", e)
        self.running = True
        for s in self.socks:
            t = threading.Thread(target=self._accept, args=(s,), name="proxy")
            t.daemon = True
            t.start()

    def stop(self):
        self.running = False
        for s in self.socks:
            try:
                s.close()
            except OSError:
                pass
        self.socks = []

    def _accept(self, ls):
        while self.running:
            try:
                conn, _ = ls.accept()
            except OSError:
                if not self.running:
                    return
                continue
            if not self.sem.acquire(False):
                conn.close()
                continue
            t = threading.Thread(target=self._handle, args=(conn,))
            t.daemon = True
            t.start()

    def _handle(self, conn):
        up = None
        try:
            dst = original_dst(conn)
            if dst is None or dst[1] == self.port or firewall.public_ip(dst[0]) is None:
                return          # yonlendirilmemis, kendine donen ya da yerel/ic ag hedefi
            self.stats["conn"] += 1
            family, first = conn.family, None
            try:
                if family == socket.AF_INET6:
                    up = self._dial6(dst)
                    if up is None:
                        first = read_first(conn, dst[1])
                        up, dst, family = self._dial4(first, dst)
                else:
                    up = dial(dst, family)
            except OSError:
                self.stats["fail"] += 1
                return
            up.settimeout(None)
            if first is None:
                first = read_first(conn, dst[1])
            if first:
                host = desync.parse_sni(first)[0] if first[:1] == b"\x16" else None
                if host and (not self.list_only or common.host_in_list(host, self.sites)):
                    self.stats["desync"] += 1
                    up, reply = self._first_exchange(up, first, dst, family, host)
                    if up is None:
                        self.stats["fail"] += 1
                        return
                    conn.settimeout(WRITE_TIMEOUT)
                    conn.sendall(reply)
                else:
                    self._send_first(up, first, dst)
            for s in (conn, up):
                keepalive(s)
                # Karsi taraf okumayi birakirsa sendall sonsuza kadar asili kalmasin
                s.settimeout(WRITE_TIMEOUT)
            relay(conn, up)
        except Exception as e:  # tek baglantinin hatasi servisi durdurmasin
            log("Bağlantı hatası: %s", e)
        finally:
            for s in (conn, up):
                if s is not None:
                    try:
                        s.close()
                    except OSError:
                        pass
            self.sem.release()

    def _dial6(self, dst):
        """IPv6 baglantisi; IPv6 su an disari cikmiyorsa None."""
        if time.monotonic() < self.v6_rest_until:
            return None
        try:
            return dial(dst, socket.AF_INET6, V6_TIMEOUT)
        except OSError:
            if time.monotonic() >= self.v6_rest_until:
                log("IPv6 dışarı çıkmıyor, siteler IPv4'ten açılıyor")
            self.v6_rest_until = time.monotonic() + V6_REST
            return None

    def _dial4(self, first, dst):
        """Ayni sitenin IPv4'une baglanir; (soket, hedef, aile). Baglantiyi biz kabul ettigimiz icin uygulama IPv6'nin
        calismadigini goremez ve IPv4'e kendisi gecemez: bozuk IPv6'da t5.rbxcdn.com gibi siteler hic acilmiyordu."""
        host = (desync.parse_sni(first)[0] if first[:1] == b"\x16" else self._http_host(first)) if first else None
        for ip in self.resolve4(host) if host else []:
            if firewall.public_ip(ip) is None:
                continue
            try:
                return dial((ip, dst[1]), socket.AF_INET), (ip, dst[1]), socket.AF_INET
            except OSError:
                continue
        return dial(dst, socket.AF_INET6), dst, socket.AF_INET6     # yalniz IPv6'da olan site

    def _first_exchange(self, up, hello, dst, family, host):
        """ClientHello'yu yontemlerle dener; (soket, ilk cevap) ya da (None, None). Baglanti kesilirse siradaki yontem
        hemen, cevap gecikirse HEDGE sonra baslar; bekleyen baglantilar acik kalir ve ilk cevap veren kazanir (zayif
        hatta calisan baglanti bosa gitmesin). TLS el sikismasini tekrarlamak zararsizdir: sunucu istek almamistir."""
        plan = self.plan(host)
        pending = {}            # soket -> deneme sirasi
        alert = None            # (soket, cevap): butun denemeler uyari alirsa sunucunun gercek cevabi budur
        launched = 0
        end = time.monotonic() + RACE_LIMIT
        next_at = 0
        won = None
        try:
            while won is None:
                now = time.monotonic()
                if now >= end:
                    break
                if launched < len(plan) and (not pending or now >= next_at):
                    i, m = launched, plan[launched]
                    launched += 1
                    s = up if i == 0 else None
                    try:
                        if s is None:
                            self.stats["retry"] += 1
                            s = dial(dst, family)
                        s.settimeout(WRITE_TIMEOUT)
                        if m is None:
                            s.sendall(hello)
                        else:
                            desync.send_tls(s, hello, m)
                        pending[s] = i
                    except OSError:
                        if s is not None:
                            s.close()
                    next_at = time.monotonic() + HEDGE
                    continue
                if not pending:
                    break
                until = end if launched >= len(plan) else min(end, next_at)
                for s in dns.select_readable(list(pending), max(0, until - now)):
                    i = pending.pop(s)
                    try:
                        s.settimeout(1)
                        reply = s.recv(16384)
                    except OSError:
                        reply = b""
                    # 0x15: TLS uyarisi; sunucu bolunmus istegi kabul etmedi ya da araya girildi
                    if reply and reply[:1] != b"\x15":
                        won = (s, reply, i)
                        break
                    if reply and alert is None:
                        alert = (s, reply)
                    else:
                        s.close()
        finally:
            for s in pending:
                s.close()
        if won is None:
            self.site_methods.pop(host, None)
            log("%s: açılamadı (%d yöntem denendi)", host, launched)
            return alert or (None, None)
        if alert:
            alert[0].close()
        s, reply, i = won
        m = plan[i]
        if m is not None:
            if len(self.site_methods) > 4000:
                self.site_methods = {}
            self.site_methods[host] = m
            if i:
                log("%s: %s ile açıldı (%d. deneme)", host, desync.describe(m), i + 1)
        return s, reply

    def _send_first(self, up, data, dst):
        m = self.method
        if dst[1] == 80:
            host = self._http_host(data)
            if host and (not self.list_only or common.host_in_list(host, self.sites)):
                self.stats["desync"] += 1
                desync.send_http(up, data, m)
                return
        up.sendall(data)

    @staticmethod
    def _http_host(data):
        i = desync.find_host_header(data)
        if i < 0:
            return None
        end = data.find(b"\r\n", i)
        return data[i + 5:end if end > 0 else len(data)].strip().decode("ascii", "ignore").split(":")[0].lower()
