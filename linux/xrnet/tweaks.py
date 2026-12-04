"""Ag hizlandirma: Linux cekirdek (sysctl) ayarlari.

Her ayarin ilk degeri uygulamadan once yedeklenir (/var/lib/xrnet/tweaks-backup.json); "Geri al"
yedegi geri yazar ve kalici dosyalari siler. Kalicilik: /etc/sysctl.d/99-xrnet.conf
(+ BBR icin /etc/modules-load.d/xrnet.conf, Wi-Fi icin NetworkManager ayari).
"""
import glob
import json
import os
import threading

from . import common
from .common import log, run, which

SYSCTL_DIR = os.environ.get("XRNET_SYSCTL", "/proc/sys")
CONF_FILE = os.path.join(common.ETC_DIR if os.environ.get("XRNET_HOME") else "/etc", "sysctl.d", "99-xrnet.conf")
MODULES_FILE = "/etc/modules-load.d/xrnet.conf"
NM_FILE = "/etc/NetworkManager/conf.d/99-xrnet-wifi.conf"
BACKUP_FILE = os.path.join(common.VAR_DIR, "tweaks-backup.json")
APPLIED_FILE = os.path.join(common.VAR_DIR, "tweaks-applied.json")

_lock = threading.Lock()


def _path(key):
    return os.path.join(SYSCTL_DIR, key.replace(".", "/"))


def read_sysctl(key):
    try:
        with open(_path(key)) as f:
            return " ".join(f.read().split())
    except OSError:
        return None


def write_sysctl(key, value):
    try:
        with open(_path(key), "w") as f:
            f.write(str(value))
        return True
    except OSError as e:
        log("sysctl %s yazılamadı: %s", key, e)
        return False


def _nums(v):
    try:
        return [int(x) for x in str(v).split()]
    except ValueError:
        return None


def at_least(cur, want):
    a, b = _nums(cur), _nums(want)
    return a is not None and b is not None and len(a) == len(b) and all(x >= y for x, y in zip(a, b))


def at_most(cur, want):
    a, b = _nums(cur), _nums(want)
    return a is not None and b is not None and len(a) == len(b) and all(x <= y for x, y in zip(a, b))


def wide_range(cur, want):
    """Port araligi istenenden genis ya da esitse tamam (baslangic kucuk, bitis buyuk)."""
    a, b = _nums(cur), _nums(want)
    return a is not None and b is not None and len(a) == len(b) == 2 and a[0] <= b[0] and a[1] >= b[1]


def equal(cur, want):
    return cur is not None and str(cur).strip() == str(want).strip()


class Tweak(object):
    def __init__(self, tid, title, desc, values, check=equal):
        self.id, self.title, self.desc = tid, title, desc
        self.values = values            # [(anahtar, istenen)]
        self.check = check

    def supported(self):
        return all(read_sysctl(k) is not None for k, _ in self.values)

    def is_applied(self):
        return self.supported() and all(self.check(read_sysctl(k), v) for k, v in self.values)

    def apply(self, backup):
        ok = True
        for k, v in self.values:
            cur = read_sysctl(k)
            if cur is None:
                ok = False
                continue
            if self.check(cur, v):
                continue
            backup.setdefault(k, cur)
            if self.check is at_least:   # sadece buyut: hangi eleman zaten buyukse onu koru
                a, b = _nums(cur), _nums(v)
                v = " ".join(str(max(x, y)) for x, y in zip(a, b))
            ok = write_sysctl(k, v) and ok
        return ok

    def persist_lines(self):
        out = []
        for k, v in self.values:
            cur = read_sysctl(k)
            out.append("%s = %s" % (k, cur if cur is not None else v))
        return out


class BbrTweak(Tweak):
    def supported(self):
        if read_sysctl("net.ipv4.tcp_congestion_control") is None:
            return False
        avail = read_sysctl("net.ipv4.tcp_available_congestion_control") or ""
        if "bbr" in avail.split():
            return True
        return os.path.isdir("/lib/modules") and bool(
            glob.glob("/lib/modules/%s/kernel/net/ipv4/tcp_bbr.ko*" % os.uname().release)) if hasattr(os, "uname") else False

    def apply(self, backup):
        avail = read_sysctl("net.ipv4.tcp_available_congestion_control") or ""
        if "bbr" not in avail.split() and which("modprobe"):
            run(["modprobe", "tcp_bbr"])
        if "bbr" not in (read_sysctl("net.ipv4.tcp_available_congestion_control") or "").split():
            log("BBR bu çekirdekte yok, atlandı")
            return False
        ok = Tweak.apply(self, backup)
        if ok and os.path.isdir("/etc/modules-load.d"):
            try:
                with open(MODULES_FILE, "w") as f:
                    f.write("# XR Net\ntcp_bbr\n")
            except OSError:
                pass
        return ok


