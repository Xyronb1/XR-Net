"""Arayuz sunucusu: sadece 127.0.0.1'de dinler, arayuzu (web/index.html) ve JSON API'yi sunar.

Guvenlik: servis root calistigi icin API'ye yalnizca belirteci (token) bilen istemci erisir; belirtec
dosyasini sadece kurulumdaki masaustu kullanicisi okuyabilir. Host basligi kontrolu DNS rebinding'e,
ozel baslik zorunlulugu da baska sitelerin tarayici uzerinden istek atmasina (CSRF) karsi korur.
"""
import hmac
import json
import os
import threading
from http.server import BaseHTTPRequestHandler, HTTPServer
from socketserver import ThreadingMixIn
from urllib.parse import parse_qs, urlparse

from . import VERSION, common, desync, dns, linemon, service, sysdns, tweaks
from . import updater as update
from .common import log

WEB_DIR = os.path.join(common.APP_DIR, "web")
STATIC = {"/": ("index.html", "text/html; charset=utf-8"),
          "/index.html": ("index.html", "text/html; charset=utf-8"),
          "/logo.png": ("logo.png", "image/png")}
STATIC.update(("/fonts/%s.ttf" % f, ("fonts/%s.ttf" % f, "font/ttf"))
              for f in ("Roboto-Regular", "Roboto-Bold", "RobotoCondensed-Regular", "RobotoCondensed-Bold"))
CSP = ("default-src 'none'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; "
       "img-src 'self' data:; font-src 'self'; connect-src 'self'; frame-ancestors 'none'")


class ThreadingServer(ThreadingMixIn, HTTPServer):
    daemon_threads = True
    allow_reuse_address = True


class App(object):
    """API'nin ihtiyac duydugu her sey."""

    def __init__(self, store, engine, speed, token, updater=None):
        self.store, self.engine, self.speed, self.token = store, engine, speed, token
        self.updater = updater or update.Updater(store, engine)
        self.line = linemon.LineMonitor()
        self._tw_cache = (0, None)
        self._pin_cache = (0, None)
        self._dns_cache = (0, None)
        self.lock = threading.Lock()

    def tweak_status(self, fresh=False):
        import time
        t, v = self._tw_cache
        if fresh or v is None or time.time() - t > 3:
            v = tweaks.status()
            self._tw_cache = (time.time(), v)
        return v

    def pinned(self, fresh=False):
        import time
        t, v = self._pin_cache
        if fresh or v is None or time.time() - t > 5:
            try:
                v = {"on": service.is_enabled(), "kind": service.init_system() if common.IS_LINUX else "test"}
            except Exception as e:
                v = {"on": False, "kind": "?", "error": str(e)}
            self._pin_cache = (time.time(), v)
        return v

    def sysdns_status(self, fresh=False):
        import time
        t, v = self._dns_cache
        if fresh or v is None or time.time() - t > 4:
            try:
                v = sysdns.status() if common.IS_LINUX else {"on": False, "applied": False, "method": None, "servers": []}
            except Exception as e:
                v = {"on": False, "applied": False, "method": None, "servers": [], "error": str(e)[:160]}
            self._dns_cache = (time.time(), v)
        return v

    def state(self, log_seq):
        with self.store.lock:
            cfg = json.loads(json.dumps(self.store.config))
        return {"version": VERSION, "engine": self.engine.snapshot(), "speed": self.speed.snapshot(),
                "line": self.line.snapshot(), "update": self.updater.snapshot(),
                "tweaks": self.tweak_status(), "sysdns": self.sysdns_status(), "config": cfg, "pinned": self.pinned(),
                "profiles": [{"id": p[0], "name": p[1], "desc": desync.describe(p[2]), "dns": p[3]}
                             for p in desync.PROFILES],
                "custom_desc": desync.describe(cfg.get("custom")),
                "fake_supported": desync.fake_supported(),
                "log": [{"seq": s, "line": l} for s, l in common.log_since(log_seq)]}

    # ------------------------------------------------ eylemler

    def act(self, name, body):
        if self.updater.locked and name in ("toggle", "start"):
            return 409, {"error": "Bu güncelleme zorunlu, önce güncelle (xrnet update)"}
        if name == "update_check":
            if not self.updater.check():
                return 502, {"error": "GitHub'a ulaşılamadı"}
        elif name == "update_install":
            if not self.updater.install():
                return 409, {"error": "Kurulacak güncelleme yok"}
        elif name == "toggle":
            self.engine.toggle()
        elif name == "start":
            self.engine.start()
        elif name == "stop":
            self.engine.stop()
        elif name == "config":
            err = self.save_config(body)
            if err:
                return 400, {"error": err}
            if self.engine.state in ("on", "working") and body.get("apply", True):
                self.engine.start()
        elif name == "defaults":
            with self.store.lock:
                keep = self.store.config.get("autostart", True)
                self.store.config = json.loads(json.dumps(common.DEFAULT_CONFIG))
                self.store.config["autostart"] = keep
                self.store.save_config()
            if self.engine.state in ("on", "working"):
                self.engine.start()
        elif name == "tweaks_apply":
            ids = [i for i in body.get("ids", []) if isinstance(i, str)]
            done, skipped = tweaks.apply(set(ids))
            self.tweak_status(True)
            return 200, {"done": done, "skipped": skipped}
        elif name == "tweaks_revert":
            ids = body.get("ids")
            tweaks.revert(set(ids) if isinstance(ids, list) else None)
            self.tweak_status(True)
        elif name == "speed_start":
            self.speed.start()
        elif name == "speed_stop":
            self.speed.stop()
        elif name == "pin":
            try:
                kind = service.set_enabled(bool(body.get("on")))
                log("Başlangıç %s (%s)", "açıldı" if body.get("on") else "kapatıldı", kind)
            except Exception as e:
                return 500, {"error": "Başlangıç ayarı değiştirilemedi: %s" % e}
            self.pinned(True)
        elif name == "sysdns":
            try:
                if body.get("on"):
                    method = sysdns.apply()
                    log("Sistem DNS'i Cloudflare yapıldı (%s)", method)
                else:
                    if sysdns.revert():
                        log("Sistem DNS'i eski haline döndü")
            except sysdns.DnsError as e:
                self.sysdns_status(True)
                return 500, {"error": "DNS değiştirilemedi: %s" % e}
            return 200, {"ok": True, "sysdns": self.sysdns_status(True)}
        elif name == "flush_dns":
            dns.flush_system_cache()
        else:
            return 404, {"error": "bilinmeyen işlem"}
        return 200, {"ok": True}

    def save_config(self, body):
        """Gelen ayarlari dogrular ve kaydeder; hata varsa aciklama dondurur."""
        cfg = body.get("config")
        if not isinstance(cfg, dict):
            return "ayar yok"
        new = {}
        if "mode" in cfg:
            if cfg["mode"] not in ("auto", "profile", "custom"):
                return "geçersiz mod"
            new["mode"] = cfg["mode"]
        if "profile" in cfg:
            if not desync.find_profile(cfg["profile"]):
                return "geçersiz profil"
            new["profile"] = cfg["profile"]
        if "custom" in cfg:
            c = cfg["custom"]
            if not isinstance(c, dict):
                return "geçersiz özel ayar"
            m = desync.full_method(c)
            for k in ("disorder", "fake", "tlsrec", "host_case", "host_nospace", "host_mix", "http_split"):
                m[k] = bool(m[k])
            new["custom"] = m
        if "dns" in cfg:
            if cfg["dns"] not in ("auto", "yandex", "custom", "off"):
                return "geçersiz DNS modu"
            new["dns"] = cfg["dns"]
        if "dns_custom" in cfg:
            v = str(cfg["dns_custom"]).strip()
            if (cfg.get("dns") == "custom" or v) and not dns.parse_upstream(v):
                return "DNS adresi geçersiz (örnek: 77.88.8.8:1253)"
            new["dns_custom"] = v
        for k in ("quic_block", "list_only", "autostart"):
            if k in cfg:
                new[k] = bool(cfg[k])
        if "sites" in cfg:
            s = common.parse_hosts(cfg["sites"], 500)
            if not s:
                return "site listesi boş olamaz"
            new["sites"] = s
        if "targets" in cfg:
            t = common.parse_hosts(cfg["targets"], 6)
            if not t:
                return "en az bir test sitesi gir (örnek: discord.com)"
            new["targets"] = t
        with self.store.lock:
            self.store.config.update(new)
            self.store.save_config()
        log("Ayarlar kaydedildi")
        return None


