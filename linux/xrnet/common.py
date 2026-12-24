"""Ortak parcalar: yollar, ayarlar, log, kucuk yardimcilar. Sadece standart kutuphane; Python 3.6+."""
import collections
import json
import os
import shutil
import socket
import subprocess
import sys
import threading
import time

IS_LINUX = sys.platform.startswith("linux")

# Uygulamanin kendi giden baglantilarini isaretler; guvenlik duvari kurallari bu isaretli trafigi
# yonlendirmez (yoksa proxy kendi kendine baglanip donguye girer).
MARK = 0x5852
PROXY_PORT = 47811
DNS_PORT = 47853
UI_PORT = 47820

_home = os.environ.get("XRNET_HOME")
if _home:
    ETC_DIR = VAR_DIR = _home
    LOG_FILE = os.path.join(_home, "xrnet.log")
elif IS_LINUX:
    ETC_DIR = "/etc/xrnet"
    VAR_DIR = "/var/lib/xrnet"
    LOG_FILE = "/var/log/xrnet.log"
else:  # Windows'ta gelistirme/test
    ETC_DIR = VAR_DIR = os.path.join(os.environ.get("TEMP", "."), "xrnet-dev")
    LOG_FILE = os.path.join(ETC_DIR, "xrnet.log")

CONFIG_FILE = os.path.join(ETC_DIR, "config.json")
STATE_FILE = os.path.join(VAR_DIR, "state.json")
TOKEN_FILE = os.path.join(VAR_DIR, "ui-token")
APP_DIR = os.path.dirname(os.path.abspath(__file__))


def set_home(path):
    """Tum ayar/durum yollarini tek klasore tasir (testler icin)."""
    global ETC_DIR, VAR_DIR, LOG_FILE, CONFIG_FILE, STATE_FILE, TOKEN_FILE
    ETC_DIR = VAR_DIR = path
    LOG_FILE = os.path.join(path, "xrnet.log")
    CONFIG_FILE = os.path.join(path, "config.json")
    STATE_FILE = os.path.join(path, "state.json")
    TOKEN_FILE = os.path.join(path, "ui-token")

CONTROL_HOST = "www.google.com"
# Discord'un ses sunuculari 443 disindaki TLS portlarini da kullanir; saglayici engelli adi orada da kesiyor ve arama
# "RTC baglaniyor"da takiliyordu
TLS_PORTS = (443, 2053, 2083, 2087, 2096, 8443)
WEB_PORTS = (80,) + TLS_PORTS
DEFAULT_SITES = ["discord.com", "discord.gg", "discordapp.com", "discordapp.net",
                 "discord.media", "roblox.com", "rbxcdn.com"]
DEFAULT_TARGETS = ["discord.com", "roblox.com"]

DEFAULT_CONFIG = {
    "mode": "auto",            # auto | profile | custom
    "profile": "tr-std",
    "custom": {"split": "sni", "disorder": False, "fake": False, "fake_ttl": 5, "tlsrec": True,
               "host_case": True, "host_nospace": False, "host_mix": False, "http_split": True},
    "dns": "auto",             # auto | yandex | custom | off
    "dns_custom": "77.88.8.8:1253",
    "quic_block": True,
    "list_only": True,         # sadece listedeki sitelere uygula (oneri: acik)
    "sites": list(DEFAULT_SITES),
    "targets": list(DEFAULT_TARGETS),
    "autostart": True,         # bilgisayar acilinca erisimi otomatik ac
}


def ensure_dirs():
    for d in (ETC_DIR, VAR_DIR):
        try:
            os.makedirs(d, exist_ok=True)
        except OSError:
            pass


def _read_json(path, default):
    try:
        with open(path, "r", encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError):
        return default


def _write_json(path, data, mode=0o644):
    """Yarim yazilmis dosya kalmasin diye gecici dosyaya yazip yerine tasir."""
    ensure_dirs()
    tmp = path + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(data, f, ensure_ascii=False, indent=1)
    try:
        os.chmod(tmp, mode)
    except OSError:
        pass
    os.replace(tmp, path)


