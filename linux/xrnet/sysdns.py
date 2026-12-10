"""Sistemin DNS sunucularini Cloudflare'e (1.1.1.1 / 1.0.0.1) cevirir ve eski haline dondurur.

Sirayla ilk uygun yolu kullanir:
  nm        NetworkManager: aktif baglantilarin DNS'i (kalici; otomatik gelen DNS yok sayilir)
  resolved  systemd-resolved: /etc/systemd/resolved.conf.d/ altina kuresel DNS dosyasi
  resolv    duz /etc/resolv.conf: dosyanin kendisi (eskisi yedeklenir)
Eski degerler VAR_DIR/sysdns-backup.json'a yazilir; geri alma tam olarak onlari geri koyar.
"""
import json
import os

from . import common
from .common import log

V4 = ["1.1.1.1", "1.0.0.1"]
V6 = ["2606:4700:4700::1111", "2606:4700:4700::1001"]
RESOLVED_DROPIN = "/etc/systemd/resolved.conf.d/99-xrnet-cloudflare.conf"
RESOLV_CONF = "/etc/resolv.conf"
SKIP_TYPES = ("loopback", "bridge", "tun", "wireguard", "vpn", "dummy", "veth")


class DnsError(Exception):
    pass


def _backup_path():
    return os.path.join(common.VAR_DIR, "sysdns-backup.json")


def _load_backup():
    try:
        with open(_backup_path()) as f:
            data = json.load(f)
        return data if isinstance(data, dict) else None
    except (OSError, ValueError):
        return None


def _save_backup(data):
    common.ensure_dirs()
    common._write_json(_backup_path(), data, 0o600)


def _nm_running():
    if not common.which("nmcli"):
        return False
    code, out = common.run(["nmcli", "-t", "-f", "RUNNING", "general"], timeout=5)
    return code == 0 and out.strip() == "running"


def _resolved_active():
    """systemd-resolved calisiyor ve resolv.conf onu (127.0.0.53) gosteriyor mu?"""
    if not common.which("systemctl"):
        return False
    code, _ = common.run(["systemctl", "is-active", "--quiet", "systemd-resolved"], timeout=5)
    if code != 0:
        return False
    try:
        with open(RESOLV_CONF) as f:
            return "127.0.0.53" in f.read() or os.path.realpath(RESOLV_CONF).startswith("/run/systemd/resolve/")
    except OSError:
        return False


def detect():
    """Kullanilacak yol: 'nm', 'resolved', 'resolv' ya da None (degistirilemez)."""
    if _nm_running():
        return "nm"
    if _resolved_active():
        return "resolved"
    if os.path.exists(RESOLV_CONF) or os.path.islink(RESOLV_CONF):
        return "resolv"
    return None


def current_servers():
    """Sistemin su an kullandigi DNS sunuculari (127.x yerel ara katmanlar haric)."""
    if _nm_running():
        code, out = common.run(["nmcli", "-t", "-f", "IP4.DNS,IP6.DNS", "dev", "show"], timeout=5)
        if code == 0:
            seen = []
            for line in out.splitlines():
                if ":" in line:
                    ip = line.split(":", 1)[1].strip()
                    if ip and ip not in seen:
                        seen.append(ip)
            if seen:
                return seen
    seen = []
    for path in ("/run/systemd/resolve/resolv.conf", RESOLV_CONF):
        try:
            with open(path) as f:
                for line in f:
                    parts = line.split()
                    if len(parts) >= 2 and parts[0] == "nameserver" and not parts[1].startswith("127.") \
                            and parts[1] not in seen:
                        seen.append(parts[1])
        except OSError:
            continue
        if seen:
            break
    return seen


def status():
    """Arayuz icin: {'on', 'method', 'servers'}."""
    b = _load_backup()
    servers = current_servers()
    return {"on": bool(b) and bool(servers) and all(s in V4 + V6 for s in servers),
            "applied": bool(b), "method": (b or {}).get("method") or detect(), "servers": servers[:6]}


# ---------------------------------------------------------------- NetworkManager

def _nm_active():
    """Aktif gercek baglantilar: [(uuid, ad, cihaz)]."""
    code, out = common.run(["nmcli", "-t", "-f", "UUID,TYPE,DEVICE,NAME", "con", "show", "--active"], timeout=5)
    if code != 0:
        raise DnsError("NetworkManager baglantilari okunamadi")
    conns = []
    for line in out.splitlines():
        parts = line.replace("\\:", "\x00").split(":")
        if len(parts) < 4:
            continue
        uuid, ctype, dev = parts[0], parts[1], parts[2]
        name = ":".join(parts[3:]).replace("\x00", ":")
        if dev in ("", "lo") or any(t in ctype for t in SKIP_TYPES):
            continue
        conns.append((uuid, name, dev))
    return conns


def _nm_get(uuid):
    keys = ["ipv4.dns", "ipv4.ignore-auto-dns", "ipv6.dns", "ipv6.ignore-auto-dns"]
    code, out = common.run(["nmcli", "-g", ",".join(keys), "con", "show", uuid], timeout=5)
    if code != 0:
        raise DnsError("Baglanti ayari okunamadi: %s" % uuid)
    vals = out.splitlines()
    vals += [""] * (len(keys) - len(vals))
    # nmcli -g birden fazla DNS'i virgulle (bazen \, ile) verir
    return {k: v.replace("\\,", ",").strip() for k, v in zip(keys, vals)}


