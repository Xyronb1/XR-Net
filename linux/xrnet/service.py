"""Baslangica sabitleme: arka plan servisini acilista calistirma (systemd, OpenRC, runit, SysV, cron)."""
import glob
import os

from . import common
from .common import run, which

NAME = "xrnet"
CRON_LINE = "@reboot /usr/local/bin/xrnet-daemon >/dev/null 2>&1 # xrnet"


def init_system():
    if os.path.isdir("/run/systemd/system") and which("systemctl"):
        return "systemd"
    if which("rc-update") and (which("openrc-run") or os.path.exists("/sbin/openrc-run") or which("openrc")):
        return "openrc"
    if which("sv") and (os.path.isdir("/etc/sv") or os.path.isdir("/etc/runit/sv")):
        return "runit"
    if os.path.isdir("/etc/init.d") and (which("update-rc.d") or which("chkconfig") or glob.glob("/etc/rc*.d")):
        return "sysv"
    return "cron"


def _runit_dirs():
    src = "/etc/sv/" + NAME if os.path.isdir("/etc/sv") else "/etc/runit/sv/" + NAME
    for d in ("/var/service", "/run/runit/service", "/etc/runit/runsvdir/default", "/service"):
        if os.path.isdir(d):
            return src, os.path.join(d, NAME)
    return src, "/var/service/" + NAME


def is_enabled():
    if not common.IS_LINUX:
        return False
    kind = init_system()
    if kind == "systemd":
        code, out = run(["systemctl", "is-enabled", NAME])
        return out.strip() in ("enabled", "enabled-runtime")
    if kind == "openrc":
        return os.path.exists("/etc/runlevels/default/" + NAME)
    if kind == "runit":
        return os.path.lexists(_runit_dirs()[1])
    if kind == "sysv":
        return bool(glob.glob("/etc/rc[2-5].d/S*" + NAME))
    code, out = run(["crontab", "-l"])
    return code == 0 and "# xrnet" in out


def set_enabled(on):
    """Acilista baslamayi acar/kapatir. Hata olursa aciklamali RuntimeError."""
    kind = init_system()
    if kind == "systemd":
        code, out = run(["systemctl", "enable" if on else "disable", NAME])
    elif kind == "openrc":
        code, out = run(["rc-update", "add" if on else "del", NAME, "default"])
    elif kind == "runit":
        src, link = _runit_dirs()
        try:
            if on and not os.path.lexists(link):
                os.symlink(src, link)
            elif not on and os.path.lexists(link):
                os.remove(link)
            code, out = 0, ""
        except OSError as e:
            code, out = 1, str(e)
    elif kind == "sysv":
        if which("update-rc.d"):
            code, out = run(["update-rc.d", NAME, "defaults"] if on else ["update-rc.d", "-f", NAME, "remove"])
        else:
            code, out = run(["chkconfig", NAME, "on" if on else "off"])
    else:
        code, cur = run(["crontab", "-l"])
        lines = [l for l in (cur.splitlines() if code == 0 else []) if "# xrnet" not in l]
        if on:
            lines.append(CRON_LINE)
        code, out = run(["crontab", "-"], input_text="\n".join(lines) + "\n")
    if code != 0:
        raise RuntimeError("%s: %s" % (kind, out.strip()[-200:]))
    return kind
