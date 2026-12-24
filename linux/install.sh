#!/bin/sh
# XR Net (Linux) kurulumu. Kullanim: sh install.sh        (kaldirmak icin: sh /opt/xrnet/uninstall.sh)
# Ubuntu, Mint, Pardus, Debian, Zorin, Pop!_OS, elementary, MX, Fedora, RHEL/Alma/Rocky,
# openSUSE, Arch, Manjaro, EndeavourOS, Alpine, Void, Gentoo, Solus, Mageia ve turevleri.
set -u

PREFIX=/opt/xrnet
BIN=/usr/local/bin
SRC=$(cd "$(dirname "$0")" && pwd)

say()  { printf '\033[1;36m==>\033[0m %s\n' "$*"; }
warn() { printf '\033[1;33m!!\033[0m %s\n' "$*" >&2; }
UPDATE=0; MOVED=0; KEEP_OFF=0
die()  {
  printf '\033[1;31mHATA:\033[0m %s\n' "$*" >&2
  [ "$UPDATE" = 1 ] && rollback
  exit 1
}
# Guncelleme yarida kalirsa eski surum geri gelir; kullanici erisimsiz kalmasin
rollback() {
  if [ "$MOVED" = 1 ] && [ -d "$PREFIX.old" ]; then rm -rf "$PREFIX"; mv "$PREFIX.old" "$PREFIX"; fi
  keep_off
  if [ -d /run/systemd/system ]; then systemctl restart xrnet
  elif have rc-service; then rc-service xrnet restart
  elif [ -x /etc/init.d/xrnet ]; then /etc/init.d/xrnet restart
  elif have sv; then sv restart xrnet
  else nohup /usr/local/bin/xrnet-daemon >/dev/null 2>&1 & fi
}
# Guncelleme, kullanicinin kapattigi "acilista basla" ayarini geri acmasin
keep_off() {
  [ "$KEEP_OFF" = 1 ] || return 0
  "$PY" -I -c "import sys; sys.path.insert(0, '$PREFIX'); from xrnet import service; service.set_enabled(False)" || warn "Acilis ayari korunamadi"
}
have() { command -v "$1" >/dev/null 2>&1; }

case "${1:-}" in
  -h|--help) echo "Kullanim: sh install.sh   (root yetkisini kendisi ister)"; exit 0 ;;
esac

[ "$(uname -s)" = "Linux" ] || die "Bu kurulum sadece Linux icin."
[ -f "$SRC/xrnet/__main__.py" ] || die "xrnet klasoru bulunamadi; install.sh'i indirdigin klasorun icinden calistir."

# ------------------------------------------------------------ root degilse: yetki iste, sonra arayuzu ac
if [ "$(id -u)" -ne 0 ]; then
  ME=$(id -un)
  say "Kurulum icin yonetici sifresi gerekiyor."
  if have sudo; then sudo sh "$SRC/install.sh" --as-root "$ME"
  elif have doas; then doas sh "$SRC/install.sh" --as-root "$ME"
  elif have pkexec; then pkexec sh "$SRC/install.sh" --as-root "$ME"
  else su root -c "sh '$SRC/install.sh' --as-root '$ME'"
  fi
  code=$?
  [ $code -eq 0 ] || exit $code
  if [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
    say "XR Net aciliyor..."
    "$BIN/xrnet" >/dev/null 2>&1 &
  fi
  exit 0
fi

USER_NAME=""
if [ "${1:-}" = "--as-root" ]; then USER_NAME="${2:-}"; fi
if [ "${1:-}" = "--update" ]; then UPDATE=1; fi     # calisan servis kendini gunceller (xrnet/updater.py)
[ -n "$USER_NAME" ] || USER_NAME="${SUDO_USER:-${DOAS_USER:-}}"
if [ -z "$USER_NAME" ] && [ -n "${PKEXEC_UID:-}" ]; then USER_NAME=$(getent passwd "$PKEXEC_UID" | cut -d: -f1); fi
[ "$USER_NAME" = "root" ] && USER_NAME=""

# ------------------------------------------------------------ paket yoneticisi
PM=""
for p in apt-get dnf yum zypper pacman apk xbps-install eopkg urpmi emerge; do
  if have "$p"; then PM=$p; break; fi
done

pkg_install() {   # $1 = genel ad (python3 | nftables | ca-certificates)
  case "$PM:$1" in
    pacman:python3) n=python ;;
    emerge:python3) n=dev-lang/python ;;
    emerge:nftables) n=net-firewall/nftables ;;
    emerge:ca-certificates) n=app-misc/ca-certificates ;;
    *) n=$1 ;;
  esac
  say "Kuruluyor: $n ($PM)"
  case "$PM" in
    apt-get) DEBIAN_FRONTEND=noninteractive apt-get install -y "$n" || { apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y "$n"; } ;;
    dnf) dnf install -y "$n" ;;
    yum) yum install -y "$n" ;;
    zypper) zypper --non-interactive install "$n" ;;
    pacman) pacman -S --needed --noconfirm "$n" ;;
    apk) apk add "$n" ;;
    xbps-install) xbps-install -Sy "$n" ;;
    eopkg) eopkg install -y "$n" ;;
    urpmi) urpmi --auto "$n" ;;
    emerge) emerge --noreplace "$n" ;;
    *) return 1 ;;
  esac
}

