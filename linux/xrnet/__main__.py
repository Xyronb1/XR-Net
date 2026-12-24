"""XR Net komut satiri.

  xrnet               arayuzu ac (servis calismiyorsa baslatmayi dener)
  xrnet on | off      erisimi ac / kapat
  xrnet status        durum
  xrnet update        yeni surum varsa indir ve kur
  xrnet daemon        arka plan servisi (root; systemd/OpenRC bunu calistirir)
  xrnet selftest      kendi kendini test et
"""
import argparse
import json
import os
import secrets
import signal
import subprocess
import sys
import threading
import time
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

from . import VERSION, common
from .common import log

EXIT_OK, EXIT_ERR, EXIT_USAGE = 0, 1, 2


def _err(msg):
    sys.stderr.write("xrnet: " + msg + "\n")


# ---------------------------------------------------------------- daemon

def _write_token(token):
    common.ensure_dirs()
    tmp = common.TOKEN_FILE + ".tmp"
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, "w") as f:
        f.write(token)
    if common.IS_LINUX:
        _share_token(tmp)
    os.replace(tmp, common.TOKEN_FILE)


def _keep_token():
    """Onceki belirtec: servis yenilenince acik duran arayuz sayfasi yetkisini kaybetmesin. Yoksa yenisi."""
    for path in (common.TOKEN_FILE, common.TOKEN_FILE + ".eski"):      # .eski: install.sh kenara koyar
        try:
            with open(path) as f:
                token = f.read().strip()
        except OSError:
            continue
        if len(token) == 48 and all(c in "0123456789abcdef" for c in token):
            return token
    return secrets.token_hex(24)


def _share_token(path):
    """Belirteci kurulumda kaydedilen masaustu kullanicilarina okunur yapar (root:grup 0640 + ACL)."""
    import pwd
    users = []
    try:
        with open(os.path.join(common.ETC_DIR, "users")) as f:
            users = [u.strip() for u in f if u.strip()]
    except OSError:
        pass
    first = True
    for u in users:
        try:
            pw = pwd.getpwnam(u)
        except KeyError:
            continue
        if first:
            os.chown(path, 0, pw.pw_gid)
            os.chmod(path, 0o640)
            first = False
        elif common.which("setfacl"):
            common.run(["setfacl", "-m", "u:%s:r" % u, path])


def daemon(args):
    if common.IS_LINUX and os.geteuid() != 0:
        _err("servis root olarak calismali (sudo xrnet daemon)")
        return EXIT_ERR
    from . import dns, engine, firewall, proxy, server, speedtest, updater
    common.ensure_dirs()
    log("XR Net %s servisi başlıyor", VERSION)
    store = common.Store()
    try:
        fw = firewall.detect()
    except firewall.FirewallError as e:
        log("%s", e)
        _err(str(e))
        return EXIT_ERR
    fw.teardown()                     # onceki cokmeden kalan kurallar
    log("Güvenlik duvarı: %s", fw.name)
    px = proxy.Proxy()
    fwd = dns.Forwarder()
    try:
        px.start()
        fwd.start()
    except OSError as e:
        _err("port acilamadi: %s (baska bir XR Net calisiyor olabilir)" % e)
        return EXIT_ERR
    eng = engine.Engine(store, fw, px, fwd)
    upd = updater.Updater(store, eng)
    upd.cleanup()
    token = _keep_token()
    app = server.App(store, eng, speedtest.SpeedTest(), token, upd)
    try:
        srv = server.serve(app)
    except OSError as e:
        _err("arayuz portu acilamadi: %s" % e)
        fw.teardown()
        return EXIT_ERR
    _write_token(token)                # install.sh bu dosyayi gorunce servisin hazir oldugunu anlar
    try:
        os.remove(common.TOKEN_FILE + ".eski")
    except OSError:
        pass

    done = threading.Event()

    def shutdown(*_):
        done.set()

    signal.signal(signal.SIGTERM, shutdown)
    signal.signal(signal.SIGINT, shutdown)
    if hasattr(signal, "SIGHUP"):
        signal.signal(signal.SIGHUP, shutdown)

    resume = upd.resume()                       # guncelleme sirasinda erisim acik miydi
    connect = resume == "on" if resume else store.config.get("autostart", True) and not args.no_autostart
    if connect:
        log("Bağlantı kaldığı yerden sürüyor" if resume else "Açılışta otomatik erişim açık")
    upd.start(connect)
    while not done.wait(1.0):
        pass
    log("Servis kapanıyor")
    eng.stop(quiet=True)
    fw.teardown()
    srv.shutdown()
    px.stop()
    fwd.stop()
    return EXIT_OK


# ---------------------------------------------------------------- istemci

def _read_token():
    try:
        with open(common.TOKEN_FILE) as f:
            return f.read().strip()
    except PermissionError:
        raise RuntimeError("Bu kullanicinin XR Net'e erisim izni yok. Kurulum klasorunde bu kullaniciyla "
                           "tekrar calistir: sh install.sh") from None
    except OSError:
        return None