class Store(object):
    """config.json (kullanici ayarlari) ve state.json (ogrenilen profil, skorlar) icin kilitli erisim."""

    def __init__(self):
        self.lock = threading.RLock()
        self.config = self._load_config()
        self.state = _read_json(STATE_FILE, {})
        if not isinstance(self.state, dict):
            self.state = {}

    @staticmethod
    def _load_config():
        cfg = json.loads(json.dumps(DEFAULT_CONFIG))
        raw = _read_json(CONFIG_FILE, {})
        if isinstance(raw, dict):
            for k, v in raw.items():
                if k == "custom" and isinstance(v, dict):
                    cfg["custom"].update({ck: cv for ck, cv in v.items() if ck in cfg["custom"]})
                elif k in cfg:
                    cfg[k] = v
        return cfg

    def save_config(self):
        with self.lock:
            _write_json(CONFIG_FILE, self.config)

    def get_state(self, key, default=None):
        with self.lock:
            return self.state.get(key, default)

    def set_state(self, key, value):
        with self.lock:
            self.state[key] = value
            try:
                _write_json(STATE_FILE, self.state, 0o600)
            except OSError as e:
                log("Durum dosyasi yazilamadi: %s", e)


# ---------------------------------------------------------------- log

_log_lines = collections.deque(maxlen=600)
_log_seq = [0]
_log_lock = threading.Lock()


def log(fmt, *args):
    msg = (fmt % args) if args else fmt
    line = time.strftime("%H:%M:%S ") + msg
    with _log_lock:
        _log_seq[0] += 1
        _log_lines.append((_log_seq[0], line))
        try:
            ensure_dirs()
            if os.path.exists(LOG_FILE) and os.path.getsize(LOG_FILE) > 1024 * 1024:
                os.replace(LOG_FILE, LOG_FILE + ".1")
            with open(LOG_FILE, "a", encoding="utf-8") as f:
                f.write(time.strftime("%Y-%m-%d ") + line + "\n")
        except OSError:
            pass
    if os.environ.get("XRNET_DEBUG"):
        sys.stderr.write(line + "\n")


def log_since(seq):
    with _log_lock:
        return [(s, l) for s, l in _log_lines if s > seq]


# ---------------------------------------------------------------- yardimcilar

def run(cmd, input_text=None, timeout=15):
    """Komutu calistirir; (cikis kodu, stdout+stderr). Program yoksa 127 doner, istisna atmaz."""
    try:
        p = subprocess.run(cmd, input=input_text, stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                           universal_newlines=True, timeout=timeout)
        return p.returncode, p.stdout or ""
    except FileNotFoundError:
        return 127, "%s bulunamadi" % cmd[0]
    except subprocess.TimeoutExpired:
        return 124, "%s zaman asimi" % cmd[0]
    except OSError as e:
        return 126, str(e)


def which(name):
    p = shutil.which(name)
    if p:
        return p
    for d in ("/usr/sbin", "/sbin", "/usr/local/sbin", "/usr/bin", "/bin"):
        c = os.path.join(d, name)
        if os.path.isfile(c) and os.access(c, os.X_OK):
            return c
    return None


def mark_socket(sock):
    """Giden baglantiyi isaretler (sadece Linux + root). Isaretlenemezse sessizce gecer."""
    so_mark = getattr(socket, "SO_MARK", 36)
    if IS_LINUX:
        try:
            sock.setsockopt(socket.SOL_SOCKET, so_mark, MARK)
        except OSError:
            pass


def norm_host(h):
    h = (h or "").strip().lower()
    for pre in ("https://", "http://"):
        if h.startswith(pre):
            h = h[len(pre):]
    h = h.split("/")[0].split(":")[0].strip(".")
    return h


def valid_host(h):
    if not h or len(h) > 253 or "." not in h:
        return False
    allowed = set("abcdefghijklmnopqrstuvwxyz0123456789-.")
    return all(c in allowed for c in h) and all(0 < len(p) <= 63 for p in h.split("."))


def parse_hosts(raw, limit=200):
    """Virgul, bosluk veya satirla ayrilmis adresleri temizler, tekrarlari atar."""
    if isinstance(raw, (list, tuple)):
        raw = " ".join(raw)
    out = []
    for part in raw.replace(",", " ").replace(";", " ").split():
        h = norm_host(part)
        if valid_host(h) and h not in out:
            out.append(h)
        if len(out) >= limit:
            break
    return out


def host_in_list(host, domains):
    host = (host or "").lower().rstrip(".")
    for d in domains:
        if host == d or host.endswith("." + d):
            return True
    return False