# ------------------------------------------------------------ bagimliliklar
PY=""
for c in python3 python3.15 python3.14 python3.13 python3.12 python3.11 python3.10 python3.9 python3.8 python3.7 python3.6 python; do
  if have "$c" && "$c" -c 'import sys; sys.exit(0 if sys.version_info >= (3, 6) else 1)' 2>/dev/null; then
    PY=$(command -v "$c"); break
  fi
done
if [ -z "$PY" ]; then
  pkg_install python3 || die "Python 3 kurulamadi. Paket yoneticinle python3 kur ve tekrar dene."
  PY=$(command -v python3 || command -v python)
fi
"$PY" -c 'import ssl, json, http.server, mmap' 2>/dev/null || die "Python'un ssl modulu eksik ($PY). python3 paketini tam kur."
say "Python: $("$PY" -c 'import sys; print(sys.version.split()[0])') ($PY)"

if ! have nft && ! have iptables && [ ! -x /usr/sbin/nft ] && [ ! -x /sbin/iptables ] && [ ! -x /usr/sbin/iptables ]; then
  pkg_install nftables || die "nftables veya iptables gerekli. Paket yoneticinle 'nftables' kur."
fi
[ -d /etc/ssl/certs ] || [ -f /etc/pki/tls/certs/ca-bundle.crt ] || pkg_install ca-certificates || warn "Sertifika paketi kurulamadi; testler sertifikasiz yapilir."

# Ayni anda calisan baska DPI araci cakisabilir
for s in zapret byedpi spoofdpi goodbyedpi; do
  if pgrep -x "$s" >/dev/null 2>&1 || pgrep -f "/$s" >/dev/null 2>&1; then
    warn "Calisan '$s' bulundu. XR Net ile ayni anda calismasi baglantiyi bozabilir; kapatman onerilir."
  fi
done

# ------------------------------------------------------------ dosyalar
say "Dosyalar $PREFIX icine kopyalaniyor"
if have systemctl && systemctl is-active --quiet xrnet 2>/dev/null; then systemctl stop xrnet; fi
[ -f /run/xrnet.pid ] && kill "$(cat /run/xrnet.pid)" 2>/dev/null
rm -rf "$PREFIX.new"
mkdir -p "$PREFIX.new" || die "$PREFIX olusturulamadi"
cp -R "$SRC/xrnet" "$PREFIX.new/" || die "Kopyalama basarisiz"
cp "$SRC/uninstall.sh" "$PREFIX.new/" 2>/dev/null   # sonradan: sh /opt/xrnet/uninstall.sh
find "$PREFIX.new" -name '__pycache__' -type d -exec rm -rf {} + 2>/dev/null
cat > "$PREFIX.new/xrnet-run.py" <<'EOF'
import os, sys
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from xrnet.__main__ import main
sys.exit(main())
EOF
chown -R root:root "$PREFIX.new" 2>/dev/null
chmod -R u=rwX,go=rX "$PREFIX.new"
rm -rf "$PREFIX.old"
[ -d "$PREFIX" ] && mv "$PREFIX" "$PREFIX.old" && MOVED=1
mv "$PREFIX.new" "$PREFIX" || die "Kurulum klasoru tasinamadi"

mkdir -p "$BIN"
printf '#!/bin/sh\nexec "%s" -I %s/xrnet-run.py "$@"\n' "$PY" "$PREFIX" > "$BIN/xrnet"
printf '#!/bin/sh\nexec "%s" -I %s/xrnet-run.py daemon "$@"\n' "$PY" "$PREFIX" > "$BIN/xrnet-daemon"
chmod 755 "$BIN/xrnet" "$BIN/xrnet-daemon"

