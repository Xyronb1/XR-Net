"""Hat olcumu: arayuz acikken saniyede bir gercek ping. Son bir dakikanin gecikmesi ve kaybi gosterilir."""
import os
import socket
import struct
import threading
import time

TARGETS = ("1.1.1.1", "8.8.8.8")
KEEP = 60               # saklanan olcum
IDLE = 6                # arayuz bu kadar saniye bakmazsa olcum durur
TIMEOUT = 1.0


def _checksum(data):
    if len(data) % 2:
        data += b"\0"
    s = sum(struct.unpack("!%dH" % (len(data) // 2), data))
    s = (s >> 16) + (s & 0xFFFF)
    return ~(s + (s >> 16)) & 0xFFFF


def echo_request(ident, seq):
    head = struct.pack("!BBHHH", 8, 0, 0, ident, seq)
    body = b"xrnet-hat-olcumu"
    return struct.pack("!BBHHH", 8, 0, _checksum(head + body), ident, seq) + body


def is_reply(packet, raw, ident, seq):
    """Bizim sorumuzun cevabi mi. raw sokette IP basligi da gelir; dgram sokette kimligi cekirdek degistirir."""
    if raw:
        if len(packet) < 20:
            return False
        packet = packet[(packet[0] & 15) * 4:]
    if len(packet) < 8:
        return False
    kind, _code, _sum, got_id, got_seq = struct.unpack("!BBHHH", packet[:8])
    return kind == 0 and got_seq == seq and (not raw or got_id == ident)


def ping(host, seq, timeout=TIMEOUT):
    """Gecikme (ms); cevap gelmezse None. Ping sokedi acilamiyorsa OSError."""
    ident = os.getpid() & 0xFFFF
    try:
        s, raw = socket.socket(socket.AF_INET, socket.SOCK_DGRAM, socket.IPPROTO_ICMP), False
    except OSError:
        s, raw = socket.socket(socket.AF_INET, socket.SOCK_RAW, socket.IPPROTO_ICMP), True
    try:
        start = time.monotonic()
        try:
            s.sendto(echo_request(ident, seq), (host, 0))
            while True:
                left = start + timeout - time.monotonic()
                if left <= 0:
                    return None
                s.settimeout(left)
                packet, addr = s.recvfrom(2048)
                if addr[0] == host and is_reply(packet, raw, ident, seq):
                    return (time.monotonic() - start) * 1000
        except OSError:         # zaman asimi ya da hat yok: ikisi de cevapsiz
            return None
    finally:
        s.close()


class LineMonitor(object):
    def __init__(self, probe=ping):
        self.probe = probe
        self.lock = threading.Lock()
        self.samples = []       # ms ya da None (kayip)
        self.seq = 0
        self.usable = None      # None: henuz belli degil, False: bu hatta ping olculemiyor
        self.seen = 0
        self.running = False

    def snapshot(self):
        """Arayuz her sordugunda cagirir; olcumu de uyanik tutar."""
        with self.lock:
            self.seen = time.monotonic()
            if not self.running and self.usable is not False:
                self.running = True
                t = threading.Thread(target=self._loop)
                t.daemon = True
                t.start()
            return {"seq": self.seq, "usable": self.usable, "samples": [None if v is None else round(v, 1) for v in self.samples]}

    def _loop(self):
        target, misses = 0, 0
        while True:
            start = time.monotonic()
            with self.lock:
                if start - self.seen > IDLE:
                    self.running, self.samples = False, []
                    return
            try:
                ms = self.probe(TARGETS[target], self.seq & 0xFFFF)
            except OSError:
                with self.lock:
                    self.usable, self.running = False, False
                return
            with self.lock:
                if ms is None and not self.usable:
                    # Hic cevap gelmediyse bu kayip degil: bazi aglar ping'i toptan kapatir
                    misses += 1
                    target = misses // 3 % len(TARGETS)
                else:
                    self.usable = True
                    self.seq += 1
                    self.samples = (self.samples + [ms])[-KEEP:]
            time.sleep(max(0.05, 1.0 - (time.monotonic() - start)))
