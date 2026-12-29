"""Otomatik guncelleme: GitHub'daki yeni surumu bulur, arka planda indirir, dogrular ve kurar.

Yayin bilgisi (update.json) RSA-SHA256 ile imzalidir; imzasi ya da ozeti tutmayan hicbir sey calistirilmaz.
Kurulumu paketin icindeki install.sh yapar; servis dururken olmesin diye servisin disinda baslatilir.

Yayinlanan ilk uc guncelleme ertelenebilir, dorduncusu ciktigi an zorunludur: kurulana kadar erisim acilmaz.
GitHub'a ulasilamiyorsa program normal calisir.
"""
import base64
import hashlib
import json
import os
import re
import shutil
import subprocess
import tarfile
import threading
import time
from urllib.request import Request, urlopen

from . import VERSION, common
from .common import log

BASE_URL = "https://github.com/Xyronb1/XR-Net/releases/"
# Ozel anahtar repoda degil (tools/yayinla.ps1); burada sadece dogrulamaya yarayan acik anahtar durur
PUBLIC_MODULUS = (
    "r/ORm07LK029S3a5dDK3a9mkqA+ITsccW+JUYqkC6EJFPYtwODZCM+3Hx5Ks3q8d5EM/uTQfLVWjwTfrR8GmZh9XCKStd1rI"
    "Ai4bXSvB4fVUQoXQnGZrWzs2FycsLNJizSHfnSQ0HOuhIfhjLp2xoVDKrjmORRqwQD77I6mQXSYK9oH9o+Cqx7sz71PwvD7J"
    "CaiHqbmdLpv6D4s814NruKbJMU3BenE0hwDjgACWurq8DhxFjg0kKeyQISI/DhGfLcyzbzuqjGgPqydz79Uj/ksNolwU9eCi"
    "Cbkvg5OqRtl7GvlklrM/211mJ/PSy/xdvVXXAFOrHBPifrr4eYSwImpXcI93B9izYvHRPMqN3I3dKeVVoW4kDR+Hvj3z+6+s"
    "LQ44stWoKsZ3dyGYmzPlEGCLEFOJhuSYZfciwtDTsDftFEwIZwUSKDQNVeZq9yXscjXzW2Y427x4tPVDanVBFvVHI7GrCr/h"
    "3g7cDxGhPu0gbuqNX93/PrmhZRBL0Pr1"
)
MAX_LATER = 3
FIRST_CHECK, CHECK, EVERY = 8.0, 20.0, 3600.0       # sn: acilistaki kontrol, sonrakiler, kontrol araligi
LOCKED_EVERY = 600.0                                # kilitliyken daha sik bakilir: duzeltilmis surum hemen gorulsun
INSTALL_WAIT = 120.0                                # kurulum bu surede servisi yenilemediyse olmamistir
NONE, AVAILABLE, DOWNLOADING, INSTALLING, FAILED = "none", "available", "downloading", "installing", "failed"
SHA256_PREFIX = bytes.fromhex("3031300d060960864801650304020105000420")   # PKCS#1 v1.5 DigestInfo


class UpdateError(Exception):
    """Kullaniciya gosterilecek hata."""


def verify(data, signature, modulus=None):
    """RSA PKCS#1 v1.5 SHA-256 imzasi (standart kutuphanede RSA yok; dogrulama tek bir us alma)."""
    n = int.from_bytes(base64.b64decode(modulus or PUBLIC_MODULUS), "big")
    size = (n.bit_length() + 7) // 8
    try:
        sig = base64.b64decode(signature, validate=False)
    except ValueError:
        return False
    value = int.from_bytes(sig, "big")
    if len(sig) != size or value >= n:
        return False
    tail = b"\x00" + SHA256_PREFIX + hashlib.sha256(data).digest()
    return pow(value, 65537, n).to_bytes(size, "big") == b"\x00\x01" + b"\xff" * (size - 2 - len(tail)) + tail