mkdir -p /etc/xrnet /var/lib/xrnet
chmod 755 /etc/xrnet; chmod 711 /var/lib/xrnet
if [ -n "$USER_NAME" ] && ! grep -qx "$USER_NAME" /etc/xrnet/users 2>/dev/null; then
  echo "$USER_NAME" >> /etc/xrnet/users
fi

# ------------------------------------------------------------ simge ve menu
ICON="$SRC/xrnet/web/logo.png"
for d in /usr/share/icons/hicolor/256x256/apps /usr/share/pixmaps; do
  mkdir -p "$d" && cp "$ICON" "$d/xrnet.png"
done
have gtk-update-icon-cache && gtk-update-icon-cache -q -t /usr/share/icons/hicolor 2>/dev/null
DESKTOP_ENTRY='[Desktop Entry]
Type=Application
Name=XR Net
GenericName=DPI asma ve ag hizlandirma
Comment=Tek tusla Discord/Roblox erisimi ve internet hizlandirma
Exec=/usr/local/bin/xrnet
Icon=xrnet
Terminal=false
Categories=Network;Utility;
Keywords=dpi;goodbyedpi;discord;roblox;speedtest;internet;
StartupWMClass=xrnet'
mkdir -p /usr/share/applications
printf '%s\n' "$DESKTOP_ENTRY" > /usr/share/applications/xrnet.desktop
chmod 644 /usr/share/applications/xrnet.desktop
have update-desktop-database && update-desktop-database -q /usr/share/applications 2>/dev/null

if [ -n "$USER_NAME" ]; then  # masaustune kisayol
  UHOME=$(getent passwd "$USER_NAME" | cut -d: -f6)
  DESK=""
  if [ -n "$UHOME" ]; then
    if have xdg-user-dir; then DESK=$(su "$USER_NAME" -s /bin/sh -c 'xdg-user-dir DESKTOP' 2>/dev/null); fi
    [ -n "$DESK" ] && [ -d "$DESK" ] || for d in "$UHOME/Desktop" "$UHOME/Masaüstü" "$UHOME/Masaustu"; do [ -d "$d" ] && DESK=$d && break; done
  fi
  if [ -n "$DESK" ] && [ -d "$DESK" ] && [ "$DESK" != "$UHOME" ]; then
    printf '%s\n' "$DESKTOP_ENTRY" > "$DESK/xrnet.desktop"
    chown "$USER_NAME" "$DESK/xrnet.desktop" 2>/dev/null
    chmod 755 "$DESK/xrnet.desktop"
    # "guvenilir" isareti: yoksa her acilista "guvenilmeyen baslatici" uyarisi cikar. Isaret kullanicinin
    # oturumunda (gvfs, D-Bus) tutulur; root'tan yazmak icin kullanicinin oturum adresi verilir.
    # GNOME/MATE/Cinnamon metadata::trusted'a, XFCE 4.18+ dosyanin SHA-256 ozetine bakar.
    if have gio; then
      UID_N=$(id -u "$USER_NAME" 2>/dev/null)
      SUM=$(sha256sum "$DESK/xrnet.desktop" 2>/dev/null | cut -d' ' -f1)
      BUS="DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/$UID_N/bus XDG_RUNTIME_DIR=/run/user/$UID_N"
      [ -S "/run/user/$UID_N/bus" ] || BUS=""
      su "$USER_NAME" -s /bin/sh -c "$BUS gio set '$DESK/xrnet.desktop' metadata::trusted true; \
        [ -z '$SUM' ] || $BUS gio set '$DESK/xrnet.desktop' metadata::xfce-exe-checksum '$SUM'" >/dev/null 2>&1
    fi
    # cift tiklayinca acan baslatici (kisayolu desteklemeyen masaustleri icin)
    printf '#!/bin/sh
# XR Net baslatici: arayuzu acar (sifre gerekmez)
exec /usr/local/bin/xrnet "$@"
' > "$DESK/XR Net.sh"
    chown "$USER_NAME" "$DESK/XR Net.sh" 2>/dev/null
    chmod 755 "$DESK/XR Net.sh"
  fi
fi

# ------------------------------------------------------------ servis (acilista arka planda baslar)
INIT=$("$PY" -I -c "import sys; sys.path.insert(0, '$PREFIX'); from xrnet import service; print(service.init_system())")
# Yeni servis belirteci yazinca hazir oldugunu anlariz; eskisini kullanir ki acik arayuz kopmasin
[ -f /var/lib/xrnet/ui-token ] && mv -f /var/lib/xrnet/ui-token /var/lib/xrnet/ui-token.eski
if [ "$UPDATE" = 1 ] && [ "$INIT" != runit ]; then
  "$PY" -I -c "import sys; sys.path.insert(0, '$PREFIX'); from xrnet import service; sys.exit(0 if service.is_enabled() else 3)"
  [ $? -eq 3 ] && KEEP_OFF=1
