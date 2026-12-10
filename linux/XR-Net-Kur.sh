#!/bin/sh
# XR Net: tek tikla kurulum.
#   Dosya yoneticisinde cift tikla (acilmazsa yanindaki "XR Net Kur" simgesine tikla) ya da terminalde: sh XR-Net-Kur.sh
# Ne yapar: XR Net'i kurar (yonetici sifresini bir kez sorar), servisi baslatir, masaustune
# "XR Net" kisayolunu ve "XR Net.sh" baslaticisini koyar, sonunda uygulamayi acar.
set -u
SRC=$(cd "$(dirname "$0")" && pwd)
SELF="$SRC/XR-Net-Kur.sh"
have() { command -v "$1" >/dev/null 2>&1; }

# ------------------------------------------------------------ terminal disindan acildiysa: terminal penceresinde yeniden baslat
if [ ! -t 0 ] && [ -z "${XRNET_KUR_TERM:-}" ] && [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ]; then
  XRNET_KUR_TERM=1; export XRNET_KUR_TERM
  for t in x-terminal-emulator xfce4-terminal gnome-terminal konsole mate-terminal kgx ptyxis tilix terminator \
           qterminal lxterminal kitty alacritty foot xterm; do
    have "$t" || continue
    case "$t" in
      gnome-terminal|kgx|ptyxis|tilix) exec "$t" -- sh "$SELF" ;;
      xfce4-terminal|mate-terminal|terminator) exec "$t" -x sh "$SELF" ;;
      lxterminal) exec "$t" -e "sh '$SELF'" ;;
      foot) exec "$t" sh "$SELF" ;;
      *) exec "$t" -e sh "$SELF" ;;
    esac
  done
  # terminal yok: sifre grafik pencereden (pkexec) istenir, cikti gorunmez
fi

pause() {
  # terminal penceresi hemen kapanmasin
  if [ -n "${XRNET_KUR_TERM:-}" ] || [ -t 0 ]; then
    printf '\n%s' "${1:-Kapatmak icin Enter'a bas...}"
    read -r _ || true
  fi
}

printf '\033[1;36m%s\033[0m\n' "XR Net kuruluyor"
echo "Bu islem internete cikip gerekli paketleri (python3, nftables) kurabilir; 1-2 dakika surer."
echo

[ "$(uname -s)" = "Linux" ] || { echo "Bu dosya sadece Linux icin."; pause; exit 1; }
[ -f "$SRC/install.sh" ] || { echo "HATA: install.sh bulunamadi. XR-Net-Kur.sh'i klasorun icinden ac."; pause; exit 1; }

# install.sh root degilken sifreyi kendisi ister (sudo / doas / pkexec / su), kurar, masaustu
# kisayolunu ve "XR Net.sh" baslaticisini koyar, sonra arayuzu acar.
if ! sh "$SRC/install.sh"; then
  echo
  printf '\033[1;31m%s\033[0m\n' "Kurulum tamamlanamadi. Yukaridaki hata mesajina bak."
  pause
  exit 1
fi

if [ ! -x /usr/local/bin/xrnet ]; then
  printf '\033[1;31m%s\033[0m\n' "Kurulum bitti gibi gorunuyor ama /usr/local/bin/xrnet yok."
  pause
  exit 1
fi

echo
printf '\033[1;32m%s\033[0m\n' "Tamam! XR Net kuruldu ve acildi."
echo "Masaustunde: 'XR Net' kisayolu ve 'XR Net.sh' (cift tiklayinca acar)."
echo "Uygulama menusunde de 'XR Net' olarak duruyor. Terminalden: xrnet"
echo "Kaldirmak icin: sh /opt/xrnet/uninstall.sh"
pause
exit 0