class WifiTweak(Tweak):
    """Wi-Fi guc tasarrufu: kartin uyuklamasi ping'i 100-200 ms zipllatabilir."""

    def __init__(self):
        Tweak.__init__(self, "wifi", "Wi-Fi güç tasarrufu kapalı",
                       "Kablosuz kart uyuklamaz; ping dalgalanması ve kopma azalır (dizüstünde pil biraz fazla gider).", [])

    @staticmethod
    def _ifaces():
        return [os.path.basename(os.path.dirname(p)) for p in glob.glob("/sys/class/net/*/wireless")]

    def supported(self):
        return bool(self._ifaces()) and (os.path.isdir("/etc/NetworkManager") or which("iw") is not None)

    def is_applied(self):
        return os.path.exists(NM_FILE)

    def apply(self, backup):
        ok = False
        if os.path.isdir("/etc/NetworkManager"):
            try:
                os.makedirs(os.path.dirname(NM_FILE), exist_ok=True)
                with open(NM_FILE, "w") as f:
                    f.write("# XR Net\n[connection]\nwifi.powersave = 2\n")
                ok = True
            except OSError as e:
                log("NetworkManager ayarı yazılamadı: %s", e)
        if which("iw"):
            for i in self._ifaces():
                code, _ = run(["iw", "dev", i, "set", "power_save", "off"])
                ok = ok or code == 0
        return ok

    def revert(self):
        if os.path.exists(NM_FILE):
            os.remove(NM_FILE)
        if which("iw"):
            for i in self._ifaces():
                run(["iw", "dev", i, "set", "power_save", "on"])

    def persist_lines(self):
        return []


