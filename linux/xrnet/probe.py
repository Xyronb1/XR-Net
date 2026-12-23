"""Baglanti testi: sitenin HTTPS el sikismasi, verilen yontemle tamamlaniyor mu?

Uygulama acmaz; sadece TLS el sikismasi yapar (sertifika dogrulamali), 2-3 sn surer. Test kendi
soketinde yontemi dogrudan uygular, yani profilleri denerken guvenlik duvarini degistirmeye gerek yok.
"""
import socket
import ssl
import threading
import time

from . import common, desync, dns

PROBE_TIMEOUT = 2.5


class Result(object):
    def __init__(self, host, ok, detail, ms=0):
        self.host, self.ok, self.detail, self.ms = host, ok, detail, ms

    def to_dict(self):
        return {"host": self.host, "ok": self.ok, "detail": self.detail, "ms": self.ms}


_ctx = []


def _context():
    if not _ctx:
        ctx = ssl.create_default_context()
        if ctx.cert_store_stats().get("x509_ca", 0) == 0:
            # Sertifika deposu bos/bulunamadiysa (cok nadir dagitim) el sikismanin kendisini test et
            ctx.check_hostname = False
            ctx.verify_mode = ssl.CERT_NONE
        _ctx.append(ctx)
    return _ctx[0]


def tls_probe(host, method, upstreams, timeout=PROBE_TIMEOUT):
    """method None ise dokunmadan dener. upstreams None ise sistem DNS'i."""
    t0 = time.time()
    deadline = t0 + timeout
    ips = dns.resolve(host, upstreams, min(1.5, timeout))
    if not ips:
        return Result(host, False, "DNS çözülemedi")
    sock = None
    try:
        sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        common.mark_socket(sock)
        sock.settimeout(max(0.3, deadline - time.time()))
        sock.connect((ips[0], 443))
        sock.setblocking(True)
        inc, out = ssl.MemoryBIO(), ssl.MemoryBIO()
        obj = _context().wrap_bio(inc, out, server_hostname=host)
        try:
            obj.do_handshake()
        except ssl.SSLWantReadError:
            pass
        hello = out.read()
        if method is None:
            sock.sendall(hello)
        else:
            desync.send_tls(sock, hello, method)
        while True:
            left = deadline - time.time()
            if left <= 0:
                return Result(host, False, "zaman asimi")
            sock.settimeout(left)
            data = sock.recv(16384)
            if not data:
                return Result(host, False, "bağlantı kesildi (DPI)")
            inc.write(data)
            try:
                obj.do_handshake()
                return Result(host, True, "açık", int((time.time() - t0) * 1000))
            except ssl.SSLWantReadError:
                pending = out.read()
                if pending:
                    sock.settimeout(max(0.2, deadline - time.time()))
                    sock.sendall(pending)
    except socket.timeout:
        return Result(host, False, "zaman asimi")
    except ssl.SSLError as e:
        # Python 3.7+ SSLCertVerificationError, 3.6 duz SSLError; ikisinde de sebep CERTIFICATE_VERIFY_FAILED
        if "CERTIFICATE_VERIFY_FAILED" in str(e) or getattr(e, "reason", "") == "CERTIFICATE_VERIFY_FAILED":
            return Result(host, False, "sahte sertifika (DNS engeli)")
        return Result(host, False, "TLS hatası: %s" % (e.reason or e))
    except ssl.CertificateError:
        return Result(host, False, "sahte sertifika (DNS engeli)")
    except ConnectionResetError:
        return Result(host, False, "bağlantı sıfırlandı (DPI)")
    except OSError as e:
        return Result(host, False, e.strerror or str(e))
    finally:
        if sock is not None:
            try:
                sock.close()
            except OSError:
                pass


RAW_TARGETS = (("1.1.1.1", 443), ("8.8.8.8", 443), ("77.88.8.8", 443))


def raw_net_up(timeout=3.0):
    """DNS kullanmadan, dogrudan IP'ye TCP ile hat var mi; ilk acilan yeter."""
    done, left, up = threading.Event(), [len(RAW_TARGETS)], []

    def work(dst):
        s = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        try:
            common.mark_socket(s)
            s.settimeout(timeout)
            s.connect(dst)
            up.append(dst)
            done.set()
        except OSError:
            pass
        finally:
            s.close()
            left[0] -= 1
            if left[0] <= 0:
                done.set()

    for dst in RAW_TARGETS:
        t = threading.Thread(target=work, args=(dst,))
        t.daemon = True
        t.start()
    done.wait(timeout + 0.5)
    return bool(up)


def probe_all(hosts, method, upstreams, timeout=PROBE_TIMEOUT, method_for=None):
    """Tum siteleri paralel test eder; sonuclar hosts sirasiyla. Toplam sure ~timeout.

    method_for: siteye ozel yontem veren islev (proxy'nin ogrendikleri); yoksa hepsi method ile denenir.
    """
    results = [None] * len(hosts)

    def work(i, h):
        try:
            results[i] = tls_probe(h, method_for(h) if method_for else method, upstreams, timeout)
        except Exception as e:
            results[i] = Result(h, False, str(e))

    threads = []
    for i, h in enumerate(hosts):
        t = threading.Thread(target=work, args=(i, h))
        t.daemon = True
        t.start()
        threads.append(t)
    end = time.time() + timeout + 2.0
    for t in threads:
        t.join(max(0.0, end - time.time()))
    return [r if r is not None else Result(hosts[i], False, "zaman asimi") for i, r in enumerate(results)]