def api(path, body=None, timeout=4, wait=True):
    """Servise istek atar. Servis yeni aciliyorsa (baglanti reddi ya da yeni belirtec) birkac saniye
    bekleyip belirteci yeniden okuyarak tekrar dener."""
    data = json.dumps(body).encode() if body is not None else None
    for attempt in range(12):
        token = _read_token()
        if not token:
            raise RuntimeError("Servis calismiyor")
        req = Request("http://127.0.0.1:%d%s" % (common.UI_PORT, path), data=data,
                      headers={"X-XRNet-Token": token, "Content-Type": "application/json"})
        try:
            with urlopen(req, timeout=timeout) as r:
                return json.loads(r.read().decode("utf-8"))
        except HTTPError as e:
            if not wait or e.code != 401 or attempt == 11:
                raise
        except URLError as e:
            if not wait or not isinstance(e.reason, ConnectionRefusedError):
                raise
            if attempt == 11:
                raise RuntimeError("Servis yanit vermiyor. Birkac saniye sonra tekrar dene "
                                   "ya da: sudo systemctl restart xrnet") from None
        time.sleep(0.5)


def _daemon_alive():
    try:
        api("/api/state?log=999999999", timeout=2, wait=False)
        return True
    except RuntimeError:
        raise
    except (URLError, OSError, ValueError):
        return False


def _start_service():
    """Servis kapaliysa yetki isteyip baslatir (pkexec penceresi ya da sudo)."""
    from . import service
    kind = service.init_system()
    cmd = {"systemd": ["systemctl", "start", "xrnet"], "openrc": ["rc-service", "xrnet", "start"],
           "runit": ["sv", "up", "xrnet"], "sysv": ["service", "xrnet", "start"]}.get(kind, ["xrnet-daemon"])
    if os.geteuid() == 0:
        pre = []
    elif common.which("pkexec") and (os.environ.get("DISPLAY") or os.environ.get("WAYLAND_DISPLAY")):
        pre = ["pkexec"]
    else:
        pre = ["sudo"]
    if cmd == ["xrnet-daemon"]:
        subprocess.Popen(pre + cmd, start_new_session=True)
        return
    subprocess.call(pre + cmd)


CHROMIUMS = ["chromium", "chromium-browser", "google-chrome", "google-chrome-stable", "brave-browser",
             "brave", "microsoft-edge", "microsoft-edge-stable", "vivaldi", "vivaldi-stable", "opera"]