# Linux icin en etkili 35 genel ag ayari, etkisine gore sirali.
ALL = [
    # --- Tikaniklik kontrolu ve tamponlar: en buyuk etki ---
    BbrTweak("bbr", "BBR tıkanıklık kontrolü",
             "Google'ın BBR algoritması: kayıplı ve yoğun hatlarda indirme hızı artar, gecikme düşer.",
             [("net.ipv4.tcp_congestion_control", "bbr")]),
    Tweak("fq", "fq paket zamanlayıcı",
          "Paketler eşit aralıkla gönderilir; BBR ile en iyi sonucu verir (yeni bağlantılarda / yeniden başlatınca).",
          [("net.core.default_qdisc", "fq")]),
    Tweak("rmem_max", "En büyük alma tamponu: 16 MB",
          "Uygulamalar 16 MB'a kadar alma tamponu açabilir; hızlı hatlarda indirme tavan yapar.",
          [("net.core.rmem_max", "16777216")], at_least),
    Tweak("wmem_max", "En büyük gönderme tamponu: 16 MB",
          "Uygulamalar 16 MB'a kadar gönderme tamponu açabilir; yükleme hızı artar.",
          [("net.core.wmem_max", "16777216")], at_least),
    Tweak("tcp_rmem", "TCP alma penceresi: 16 MB'a kadar",
          "TCP alma penceresi hatta göre 16 MB'a kadar büyür; uzak sunuculardan indirme hızlanır.",
          [("net.ipv4.tcp_rmem", "4096 131072 16777216")], at_least),
    Tweak("tcp_wmem", "TCP gönderme penceresi: 16 MB'a kadar",
          "TCP gönderme penceresi 16 MB'a kadar büyür; yükleme ve yayın akıcı olur.",
          [("net.ipv4.tcp_wmem", "4096 65536 16777216")], at_least),
    WifiTweak(),
    Tweak("slowstart", "Boştan sonra yavaş başlama kapalı",
          "Bir süre boş kalan bağlantı hızını sıfırdan toplamaz; oyun ve yayında takılma azalır.",
          [("net.ipv4.tcp_slow_start_after_idle", "0")]),
    Tweak("fastopen", "TCP Fast Open",
          "Tanıdık sunuculara bağlanırken veri ilk pakette gider; sayfa açılışı bir tur hızlanır.",
          [("net.ipv4.tcp_fastopen", "3")]),
    Tweak("lowat", "Düşük gecikmeli gönderim kuyruğu",
          "Gönderilmeyi bekleyen veri sınırlanır; yükleme yaparken bile ping düşük kalır.",
          [("net.ipv4.tcp_notsent_lowat", "131072")], at_most),
    Tweak("mtu", "MTU yoklama",
          "Paket boyutu sorunu olan hatlarda (PPPoE, VPN) bağlantının takılmasını önler.",
          [("net.ipv4.tcp_mtu_probing", "1")], at_least),
    Tweak("backlog", "Ağ kartı kuyruğu: 16384",
          "Yoğun indirmede kart kuyruğu taşmaz, paket düşmez.",
          [("net.core.netdev_max_backlog", "16384")], at_least),
    Tweak("sockbuf", "Varsayılan soket tamponu: 256 KB",
          "Kendi tampon boyutunu seçmeyen uygulamalar (oyun, sesli sohbet) daha büyük tamponla başlar.",
          [("net.core.rmem_default", "262144"), ("net.core.wmem_default", "262144")], at_least),
    Tweak("udpbuf", "UDP en küçük tampon: 16 KB",
          "Yoğun anda UDP (oyun, QUIC, görüntülü arama) paketleri düşmez.",
          [("net.ipv4.udp_rmem_min", "16384"), ("net.ipv4.udp_wmem_min", "16384")], at_least),
    Tweak("budget", "Paket işleme bütçesi: 600",
          "Çekirdek her turda daha çok paket işler; yüksek hızda paket kaybı azalır.",
          [("net.core.netdev_budget", "600")], at_least),
    Tweak("budgetus", "Paket işleme süresi: 8 ms",
          "Paket işleme turuna daha uzun süre tanınır; yoğun trafikte kuyruk birikmez.",
          [("net.core.netdev_budget_usecs", "8000")], at_least),

    # --- TCP davranisi ---
    Tweak("wscale", "TCP pencere ölçekleme",
          "64 KB'tan büyük TCP pencerelerine izin verilir; hızlı hatlar için şart.",
          [("net.ipv4.tcp_window_scaling", "1")]),
    Tweak("sack", "Seçici onay (SACK)",
          "Kayıpta sadece eksik paket tekrar gelir, tüm pencere değil.",
          [("net.ipv4.tcp_sack", "1")]),
    Tweak("dsack", "Çift paket bildirimi (D-SACK)",
          "Gereksiz tekrar gönderimler fark edilir; hız boşuna düşürülmez.",
          [("net.ipv4.tcp_dsack", "1")]),
    Tweak("tstamp", "TCP zaman damgaları",
          "Gecikme daha doğru ölçülür; hızlı hatlarda eski paket karışması önlenir.",
          [("net.ipv4.tcp_timestamps", "1")]),
    Tweak("autorcv", "Alma tamponu otomatik ayarı",
          "Çekirdek alma tamponunu her bağlantı için hatta göre büyütür.",
          [("net.ipv4.tcp_moderate_rcvbuf", "1")]),
    Tweak("somaxconn", "Bağlantı kuyruğu: 8192",
          "Yerelde çalışan sunucular ve uygulamalar yoğunlukta bağlantı reddetmez.",
          [("net.core.somaxconn", "8192")], at_least),
    Tweak("synbacklog", "SYN kuyruğu: 8192",
          "Aynı anda açılan çok sayıda bağlantı (tarayıcı, torrent) beklemeden kurulur.",
          [("net.ipv4.tcp_max_syn_backlog", "8192")], at_least),
    Tweak("ports", "Port havuzu: 55 bin port",
          "Giden bağlantılar için 10240-65535 arası kullanılır; çok bağlantılı işlerde port tükenmez.",
          [("net.ipv4.ip_local_port_range", "10240 65535")], wide_range),
    Tweak("twreuse", "TIME_WAIT portlarını yeniden kullan",
          "Kapanmayı bekleyen bağlantıların portu yeni bağlantılarda güvenle tekrar kullanılır.",
          [("net.ipv4.tcp_tw_reuse", "1")]),
    Tweak("fin", "Kapanış bekleme süresi: 15 sn",
          "Yarım kapanmış bağlantılar 60 yerine 15 saniyede temizlenir.",
          [("net.ipv4.tcp_fin_timeout", "15")], at_most),
    Tweak("syn", "SYN yeniden deneme: 3",
          "Cevap vermeyen sunuculardan daha hızlı vazgeçilir, bağlantı kurma hızlanır.",
          [("net.ipv4.tcp_syn_retries", "3")], at_most),
    Tweak("retries", "Kopuk bağlantı tespiti: ~100 sn",
          "Cevapsız bağlantı 15 dakika yerine yaklaşık 100 saniyede bırakılır; uygulama hemen yeniden bağlanır.",
          [("net.ipv4.tcp_retries2", "8")], at_most),
    Tweak("keepalive", "Canlı tutma: 5 dk",
          "Boşta bağlantılar 2 saat yerine 5 dakikada yoklanır; modem/NAT bağlantıyı sessizce düşürmez.",
          [("net.ipv4.tcp_keepalive_time", "300")], at_most),
    Tweak("keepintvl", "Canlı tutma yoklaması: 30 sn x 5",
          "Ölü bağlantı 11 dakika yerine 2,5 dakikada anlaşılır.",
          [("net.ipv4.tcp_keepalive_intvl", "30"), ("net.ipv4.tcp_keepalive_probes", "5")], at_most),
    Tweak("nometrics", "Eski bağlantı ölçümlerini kullanma",
          "Bir kez yavaş giden bağlantının değerleri sonraki bağlantıları yavaşlatmaz.",
          [("net.ipv4.tcp_no_metrics_save", "1")]),
    Tweak("frto", "Sahte zaman aşımı tespiti (F-RTO)",
          "Wi-Fi ve mobil hatlarda anlık gecikme kayıp sanılıp hız düşürülmez.",
          [("net.ipv4.tcp_frto", "2")]),
    Tweak("pmtu", "MTU yolu keşfi açık",
          "Paket boyutu hatta göre otomatik ayarlanır; parçalanma ve takılma olmaz.",
          [("net.ipv4.ip_no_pmtu_disc", "0")]),
    Tweak("optmem", "Soket ek belleği: 64 KB",
          "Hızlı gönderim ve zaman damgası gibi özellikler bellek yetmediği için kapanmaz.",
          [("net.core.optmem_max", "65536")], at_least),
    Tweak("conntrack", "Bağlantı takip tablosu: 262 bin",
          "Torrent ve çok bağlantılı işlerde tablo dolup yeni bağlantılar düşmez.",
          [("net.netfilter.nf_conntrack_max", "262144")], at_least),
]


