"""DPI atlatma yontemleri: GoodbyeDPI'in Windows'ta WinDivert ile yaptigi hilelerin Linux karsiliklari.

Ilk TLS paketi (ClientHello, icinde site adi = SNI) veya ilk HTTP istegi, DPI kutusunun site adini
okuyamayacagi sekilde gonderilir:
  split    : paketi iki TCP parcasina boler (GoodbyeDPI -f/-e, --frag-by-sni)
  tlsrec   : TLS kaydini SNI'nin ortasindan iki kayda boler (DPI kayit birlestirmiyorsa SNI'yi goremez)
  disorder : ilk parcayi TTL=1 ile yollar; yolda olur, cekirdek normal TTL ile tekrar yollar.
             Sunucu parcalari ters sirada alir (GoodbyeDPI --reverse-frag)
  fake     : ilk parcanin yerine dusuk TTL'li sahte bir ClientHello gider; DPI onu gorur ama sunucuya
             ulasmaz. Tekrar gonderimde gercek veri gider (GoodbyeDPI --set-ttl / sahte paket)
HTTP (80): Host basligi hileleri (GoodbyeDPI -r, -s, -m) ve Host'tan bolme.
"""
import mmap
import os
import socket
import ssl
import struct
import sys
import tempfile
import time

IS_LINUX = sys.platform.startswith("linux")

METHOD_DEFAULTS = {"split": "none", "disorder": False, "fake": False, "fake_ttl": 5, "tlsrec": False,
                   "host_case": True, "host_nospace": False, "host_mix": False, "http_split": True}
SPLIT_CHOICES = ("none", "1", "2", "sni", "midsni")

# (id, ad, yontem, DNS yonlendirme, otomatik taramada var mi)
PROFILES = [
    ("tr-std",     "TR Standart + DNS",        {"tlsrec": True, "split": "sni"},                    True,  True),
    ("tr-rec",     "Sadece TLS kaydı + DNS",   {"tlsrec": True},                                    True,  True),
    ("dis-sni",    "Ters sıra SNI + DNS",      {"disorder": True, "split": "midsni"},               True,  True),
    ("tr-fake",    "Sahte paket TTL 5 + DNS",  {"fake": True, "fake_ttl": 5, "split": "sni"},       True,  True),
    ("tr-dis",     "Ters sıra + DNS",          {"disorder": True, "split": "1"},                    True,  True),
    ("tr-mix",     "Kayıt + ters sıra + DNS",  {"tlsrec": True, "disorder": True, "split": "midsni"}, True, True),
    ("tr-fake3",   "Sahte paket TTL 3 + DNS",  {"fake": True, "fake_ttl": 3, "split": "1"},         True,  True),
    ("tr-split",   "Parçalama + DNS",          {"split": "2"},                                      True,  True),
    ("tr-std-n",   "TR Standart",              {"tlsrec": True, "split": "sni"},                    False, True),
    ("tr-dis-n",   "Ters sıra",                {"disorder": True, "split": "1"},                    False, True),
    ("tr-fake-n",  "Sahte paket TTL 5",        {"fake": True, "fake_ttl": 5, "split": "sni"},       False, True),
    ("fake8",      "Sahte paket TTL 8 + DNS",  {"fake": True, "fake_ttl": 8, "split": "sni"},       True,  False),
    ("dns-only",   "Sadece DNS",               {},                                                  True,  False),
]


# Bir sitede secili yontem tutmazsa siradakiler: birbirine benzemeyenler once. tr-rec kaydi boler ama
# tek TCP parcasinda yollar: TCP parcalarini birlestirip bakan kutulardan gecen odur (Discord'un ses portlarinda olculdu).
RETRY_ORDER = ("tr-rec", "tr-std", "dis-sni", "tr-split", "tr-mix", "tr-fake", "tr-dis")


def full_method(m):
    out = dict(METHOD_DEFAULTS)
    for k, v in (m or {}).items():
        if k in out:
            out[k] = v
    if out["split"] not in SPLIT_CHOICES:
        out["split"] = "none"
    try:
        out["fake_ttl"] = max(1, min(64, int(out["fake_ttl"])))
    except (TypeError, ValueError):
        out["fake_ttl"] = 5
    return out


def find_profile(pid):
    for p in PROFILES:
        if p[0] == pid:
            return p
    return None