def make_handler(app, port):
    allowed_hosts = {"127.0.0.1:%d" % port, "localhost:%d" % port}

    class Handler(BaseHTTPRequestHandler):
        server_version = "XRNet"
        sys_version = ""

        def log_message(self, fmt, *args):
            pass

        def _send(self, code, body, ctype="application/json; charset=utf-8"):
            if not isinstance(body, bytes):
                body = json.dumps(body, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", ctype)
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.send_header("X-Content-Type-Options", "nosniff")
            self.send_header("X-Frame-Options", "DENY")
            self.send_header("Content-Security-Policy", CSP)
            self.end_headers()
            self.wfile.write(body)

        def _guard(self, need_token):
            if self.headers.get("Host", "") not in allowed_hosts:
                self._send(403, {"error": "host"})
                return False
            if need_token:
                tok = self.headers.get("X-XRNet-Token", "")
                if not tok or not hmac.compare_digest(tok, app.token):
                    self._send(401, {"error": "yetki yok"})
                    return False
            return True

        def do_GET(self):
            u = urlparse(self.path)
            if u.path in STATIC:
                if not self._guard(False):
                    return
                fname, ctype = STATIC[u.path]
                try:
                    with open(os.path.join(WEB_DIR, fname), "rb") as f:
                        self._send(200, f.read(), ctype)
                except OSError:
                    self._send(404, {"error": "dosya yok"})
                return
            if u.path == "/api/state":
                if not self._guard(True):
                    return
                try:
                    seq = int(parse_qs(u.query).get("log", ["0"])[0])
                except ValueError:
                    seq = 0
                self._send(200, app.state(seq))
                return
            self._send(404, {"error": "yok"})

        def do_POST(self):
            if not self._guard(True):
                return
            u = urlparse(self.path)
            if not u.path.startswith("/api/"):
                self._send(404, {"error": "yok"})
                return
            try:
                n = int(self.headers.get("Content-Length", "0"))
            except ValueError:
                n = 0
            if n > 256 * 1024:
                self._send(413, {"error": "çok büyük"})
                return
            try:
                body = json.loads(self.rfile.read(n).decode("utf-8")) if n else {}
                if not isinstance(body, dict):
                    raise ValueError
            except ValueError:
                self._send(400, {"error": "geçersiz JSON"})
                return
            try:
                with app.lock:
                    code, res = app.act(u.path[5:], body)
            except Exception as e:
                log("API hatasi (%s): %r", u.path, e)
                code, res = 500, {"error": str(e)}
            self._send(code, res)

    return Handler


def serve(app, port=None):
    """Arayuz/API sunucusunu arka planda baslatir (port: test icin, varsayilan UI_PORT)."""
    port = common.UI_PORT if port is None else port
    srv = ThreadingServer(("127.0.0.1", port), make_handler(app, port))
    t = threading.Thread(target=srv.serve_forever, name="ui")
    t.daemon = True
    t.start()
    return srv