def _load(path):
    try:
        with open(path) as f:
            d = json.load(f)
            return d if isinstance(d, (dict, list)) else None
    except (OSError, ValueError):
        return None


def _save(path, data):
    common.ensure_dirs()
    with open(path, "w") as f:
        json.dump(data, f, indent=1)


def status():
    out = []
    for t in ALL:
        sup = t.supported()
        out.append({"id": t.id, "title": t.title, "desc": t.desc, "supported": sup,
                    "applied": sup and t.is_applied()})
    return out


def _write_persist(ids):
    lines = ["# XR Net ag hizlandirma ayarlari. Kaldirmak icin uygulamada 'Geri al'."]
    for t in ALL:
        if t.id in ids:
            lines += t.persist_lines()
    try:
        os.makedirs(os.path.dirname(CONF_FILE), exist_ok=True)
        with open(CONF_FILE, "w") as f:
            f.write("\n".join(lines) + "\n")
    except OSError as e:
        log("Kalıcı ayar dosyası yazılamadı: %s", e)


def apply(ids):
    """Secili ayarlari uygular; (uygulanan, atlanan) sayilarini dondurur."""
    with _lock:
        backup = _load(BACKUP_FILE) or {}
        if not isinstance(backup, dict):
            backup = {}
        applied = set(_load(APPLIED_FILE) or [])
        done = skipped = 0
        for t in ALL:
            if t.id not in ids:
                continue
            if not t.supported():
                skipped += 1
                continue
            if t.apply(backup):
                applied.add(t.id)
                done += 1
                log("Uygulandı: %s", t.title)
            else:
                skipped += 1
        _save(BACKUP_FILE, backup)
        _save(APPLIED_FILE, sorted(applied))
        _write_persist(applied)
        return done, skipped


def revert(ids=None):
    """Yedekteki ilk degerleri geri yazar. ids None ise hepsi."""
    with _lock:
        backup = _load(BACKUP_FILE) or {}
        applied = set(_load(APPLIED_FILE) or [])
        targets = [t for t in ALL if ids is None or t.id in ids]
        for t in targets:
            if isinstance(t, WifiTweak):
                t.revert()
            for k, _ in t.values:
                if k in backup:
                    write_sysctl(k, backup.pop(k))
            applied.discard(t.id)
        _save(BACKUP_FILE, backup)
        _save(APPLIED_FILE, sorted(applied))
        if applied:
            _write_persist(applied)
        else:
            for f in (CONF_FILE, MODULES_FILE):
                try:
                    if os.path.exists(f):
                        os.remove(f)
                except OSError:
                    pass
        log("Geri alındı: %s", ", ".join(t.title for t in targets))