fi
say "Servis kuruluyor ($INIT)"
case "$INIT" in
  systemd)
    cat > /etc/systemd/system/xrnet.service <<'EOF'
[Unit]
Description=XR Net - DPI asma ve ag hizlandirma
After=network.target
Wants=network-online.target

[Service]
Type=simple
ExecStart=/usr/local/bin/xrnet-daemon
Restart=on-failure
RestartSec=3
TimeoutStopSec=15

[Install]
WantedBy=multi-user.target
EOF
    systemctl daemon-reload
    systemctl enable xrnet >/dev/null 2>&1
    systemctl restart xrnet || die "Servis baslamadi: journalctl -u xrnet -n 30"
    ;;
  openrc)
    cat > /etc/init.d/xrnet <<'EOF'
#!/sbin/openrc-run
name="XR Net"
description="DPI asma ve ag hizlandirma"
command="/usr/local/bin/xrnet-daemon"
command_background=true
pidfile="/run/xrnet.pid"
depend() {
    need net
    after firewall
}
EOF
    chmod 755 /etc/init.d/xrnet
    rc-update add xrnet default >/dev/null
    rc-service xrnet restart || die "Servis baslamadi"
    ;;
  runit)
    SV=/etc/sv; [ -d /etc/runit/sv ] && SV=/etc/runit/sv
    mkdir -p "$SV/xrnet"
    printf '#!/bin/sh\nexec /usr/local/bin/xrnet-daemon 2>&1\n' > "$SV/xrnet/run"
    chmod 755 "$SV/xrnet/run"
    for d in /var/service /run/runit/service /etc/runit/runsvdir/default /service; do
      if [ -d "$d" ]; then ln -sfn "$SV/xrnet" "$d/xrnet"; break; fi
    done
    sleep 2; sv restart xrnet 2>/dev/null || sv up xrnet
    ;;
  sysv)
    cat > /etc/init.d/xrnet <<'EOF'
#!/bin/sh
### BEGIN INIT INFO
# Provides:          xrnet
# Required-Start:    $network $remote_fs
# Required-Stop:     $network $remote_fs
# Default-Start:     2 3 4 5
# Default-Stop:      0 1 6
# Short-Description: XR Net
### END INIT INFO
PIDFILE=/run/xrnet.pid
running() { [ -f "$PIDFILE" ] && kill -0 "$(cat "$PIDFILE")" 2>/dev/null; }
case "$1" in
  start) running && exit 0
         /usr/local/bin/xrnet-daemon >/dev/null 2>&1 &
         echo $! > "$PIDFILE" ;;
  stop)  running && kill "$(cat "$PIDFILE")"
         for i in 1 2 3 4 5 6 7 8 9 10; do running || break; sleep 1; done
         rm -f "$PIDFILE" ;;
  restart|force-reload) "$0" stop; "$0" start ;;
  status) if running; then echo "xrnet calisiyor"; else echo "xrnet durdu"; exit 3; fi ;;
  *) echo "Kullanim: $0 {start|stop|restart|status}"; exit 2 ;;
esac
EOF
    chmod 755 /etc/init.d/xrnet
    if have update-rc.d; then update-rc.d xrnet defaults >/dev/null; elif have chkconfig; then chkconfig --add xrnet; chkconfig xrnet on; fi
    /etc/init.d/xrnet restart
    ;;
  *)
    ( crontab -l 2>/dev/null | grep -v '# xrnet'; echo '@reboot /usr/local/bin/xrnet-daemon >/dev/null 2>&1 # xrnet' ) | crontab -
    nohup /usr/local/bin/xrnet-daemon >/dev/null 2>&1 &
    echo $! > /run/xrnet.pid
    ;;
esac

i=0
while [ $i -lt 40 ]; do
  [ -s /var/lib/xrnet/ui-token ] && break
  sleep 0.25 2>/dev/null || sleep 1
  i=$((i+1))
done
[ -s /var/lib/xrnet/ui-token ] || die "Servis acilmadi. Gunluk: /var/log/xrnet.log"
rm -rf "$PREFIX.old"
keep_off

say "Kurulum tamam. Uygulama menusunde ya da masaustunde 'XR Net'; terminalde: xrnet"
say "XR Net bilgisayar acilinca arka planda baslar ve erisimi otomatik acar."
exit 0