def version_tuple(text):
    if not re.match(r"^\d+(\.\d+){1,3}$", text):
        raise ValueError("surum numarasi gecersiz")
    return tuple(int(x) for x in text.split("."))


class Updater(object):
    def __init__(self, store, engine, base=BASE_URL, modulus=None, launch=None):
        self.store, self.engine = store, engine
        self.base, self.modulus = base, modulus
        self.launch = launch or self._launch
        self.folder = os.path.join(common.VAR_DIR, "update")
        self.install_log = os.path.join(os.path.dirname(common.LOG_FILE), "xrnet-update.log")
        self.lock = threading.Lock()
        self.step, self.progress, self.error, self.found = NONE, 0.0, "", None
        self.locked = False             # guncelleme zorunlu: kurulana kadar erisim acilmaz
        self.want_on = False            # kilitlenmeseydi erisim acik olacakti
        self.failed = ""                # bu acilista kurulamayan surum

    # ---------------------------------------------------- arayuze

    def snapshot(self):
        f = self.found or {}
        return {"step": self.step, "progress": round(self.progress, 3), "error": self.error, "locked": self.locked,
                "version": f.get("version"), "tag": f.get("tag"), "notes": f.get("notes", []), "left": max(0, MAX_LATER - f.get("behind", 0))}

    def _apply(self):
        """Kontrolden sonra: zorunlu guncelleme varsa erisimi kapatir, yayindan kaldirildiysa geri acar."""
        connect = False
        with self.lock:
            must = bool(self.found) and self.found["behind"] > MAX_LATER
            self.store.set_state("upd_must", VERSION if must else None)
            if must and not self.locked:
                self.locked = True
                log("Güncelleme zorunlu: %s kurulana kadar erişim kapalı", self.found["version"])
                if self.engine.state != "off":
                    self.want_on = True
                    self.engine.stop()
            elif self.locked and not must:
                self.locked, connect, self.want_on = False, self.want_on, False
        if connect:
            self.engine.start(wait_network=True)

    # ---------------------------------------------------- kontrol

    def check(self, timeout=CHECK):
        """GitHub'a bakar; cevap dogrulandiysa True (yeni surum varsa self.found dolar)."""
        if self.step in (DOWNLOADING, INSTALLING):
            return True
        if not self._refresh(timeout):
            return False
        self.step = NONE if not self.found else FAILED if self.found["version"] == self.failed else AVAILABLE
        self._apply()
        return True

    def _refresh(self, timeout):
        try:
            end = time.monotonic() + timeout
            raw = self._fetch(self.base + "latest/download/update.json", timeout, 1 << 20)
            sig = self._fetch(self.base + "latest/download/update.json.sig", max(1.0, end - time.monotonic()), 1 << 16)
            if not verify(raw, sig, self.modulus):
                raise UpdateError("güncelleme bilgisinin imzası tutmuyor")
            root = json.loads(raw.decode("utf-8"))
            p = root["platforms"]["linux"]
            info = {"tag": root["tag"], "version": p["version"], "file": p["file"], "size": int(p["size"]),
                    "sha256": p["sha256"].lower(), "notes": [str(n) for n in p["notes"]]}
            if (root["format"] != 1 or not re.match(r"^v[0-9.]+$", info["tag"])
                    or not re.match(r"^[A-Za-z0-9._-]+$", info["file"]) or not 0 < info["size"] <= 200 << 20):
                raise UpdateError("güncelleme bilgisi geçersiz")
            newest, mine = version_tuple(info["version"]), version_tuple(VERSION)
            newer = newest > mine
            # Kac guncelleme atlandi: ilk ucu ertelenebilir, dorduncusu yayinlandigi an zorunlu olur
            info["behind"] = max(1, len({v for v in map(version_tuple, p["history"]) if mine < v <= newest}))
        except (OSError, ValueError, KeyError, TypeError, AttributeError, UpdateError) as e:
            log("Güncelleme kontrolü yapılamadı: %s", e)
            return False
        if newer and (self.found or {}).get("version") != info["version"]:
            log("Yeni sürüm var: %s", info["version"])
        self.found = info if newer else None
        return True

    def start(self, connect):
        """Servis acilisi. Zorunlu guncelleme bekliyorsa baglanmadan once bakilir; GitHub'a ulasilamazsa erisim acilir."""
        first = self.store.get_state("upd_must") == VERSION
        if connect and not first:
            self.engine.start(wait_network=True)
        t = threading.Thread(target=self._loop, args=(connect and first,), name="update")
        t.daemon = True
        t.start()

    def _loop(self, connect):
        ok = self.check(FIRST_CHECK)
        if connect:
            if self.locked:
                self.want_on = True
            else:
                self.engine.start(wait_network=True)
        told, wait = None, 30
        while True:
            if ok and self.found and told != (self.found["version"], self.locked):
                told = (self.found["version"], self.locked)
                _notify("XR Net %s çıktı" % self.found["version"],
                        "Güncellemeden erişim açılmayacak. XR Net'i aç." if self.locked else "Güncellemek için XR Net'i aç.")
            time.sleep(wait if not ok else LOCKED_EVERY if self.locked else EVERY)
            if not ok:
                wait = min(wait * 2, 900)
            ok = self.check()

    # ---------------------------------------------------- indirme ve kurulum

    def install(self):
        """En son surumu arka planda indirir, dogrular ve kurar."""
        with self.lock:
            if not self.found or self.step in (DOWNLOADING, INSTALLING):
                return False
            self.step, self.progress, self.error = DOWNLOADING, 0.0, ""
        t = threading.Thread(target=self._install, name="update-install")
        t.daemon = True
        t.start()
        return True

    def _install(self):
        info = self.found
        try:
            self._refresh(CHECK)        # uyari beklerken daha yenisi cikmis olabilir; ulasilamazsa bilinen surum indirilir
            if not self.found:          # yayindan kaldirilmis: kilit varsa acilir
                self.step = NONE
                self._apply()
                return
            info = self.found
            root = self.unpack(self.download(info))
            self.step = INSTALLING
            on = self.engine.state != "off" or self.want_on
            self.store.set_state("resume", "on" if on else "off")
            self.store.set_state("resume_to", info["version"])
            log("%s kuruluyor", info["version"])
            self.launch(root)
            raise UpdateError("Kurulum tamamlanamadı. Ayrıntı: %s" % self.install_log)
        except (OSError, ValueError, tarfile.TarError, UpdateError) as e:
            log("Güncellenemedi: %s", e)
            self.store.set_state("resume", None)
            self._give_up(info["version"], str(e) if isinstance(e, UpdateError) else "İndirilemedi. İnternetini kontrol edip tekrar dene.")

    def _give_up(self, version, error):
        self.failed, self.error, self.step = version, error, FAILED

    def resume(self):
        """Servis guncelleme yuzunden yeniden basladiysa erisimin eski hali ("on"/"off"), degilse None."""
        before, target = self.store.get_state("resume"), self.store.get_state("resume_to")
        self.store.set_state("resume", None)
        self.store.set_state("resume_to", None)
        if before and target and target != VERSION:     # install.sh eski surumu geri koydu
            log("%s kurulamadı, %s geri geldi", target, VERSION)
            self._give_up(target, "%s kurulamadı, eski sürüm geri geldi. Ayrıntı: %s" % (target, self.install_log))
        return before

    def download(self, info):
        shutil.rmtree(self.folder, ignore_errors=True)
        os.makedirs(self.folder, mode=0o700)
        path = os.path.join(self.folder, info["file"])
        url = self.base + "download/" + info["tag"] + "/" + info["file"]
        for attempt in (1, 2, 3):
            try:
                with open(path, "wb") as f:
                    digest = self._fetch(url, 600.0, info["size"], f)
                break
            except OSError as e:
                if attempt == 3:
                    raise
                log("İndirme yarıda kaldı (%s), yeniden deneniyor", e)
                time.sleep(attempt)
        if digest != info["sha256"]:
            os.remove(path)
            raise UpdateError("İnen dosya yayınlananla aynı değil, kurulmadı. Biraz sonra tekrar dene.")
        log("Güncelleme indi ve doğrulandı: %s", info["version"])
        return path

    def unpack(self, path):
        """Paketi acar; paket disina cikan yol ya da baglanti (link) varsa reddeder."""
        with tarfile.open(path, "r:gz") as t:
            members = t.getmembers()
            for m in members:
                parts = m.name.split("/")
                if parts[0] != "xrnet-linux" or ".." in parts or not (m.isfile() or m.isdir()):
                    raise UpdateError("Paketin içeriği beklenmedik, kurulmadı")
            t.extractall(self.folder, members)
        root = os.path.join(self.folder, "xrnet-linux")
        if not os.path.isfile(os.path.join(root, "install.sh")):
            raise UpdateError("Pakette kurulum dosyası yok")
        return root

    def _launch(self, root):
        """install.sh servisi durdurup yenisini baslatir; bu surec o sirada kapanir ve buradan donmez."""
        from . import service
        cmd = ["sh", "-c", 'exec sh "$1/install.sh" --update > "$2" 2>&1', "xrnet-update", root, self.install_log]
        if service.init_system() == "systemd":
            # Servisin alt sureci olsaydi 'systemctl stop' kurulumu da oldururdu
            code, out = common.run(["systemd-run", "--unit=xrnet-update-%d" % time.time()] + cmd)
            if code != 0:
                raise UpdateError("Kurulum başlatılamadı: " + out.strip()[-200:])
        else:
            subprocess.Popen(cmd, stdin=subprocess.DEVNULL, start_new_session=True, close_fds=True, cwd="/")
        time.sleep(INSTALL_WAIT)

    def cleanup(self):
        """Yeni surumun ilk acilisi: inen paketi siler."""
        shutil.rmtree(self.folder, ignore_errors=True)

    def _fetch(self, url, timeout, limit, out=None):
        """out yoksa icerigi (en fazla limit bayt) dondurur; varsa tam limit bayt yazar ve SHA-256 ozetini dondurur."""
        end = time.monotonic() + timeout
        digest, chunks, total = hashlib.sha256(), [], 0
        with urlopen(Request(url, headers={"User-Agent": "XRNet"}), timeout=min(timeout, 20.0)) as r:
            while True:
                part = r.read(32768)
                if not part:
                    break
                total += len(part)
                if total > limit:
                    raise UpdateError("Gelen dosya beklenenden büyük")
                if time.monotonic() > end:
                    raise OSError("zaman aşımı")
                if out is None:
                    chunks.append(part)
                else:
                    out.write(part)
                    digest.update(part)
                    self.progress = total / limit
        if out is None:
            return b"".join(chunks)
        if total != limit:
            raise OSError("dosya eksik geldi")
        return digest.hexdigest()


def _notify(title, text):
    """Masaustu bildirimi: servis root oldugu icin kullanicinin oturumuna gonderilir. Olmazsa sessizce gecer."""
    if not common.IS_LINUX or not common.which("notify-send") or not common.which("su"):
        return
    import pwd
    try:
        with open(os.path.join(common.ETC_DIR, "users")) as f:
            users = [u.strip() for u in f if u.strip()]
    except OSError:
        return
    for user in users:
        try:
            uid = pwd.getpwnam(user).pw_uid
        except KeyError:
            continue
        bus = "/run/user/%d/bus" % uid
        if os.path.exists(bus):
            common.run(["su", user, "-s", "/bin/sh", "-c", 'DBUS_SESSION_BUS_ADDRESS="unix:path=$0" exec notify-send -i xrnet "$1" "$2"',
                        bus, title, text], timeout=5)