def describe(m):
    """Yontemin okunur ozeti (Gelismis sayfasindaki onizleme)."""
    m = full_method(m)
    parts = []
    if m["tlsrec"]:
        parts.append("TLS kaydını site adından böl")
    if m["split"] != "none":
        where = {"1": "1. bayttan", "2": "2. bayttan", "sni": "site adının başından",
                 "midsni": "site adının ortasından"}[m["split"]]
        parts.append("paketi " + where + " parçala")
    if m["fake"]:
        parts.append("önce TTL %d sahte paket" % m["fake_ttl"])
    elif m["disorder"]:
        parts.append("parçaları ters sırada yolla")
    http = [n for k, n in (("host_case", "hoSt"), ("host_nospace", "boşluksuz Host"),
                           ("host_mix", "karışık harf"), ("http_split", "Host'tan böl")) if m[k]]
    if http:
        parts.append("HTTP: " + ", ".join(http))
    return "; ".join(parts) if parts else "paketlere dokunma"


# ---------------------------------------------------------------- ayristirma

def parse_sni(data):
    """ClientHello icindeki site adini ve veri icindeki baslangic konumunu dondurur; yoksa (None, -1)."""
    try:
        if len(data) < 9 or data[0] != 0x16 or data[5] != 0x01:
            return None, -1
        p = 9 + 2 + 32                      # kayit(5) + el sikisma basligi(4) + surum + random
        p += 1 + data[p]                    # session id
        p += 2 + struct.unpack_from("!H", data, p)[0]   # sifre takimlari
        p += 1 + data[p]                    # sikistirma
        ext_end = p + 2 + struct.unpack_from("!H", data, p)[0]
        p += 2
        ext_end = min(ext_end, len(data))
        while p + 4 <= ext_end:
            etype, elen = struct.unpack_from("!HH", data, p)
            p += 4
            if etype == 0 and p + 5 <= ext_end:
                nlen = struct.unpack_from("!H", data, p + 3)[0]
                start = p + 5
                if start + nlen <= len(data):
                    return data[start:start + nlen].decode("ascii", "ignore").lower(), start
                return None, -1
            p += elen
    except (IndexError, struct.error):
        pass
    return None, -1


def tls_record_complete(data):
    """Ilk TLS kaydi tamamen geldi mi (ClientHello birden cok TCP parcasina bolunmus olabilir)."""
    if len(data) < 5:
        return False
    if data[0] != 0x16:
        return True
    return len(data) >= 5 + struct.unpack_from("!H", data, 3)[0]


def split_record(data, cut_abs):
    """Ilk TLS kaydini cut_abs konumundan ikiye boler. (yeni veri, ilk kaydin bittigi konum)."""
    if len(data) < 5 or data[0] != 0x16:
        return data, 0
    length = struct.unpack_from("!H", data, 3)[0]
    cut = cut_abs - 5
    if cut <= 0 or cut >= length or 5 + length > len(data):
        return data, 0
    head = data[0:3]
    payload = data[5:5 + length]
    rec1 = head + struct.pack("!H", cut) + payload[:cut]
    rec2 = head + struct.pack("!H", length - cut) + payload[cut:]
    return rec1 + rec2 + data[5 + length:], len(rec1)


def find_host_header(data):
    """HTTP istegindeki 'Host:' satirinin baslangici; yoksa -1."""
    low = data.lower()
    i = low.find(b"\r\nhost:")
    return -1 if i < 0 else i + 2


# ---------------------------------------------------------------- gonderim

def _ttl_opt(sock):
    if sock.family == socket.AF_INET6:
        return socket.IPPROTO_IPV6, getattr(socket, "IPV6_UNICAST_HOPS", 16)
    return socket.IPPROTO_IP, socket.IP_TTL


def _wait_sent(sock, limit=0.05):
    """Cekirdek kuyruktaki veriyi aga verene kadar kisa bekler (SIOCOUTQNSD); TTL ancak sonra geri alinir."""
    deadline = time.time() + limit
    if IS_LINUX:
        try:
            import fcntl
            while time.time() < deadline:
                left = struct.unpack("i", fcntl.ioctl(sock.fileno(), 0x894B, b"\0\0\0\0"))[0]
                if left <= 0:
                    return
                time.sleep(0.001)
            return
        except (OSError, ImportError):
            pass
    time.sleep(0.003)


def _send_low_ttl(sock, part, ttl):
    level, opt = _ttl_opt(sock)
    old = sock.getsockopt(level, opt)
    sock.setsockopt(level, opt, ttl)
    try:
        sock.sendall(part)
        _wait_sent(sock)
    finally:
        sock.setsockopt(level, opt, old if old > 0 else 64)


_fake_hello = []


