"""Hiz testi: Cloudflare (speed.cloudflare.com) uzerinden ping, indirme, yukleme. Windows surumuyle ayni kaynak."""
import http.client
import os
import ssl
import threading
import time

from .common import log

HOST = "speed.cloudflare.com"
STREAMS = 4
PHASE_SECONDS = 8.0


class SpeedTest(object):
    def __init__(self):
        self.lock = threading.Lock()
        self.running = False
        self.phase = "idle"          # idle | ping | down | up | done | error
        self.ping = None
        self.down = None
        self.up = None
        self.live = 0.0              # anlik Mbps (gosterge)
        self.error = ""
        self.cancel = False

    def snapshot(self):
        with self.lock:
            return {"running": self.running, "phase": self.phase, "ping": self.ping, "down": self.down,
                    "up": self.up, "live": round(self.live, 2), "error": self.error}

    def start(self):
        with self.lock:
            if self.running:
                return False
            self.running, self.cancel = True, False
            self.phase, self.ping, self.down, self.up, self.live, self.error = "ping", None, None, None, 0.0, ""
        t = threading.Thread(target=self._run, name="speedtest")
        t.daemon = True
        t.start()
        return True

    def stop(self):
        self.cancel = True

    def _conn(self):
        return http.client.HTTPSConnection(HOST, timeout=10, context=ssl.create_default_context())

    def _run(self):
        try:
            self._ping()
            self._transfer("down")
            self._transfer("up")
            with self.lock:
                self.phase, self.live = "done", 0.0
            log("Hız testi: ping %s ms, indirme %.1f Mbps, yükleme %.1f Mbps",
                self.ping, self.down or 0, self.up or 0)
        except Exception as e:
            with self.lock:
                self.phase, self.error, self.live = "error", "Test yapılamadı: %s" % e, 0.0
            log("Hız testi hatası: %s", e)
        finally:
            with self.lock:
                self.running = False

    def _ping(self):
        c = self._conn()
        try:
            c.request("GET", "/__down?bytes=0")
            c.getresponse().read()           # ilk istek TLS kurulumunu da icerir; sayma
            times = []
            for _ in range(6):
                if self.cancel:
                    raise RuntimeError("iptal")
                t0 = time.time()
                c.request("GET", "/__down?bytes=0")
                c.getresponse().read()
                times.append((time.time() - t0) * 1000)
            times.sort()
            with self.lock:
                self.ping = int(round(times[len(times) // 2]))
        finally:
            c.close()

    def _transfer(self, kind):
        with self.lock:
            self.phase, self.live = kind, 0.0
        total = [0]
        tl = threading.Lock()
        stop_at = time.time() + PHASE_SECONDS
        errors = []

        def down_worker():
            c = self._conn()
            try:
                while time.time() < stop_at and not self.cancel:
                    c.request("GET", "/__down?bytes=25000000")
                    r = c.getresponse()
                    while time.time() < stop_at and not self.cancel:
                        chunk = r.read(65536)
                        if not chunk:
                            break
                        with tl:
                            total[0] += len(chunk)
                    else:
                        return
            except Exception as e:
                errors.append(e)
            finally:
                c.close()

        def up_worker():
            blob = os.urandom(256 * 1024)
            c = self._conn()
            try:
                while time.time() < stop_at and not self.cancel:
                    c.putrequest("POST", "/__up")
                    c.putheader("Content-Type", "application/octet-stream")
                    c.putheader("Content-Length", str(len(blob) * 16))
                    c.endheaders()
                    for _ in range(16):
                        if time.time() >= stop_at or self.cancel:
                            return
                        c.send(blob)
                        with tl:
                            total[0] += len(blob)
                    c.getresponse().read()
            except Exception as e:
                errors.append(e)
            finally:
                c.close()

        workers = [threading.Thread(target=down_worker if kind == "down" else up_worker) for _ in range(STREAMS)]
        t0 = time.time()
        for w in workers:
            w.daemon = True
            w.start()
        samples = []       # (zaman, toplam) son ~1 sn'lik kayan pencere
        warm = 1.0         # ilk 1 sn (TCP isinmasi) ortalamaya katilmaz
        warm_bytes = None
        while any(w.is_alive() for w in workers) and time.time() < stop_at + 1:
            time.sleep(0.1)
            now = time.time()
            with tl:
                b = total[0]
            samples.append((now, b))
            while len(samples) > 2 and now - samples[0][0] > 1.0:
                samples.pop(0)
            if len(samples) >= 2 and now > samples[0][0]:
                mbps = (b - samples[0][1]) * 8 / (now - samples[0][0]) / 1e6
                with self.lock:
                    self.live = mbps
            if warm_bytes is None and now - t0 >= warm:
                warm_bytes = (now, b)
        if self.cancel:
            raise RuntimeError("iptal")
        end = time.time()
        with tl:
            b = total[0]
        if b == 0 and errors:
            raise errors[0]
        if warm_bytes and end > warm_bytes[0]:
            mbps = (b - warm_bytes[1]) * 8 / (end - warm_bytes[0]) / 1e6
        else:
            mbps = b * 8 / max(0.001, end - t0) / 1e6
        with self.lock:
            if kind == "down":
                self.down = round(mbps, 1)
            else:
                self.up = round(mbps, 1)