def _open_window(url):
    """Arayuzu sekmesiz, uygulama gibi bir pencerede acar; olmazsa varsayilan tarayicida."""
    home = os.path.expanduser("~")
    for b in CHROMIUMS:
        path = common.which(b)
        if not path:
            continue
        real = os.path.realpath(path)
        if real.startswith("/snap/") or "/snap/bin/" in path:
            prof = os.path.join(home, "snap", b.split("-")[0], "common", "xrnet-app")
        else:
            prof = os.path.join(home, ".config", "xrnet", "app")
        try:
            os.makedirs(prof, exist_ok=True)
        except OSError:
            pass
        subprocess.Popen([path, "--app=" + url, "--window-size=1075,680", "--class=xrnet",
                          "--user-data-dir=" + prof, "--no-first-run", "--no-default-browser-check"],
                         stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
        return b
    for b in ("firefox", "firefox-esr", "librewolf", "epiphany", "falkon", "midori"):
        path = common.which(b)
        if path:
            subprocess.Popen([path, "--new-window", url] if "fire" in b or "libre" in b else [path, url],
                             stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
            return b
    if common.which("xdg-open"):
        subprocess.Popen(["xdg-open", url], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL,
                         start_new_session=True)
        return "xdg-open"
    print("Tarayicida ac: " + url)
    return None


def open_ui(args):
    try:
        alive = _daemon_alive()
    except RuntimeError as e:
        _err(str(e))
        return EXIT_ERR
    if not alive:
        print("XR Net servisi baslatiliyor...")
        try:
            _start_service()
        except OSError as e:
            _err("servis baslatilamadi: %s" % e)
            return EXIT_ERR
        for _ in range(40):
            time.sleep(0.25)
            try:
                if _daemon_alive():
                    alive = True
                    break
            except RuntimeError as e:
                _err(str(e))
                return EXIT_ERR
        if not alive:
            _err("servis acilmadi. Gunluk: %s (ya da: sudo journalctl -u xrnet)" % common.LOG_FILE)
            return EXIT_ERR
    token = _read_token()
    _open_window("http://127.0.0.1:%d/#t=%s" % (common.UI_PORT, token))
    return EXIT_OK


def cli_onoff(args):
    try:
        st = api("/api/state?log=999999999")
        cur = st["engine"]["state"]
        want = args.cmd == "on"
        if want != (cur in ("on", "working")):
            api("/api/" + ("start" if want else "stop"), {})
        if want:
            for _ in range(60):
                time.sleep(0.5)
                st = api("/api/state?log=999999999")
                if st["engine"]["state"] in ("on", "error") and not st["engine"]["sub"].endswith("…"):
                    break
        return status(args)
    except HTTPError as e:
        _err(_http_message(e))
        return EXIT_ERR
    except (RuntimeError, URLError, OSError) as e:
        _err(str(e))
        return EXIT_ERR


def _http_message(e):
    try:
        return json.loads(e.read().decode("utf-8", "replace")).get("error", str(e))
    except ValueError:
        return str(e)


def update(args):
    """xrnet update: yeni surume bakar, varsa indirip kurar ve servisin yeni surumle acilmasini bekler."""
    try:
        api("/api/update_check", {}, timeout=45)
        u = api("/api/state?log=999999999")["update"]
        if not u["version"]:
            print("XR Net %s guncel." % VERSION)
            return EXIT_OK
        print("Yeni surum %s indiriliyor" % u["version"])
        api("/api/update_install", {})
        for _ in range(360):
            time.sleep(0.5)
            try:
                st = api("/api/state?log=999999999", wait=False)
            except (RuntimeError, URLError, OSError):
                continue                        # servis yenileniyor
            if st["version"] == u["version"]:
                print("XR Net %s kuruldu." % st["version"])
                return EXIT_OK
            if st["update"]["step"] == "failed":
                _err(st["update"]["error"])
                return EXIT_ERR
        _err("Guncelleme zamaninda bitmedi. Gunluk: %s" % common.LOG_FILE)
    except HTTPError as e:
        _err(_http_message(e))
    except (RuntimeError, URLError, OSError) as e:
        _err(str(e))
    return EXIT_ERR


def status(args):
    try:
        st = api("/api/state?log=999999999")
    except (RuntimeError, URLError, OSError) as e:
        _err(str(e))
        return EXIT_ERR
    e = st["engine"]
    print("%s - %s" % (e["status"], e["sub"]))
    if e.get("profile"):
        print("Profil: %s (%s)" % (e["profile"]["name"], e["profile"]["method"]))
    for r in e.get("results", []):
        print("  %s %s %s" % ("+" if r["ok"] else "x", r["host"], "" if r["ok"] else r["detail"]))
    return EXIT_OK if e["state"] != "error" else EXIT_ERR


def cloudflare(args):
    """xrnet cloudflare [ac|kapat|durum]: sistemin DNS'ini Cloudflare yapar ya da eskisine dondurur."""
    what = (args.arg or "durum").lower()
    if what in ("on", "ac", "aç"):
        body = {"on": True}
    elif what in ("off", "kapat", "geri"):
        body = {"on": False}
    elif what in ("status", "durum"):
        body = None
    else:
        _err("kullanim: xrnet cloudflare [ac|kapat|durum]")
        return EXIT_USAGE
    try:
        if body is not None:
            api("/api/sysdns", body, timeout=60)
        d = api("/api/state?log=999999999")["sysdns"]
    except HTTPError as e:
        _err(_http_message(e))
        return EXIT_ERR
    except (RuntimeError, URLError, OSError) as e:
        _err(str(e))
        return EXIT_ERR
    print("Cloudflare DNS: %s" % ("ACIK" if d.get("on") else "KAPALI"))
    print("Kullanilan DNS: %s" % (", ".join(d.get("servers") or []) or "bilinmiyor"))
    if d.get("error"):
        print("Hata: %s" % d["error"])
    return EXIT_OK


def cleanup(args):
    """Kaldirma oncesi: kurallari siler, ag ayarlarini ilk degerlerine dondurur (root)."""
    if common.IS_LINUX and os.geteuid() != 0:
        _err("root gerekli")
        return EXIT_ERR
    from . import firewall, tweaks
    try:
        firewall.detect().teardown()
    except firewall.FirewallError as e:
        _err(str(e))
    tweaks.revert(None)
    from . import sysdns
    try:
        if sysdns.revert():
            print("DNS eski haline dondu.")
    except sysdns.DnsError as e:
        _err(str(e))
    print("Kurallar silindi, ag ayarlari geri alindi.")
    return EXIT_OK


def main(argv=None):
    p = argparse.ArgumentParser(prog="xrnet", description="XR Net %s - tek tusla DPI asma ve ag hizlandirma" % VERSION)
    p.add_argument("cmd", nargs="?", default="ui",
                   choices=["ui", "on", "off", "status", "update", "cloudflare", "daemon", "selftest", "cleanup"],
                   help="yapilacak is (varsayilan: ui)")
    p.add_argument("arg", nargs="?", help="cloudflare icin: ac | kapat | durum")
    p.add_argument("--no-autostart", action="store_true", help="daemon: acilista erisimi otomatik acma")
    p.add_argument("--live", action="store_true", help="selftest: internete cikan testleri de calistir")
    args = p.parse_args(argv)
    try:
        if args.cmd == "daemon":
            return daemon(args)
        if args.cmd in ("on", "off"):
            return cli_onoff(args)
        if args.cmd == "status":
            return status(args)
        if args.cmd == "update":
            return update(args)
        if args.cmd == "cloudflare":
            return cloudflare(args)
        if args.cmd == "cleanup":
            return cleanup(args)
        if args.cmd == "selftest":
            from . import selftest
            return selftest.main(args.live)
        return open_ui(args)
    except KeyboardInterrupt:
        return EXIT_ERR


if __name__ == "__main__":
    sys.exit(main())