def fake_payload(n):
    """n bayt sahte ClientHello (baska bir site adiyla). Bir kez uretilir."""
    if not _fake_hello:
        try:
            ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_CLIENT)
            ctx.check_hostname = False
            ctx.verify_mode = ssl.CERT_NONE
            inc, out = ssl.MemoryBIO(), ssl.MemoryBIO()
            obj = ctx.wrap_bio(inc, out, server_hostname="www.w3.org")
            try:
                obj.do_handshake()
            except ssl.SSLWantReadError:
                pass
            _fake_hello.append(out.read())
        except Exception:
            _fake_hello.append(b"\x16\x03\x01\x02\x00\x01\x00\x01\xfc\x03\x03" + b"\x00" * 600)
    f = _fake_hello[0]
    return (f * (n // len(f) + 1))[:n]


def fake_supported():
    return IS_LINUX and hasattr(os, "sendfile")


def _memfd():
    if hasattr(os, "memfd_create"):
        return os.memfd_create("xrnet")
    d = "/dev/shm" if os.path.isdir("/dev/shm") else None
    fd, path = tempfile.mkstemp(dir=d)
    os.unlink(path)
    return fd


def _send_fake(sock, real, ttl):
    """Sahte veriyi dusuk TTL ile sendfile'la yollar, sonra ayni bellek sayfasina gercek veriyi yazar.

    sendfile sayfalari kopyalamadan TCP kuyruguna baglar; paket yolda olunce cekirdek tekrar
    gonderirken ayni sayfayi okur ve bu kez gercek veriyi yollar. (byedpi'in Linux yontemi)
    """
    n = len(real)
    fd = _memfd()
    mm = None
    level, opt = _ttl_opt(sock)
    old = sock.getsockopt(level, opt)
    try:
        os.ftruncate(fd, n)
        mm = mmap.mmap(fd, n)
        mm[:] = fake_payload(n)
        sock.setsockopt(level, opt, ttl)
        off = 0
        while off < n:
            sent = os.sendfile(sock.fileno(), fd, off, n - off)
            if sent <= 0:
                raise OSError("sendfile 0 bayt")
            off += sent
        _wait_sent(sock)
        mm[:] = real
    finally:
        try:
            sock.setsockopt(level, opt, old if old > 0 else 64)
        except OSError:
            pass
        if mm is not None:
            mm.close()
        os.close(fd)


def _split_pos(kind, data, sni_off, sni_len):
    if kind == "1":
        return 1
    if kind == "2":
        return 2
    if kind == "sni" and sni_off > 0:
        return sni_off
    if kind == "midsni" and sni_off > 0:
        return sni_off + max(1, sni_len // 2)
    return 0


def _send_parts(sock, data, pos, m):
    if pos <= 0 or pos >= len(data):
        sock.sendall(data)
        return
    if m["fake"] and fake_supported():
        _send_fake(sock, data[:pos], m["fake_ttl"])
    elif m["disorder"]:
        _send_low_ttl(sock, data[:pos], 1)
    else:
        sock.sendall(data[:pos])
        _wait_sent(sock, 0.01)
    sock.sendall(data[pos:])


def send_tls(sock, data, m):
    """Ilk TLS verisini yonteme gore gonderir. Soket engelleyici (blocking) olmali."""
    m = full_method(m)
    host, off = parse_sni(data)
    hlen = len(host) if host else 0
    if m["tlsrec"] and off > 0:
        data, _ = split_record(data, off + max(1, hlen // 2))
    pos = _split_pos(m["split"], data, off, hlen)
    _set_nodelay(sock)
    _send_parts(sock, data, pos, m)


def send_http(sock, data, m):
    """Ilk HTTP istegini Host hileleriyle gonderir."""
    m = full_method(m)
    i = find_host_header(data)
    if i < 0:
        sock.sendall(data)
        return
    end = data.find(b"\r\n", i)
    if end < 0:
        end = len(data)
    name = b"hoSt:" if m["host_case"] else data[i:i + 5]
    value = data[i + 5:end]
    if m["host_nospace"]:
        value = value.lstrip(b" \t")
    if m["host_mix"]:
        value = bytes(c ^ 0x20 if (97 <= c <= 122 and k % 2) else c for k, c in enumerate(value))
    data = data[:i] + name + value + data[end:]
    pos = 0
    if m["http_split"]:
        vs = i + 5 + (len(value) - len(value.lstrip(b" \t")))
        pos = vs + max(1, len(value.strip()) // 2)
    _set_nodelay(sock)
    _send_parts(sock, data, pos, m)


def _set_nodelay(sock):
    try:
        sock.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)
    except OSError:
        pass