def _nm_set(uuid, values):
    """values: {'ipv4.dns': '1.1.1.1,1.0.0.1', ...}. IPv6 kapaliysa onun hatasi yutulur."""
    v4 = ["nmcli", "con", "mod", uuid, "ipv4.dns", values.get("ipv4.dns", ""),
          "ipv4.ignore-auto-dns", values.get("ipv4.ignore-auto-dns") or "no"]
    code, out = common.run(v4, timeout=10)
    if code != 0:
        raise DnsError("DNS yazilamadi: %s" % out.strip()[:200])
    common.run(["nmcli", "con", "mod", uuid, "ipv6.dns", values.get("ipv6.dns", ""),
                "ipv6.ignore-auto-dns", values.get("ipv6.ignore-auto-dns") or "no"], timeout=10)


def _nm_reapply(dev, uuid):
    code, _ = common.run(["nmcli", "dev", "reapply", dev], timeout=15)
    if code != 0:
        common.run(["nmcli", "con", "up", uuid], timeout=30)


def _nm_apply():
    conns = _nm_active()
    if not conns:
        raise DnsError("Aktif ag baglantisi bulunamadi")
    saved = []
    for uuid, name, dev in conns:
        saved.append({"uuid": uuid, "name": name, "dev": dev, "values": _nm_get(uuid)})
    _save_backup({"method": "nm", "conns": saved})
    for c in saved:
        _nm_set(c["uuid"], {"ipv4.dns": ",".join(V4), "ipv4.ignore-auto-dns": "yes",
                            "ipv6.dns": ",".join(V6), "ipv6.ignore-auto-dns": "yes"})
        _nm_reapply(c["dev"], c["uuid"])
        log("DNS: %s (%s) -> Cloudflare", c["name"], c["dev"])


def _nm_revert(b):
    for c in b.get("conns", []):
        try:
            _nm_set(c["uuid"], c.get("values", {}))
            _nm_reapply(c.get("dev", ""), c["uuid"])
            log("DNS: %s eski haline dondu", c.get("name", c["uuid"]))
        except DnsError as e:
            log("DNS geri alinamadi (%s): %s", c.get("name"), e)


# ---------------------------------------------------------------- systemd-resolved

def _restart_resolved():
    common.run(["systemctl", "restart", "systemd-resolved"], timeout=20)


def _resolved_apply():
    _save_backup({"method": "resolved"})
    os.makedirs(os.path.dirname(RESOLVED_DROPIN), exist_ok=True)
    with open(RESOLVED_DROPIN, "w") as f:
        f.write("# XR Net: Cloudflare DNS. Geri almak icin XR Net'ten kapat ya da bu dosyayi sil.\n"
                "[Resolve]\nDNS=%s\nDomains=~.\n" % " ".join(V4 + V6))
    _restart_resolved()
    log("DNS: systemd-resolved -> Cloudflare")


def _resolved_revert(_b):
    try:
        os.remove(RESOLVED_DROPIN)
    except FileNotFoundError:
        pass
    _restart_resolved()
    log("DNS: systemd-resolved eski haline dondu")


# ---------------------------------------------------------------- duz resolv.conf

def _resolv_apply():
    link = os.readlink(RESOLV_CONF) if os.path.islink(RESOLV_CONF) else None
    try:
        with open(RESOLV_CONF) as f:
            old = f.read()
    except OSError:
        old = ""
    _save_backup({"method": "resolv", "link": link, "content": old})
    keep = [l for l in old.splitlines() if l.split()[:1] and l.split()[0] in ("search", "domain", "options")]
    text = "# XR Net: Cloudflare DNS (eski dosya yedeklendi)\n" + "".join("nameserver %s\n" % ip for ip in V4 + V6[:1])
    text += "".join(l + "\n" for l in keep)
    tmp = RESOLV_CONF + ".xrnet-tmp"
    with open(tmp, "w") as f:
        f.write(text)
    os.chmod(tmp, 0o644)
    os.replace(tmp, RESOLV_CONF)  # baglanti (symlink) ise dosyayla degisir; geri alirken geri konur
    log("DNS: /etc/resolv.conf -> Cloudflare")


def _resolv_revert(b):
    if b.get("link"):
        try:
            os.remove(RESOLV_CONF)
        except FileNotFoundError:
            pass
        os.symlink(b["link"], RESOLV_CONF)
    else:
        tmp = RESOLV_CONF + ".xrnet-tmp"
        with open(tmp, "w") as f:
            f.write(b.get("content", ""))
        os.chmod(tmp, 0o644)
        os.replace(tmp, RESOLV_CONF)
    log("DNS: /etc/resolv.conf eski haline dondu")


# ---------------------------------------------------------------- disa acik

def apply():
    """Cloudflare DNS'e gecer. Zaten uygulanmissa once eskiyi geri koymaz, tekrar uygular."""
    if not common.IS_LINUX:
        raise DnsError("Sadece Linux'ta")
    b = _load_backup()
    method = (b or {}).get("method") or detect()
    if method is None:
        raise DnsError("Bu sistemde DNS ayari bulunamadi")
    if b:  # yedek varsa onu koru (ilk degerler kaybolmasin), sadece tekrar uygula
        _revert_only(b)
    try:
        {"nm": _nm_apply, "resolved": _resolved_apply, "resolv": _resolv_apply}[method]()
    except (OSError, DnsError) as e:
        raise DnsError(str(e)) from None
    from . import dns
    dns.flush_system_cache()
    return method


def _revert_only(b):
    {"nm": _nm_revert, "resolved": _resolved_revert, "resolv": _resolv_revert}.get(b.get("method"), lambda _: None)(b)


def revert():
    """Eski DNS'e doner. Yedek yoksa bir sey yapmaz; True = geri alindi."""
    b = _load_backup()
    if not b:
        return False
    try:
        _revert_only(b)
    except OSError as e:
        raise DnsError("Geri alinamadi: %s" % e) from None
    try:
        os.remove(_backup_path())
    except FileNotFoundError:
        pass
    from . import dns
    dns.flush_system_cache()
    return True
