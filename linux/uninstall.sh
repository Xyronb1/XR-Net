#!/bin/sh
# XR Net (Linux) kaldirma. Kurallari kaldirir, ag ayarlarini ilk degerlerine dondurur, dosyalari siler.
set -u
have() { command -v "$1" >/dev/null 2>&1; }
SRC=$(cd "$(dirname "$0")" && pwd)

if [ "$(id -u)" -ne 0 ]; then
  if have sudo; then exec sudo sh "$SRC/uninstall.sh"
  elif have doas; then exec doas sh "$SRC/uninstall.sh"
  elif have pkexec; then exec pkexec sh "$SRC/uninstall.sh"
  else exec su root -c "sh '$SRC/uninstall.sh'"
  fi
fi

echo "==> Servis durduruluyor"
if have systemctl; then systemctl disable --now xrnet 2>/dev/null; rm -f /etc/systemd/system/xrnet.service; systemctl daemon-reload 2>/dev/null; fi
if have rc-update; then rc-service xrnet stop 2>/dev/null; rc-update del xrnet default 2>/dev/null; fi
for d in /var/service /run/runit/service /etc/runit/runsvdir/default /service; do [ -L "$d/xrnet" ] && rm -f "$d/xrnet"; done
rm -rf /etc/sv/xrnet /etc/runit/sv/xrnet
if [ -f /etc/init.d/xrnet ]; then /etc/init.d/xrnet stop 2>/dev/null; have update-rc.d && update-rc.d -f xrnet remove >/dev/null 2>&1; have chkconfig && chkconfig --del xrnet 2>/dev/null; rm -f /etc/init.d/xrnet; fi
[ -f /run/xrnet.pid ] && kill "$(cat /run/xrnet.pid)" 2>/dev/null; rm -f /run/xrnet.pid
have crontab && crontab -l 2>/dev/null | grep -q '# xrnet' && crontab -l 2>/dev/null | grep -v '# xrnet' | crontab -
pkill -f '/opt/xrnet/xrnet-run.py' 2>/dev/null

echo "==> Kurallar ve ag ayarlari geri aliniyor"
if [ -f /opt/xrnet/xrnet-run.py ]; then
  for py in python3 python; do
    if have "$py"; then "$py" -I /opt/xrnet/xrnet-run.py cleanup; break; fi
  done
fi
have nft && { nft delete table ip xrnet 2>/dev/null; nft delete table ip6 xrnet 2>/dev/null; }

echo "==> Dosyalar siliniyor"
rm -rf /opt/xrnet /usr/local/bin/xrnet /usr/local/bin/xrnet-daemon /etc/xrnet /var/lib/xrnet
rm -f /usr/share/applications/xrnet.desktop /usr/share/icons/hicolor/256x256/apps/xrnet.png /usr/share/pixmaps/xrnet.png
rm -f /etc/sysctl.d/99-xrnet.conf /etc/modules-load.d/xrnet.conf /etc/NetworkManager/conf.d/99-xrnet-wifi.conf
for h in /home/* /root; do
  for d in "$h/Desktop" "$h/Masaüstü" "$h/Masaustu"; do rm -f "$d/xrnet.desktop" "$d/XR Net.sh" 2>/dev/null; done
  rm -rf "$h/.config/xrnet" 2>/dev/null
done
echo "==> XR Net kaldirildi. (Gunluk dosyasi duruyor: /var/log/xrnet.log)"
