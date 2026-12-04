"""Seffaf TCP proxy: guvenlik duvarinin yonlendirdigi 80/443 baglantilarini karsilar.

Asil hedefi SO_ORIGINAL_DST ile ogrenir, ayni hedefe isaretli (MARK) bir baglanti acar, ilk paketi
(ClientHello / HTTP istegi) secili yontemle gonderir, sonra iki yonu oldugu gibi aktarir.
"""
import select
import socket
import struct
import threading

from . import common, desync, firewall
from .common import log

SO_ORIGINAL_DST = 80
FIRST_WAIT = 0.4         # ilk paketin tamamini bekleme suresi (sn)
CONNECT_TIMEOUT = 8
MAX_CONN = 1500
BUF = 65536
WRITE_TIMEOUT = 120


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
    conn.settimeout(FIRST_WAIT if port == 443 else 2.0)
    data = b""
    try:
        data = conn.recv(16384)
        while port == 443 and data and not desync.tls_record_complete(data) and len(data) < 16384:
            more = conn.recv(16384)
            if not more:
                break
            data += more
    except socket.timeout:
        pass
    conn.settimeout(None)
    return data


def _wait_readable(socks, timeout):
    """Okunabilir soketler; poll() 1024 dosya tanimlayici sinirina takilmaz (select'te sinir var)."""
    if hasattr(select, "poll"):
        p = select.poll()
        by_fd = {}
        for s in socks:
            p.register(s.fileno(), select.POLLIN | select.POLLPRI)
            by_fd[s.fileno()] = s
        return [by_fd[fd] for fd, _ in p.poll(timeout * 1000)]
    r, _, x = select.select(socks, [], socks, timeout)
    return list(set(r) | set(x))


def relay(a, b):
    """Iki soket arasinda veri aktarir; bir taraf kapaninca digerine yazmayi kapatir."""
    peer = {a: b, b: a}
    open_r = {a: True, b: True}
    try:
        while open_r[a] or open_r[b]:
            ready = _wait_readable([s for s in (a, b) if open_r[s]], 300)
            if not ready:
                return          # 5 dk sessiz baglanti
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
        self.stats = {"conn": 0, "desync": 0, "fail": 0}

    def configure(self, method, list_only, sites):
        self.method = desync.full_method(method)
        self.list_only = list_only
        self.sites = list(sites)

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
            up = socket.socket(conn.family, socket.SOCK_STREAM)
            common.mark_socket(up)
            up.settimeout(CONNECT_TIMEOUT)
            try:
                up.connect(dst)
            except OSError:
                self.stats["fail"] += 1
                return
            up.settimeout(None)
            first = read_first(conn, dst[1])
            if first:
                self._send_first(up, first, dst)
            # Karsi taraf okumayi birakirsa sendall sonsuza kadar asili kalmasin
            conn.settimeout(WRITE_TIMEOUT)
            up.settimeout(WRITE_TIMEOUT)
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

    def _send_first(self, up, data, dst):
        m = self.method
        if dst[1] == 443 or data[:1] == b"\x16":
            host, _ = desync.parse_sni(data)
            if host and (not self.list_only or common.host_in_list(host, self.sites)):
                self.stats["desync"] += 1
                desync.send_tls(up, data, m)
                return
        elif dst[1] == 80:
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
