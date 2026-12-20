#!/bin/bash
# Android cekirdeginin Linux'ta tam zincir testi (gelistirme icin, sudo gerekir):
#   netns "xr" icindeki uygulama -> xrtun -> hev-socks5-tunnel -> SOCKS sunucusu (Kotlin) -> internet
# Calisma klasorunde (ilk arguman, varsayilan: bulunulan klasor) olmasi gerekenler:
#   - hev-socks5-tunnel/bin/hev-socks5-tunnel  (app/src/main/jni/hev-socks5-tunnel icinde: make)
#   - SOCKS sunucusu acik: java -cp core.jar:kotlin-stdlib.jar com.xyron.xrnet.core.LinuxHarnessKt tr-std 1080 &
#     (core.jar: app/build/tmp/kotlin-classes/debug altindaki com/xyron/xrnet/core siniflari)
#   - stun.py / half.py: UDP ve yarim kapanma testleri (yoksa o adimlar atlanir gibi hata verir)
cd "${1:-.}"
cat > hev.yml <<'Y'
tunnel:
  name: xrtun
  mtu: 8500
  ipv4: 198.18.0.1
socks5:
  port: 1080
  address: 127.0.0.1
  udp: 'udp'
  username: 'xr'
  password: 'xr'
misc:
  connect-timeout: 10000
  read-write-timeout: 300000
  log-level: warn
Y
sudo pkill -f hev-socks5-tunnel; sudo pkill -f tb.py; sleep 1
sudo ip netns del xr 2>/dev/null
sudo ip netns add xr
sudo nohup ./hev-socks5-tunnel/bin/hev-socks5-tunnel hev.yml > hev.log 2>&1 < /dev/null &
sleep 2
sudo ip link set xrtun netns xr
X="sudo ip netns exec xr"
$X ip link set lo up
$X ip addr add 10.111.0.2/32 dev xrtun
$X ip link set xrtun up
$X ip route add default dev xrtun
sudo mkdir -p /etc/netns/xr; echo "nameserver 10.111.0.53" | sudo tee /etc/netns/xr/resolv.conf >/dev/null
echo "--- siteler (DNS de tunelden)"
for u in https://discord.com https://www.roblox.com https://www.youtube.com https://www.instagram.com http://example.com; do
  $X curl -s -o /dev/null -m 30 -w "$u %{http_code} %{time_total}s\n" $u
done
echo "--- 30 paralel"
for i in $(seq 30); do ($X curl -s -o /dev/null -m 40 -w "%{http_code}\n" https://www.google.com/generate_204 > p$i.txt &) ; done
sleep 25; cat p*.txt | sort | uniq -c; rm -f p*.txt
echo "--- 50 MB indirme"
$X curl -s -o /dev/null -m 120 -w "%{http_code} %{size_download} bayt %{speed_download} B/s\n" "https://speed.cloudflare.com/__down?bytes=50000000"
echo "--- 20 MB yukleme"
head -c 20000000 /dev/urandom > up.bin
$X curl -s -o /dev/null -m 120 -w "%{http_code} %{size_upload} bayt %{speed_upload} B/s\n" --data-binary @up.bin https://speed.cloudflare.com/__up
echo "--- UDP (STUN)"
$X python3 stun.py
echo "--- yarim kapanma"
python3 half.py srv > half.log 2>&1 &
sleep 1
$X python3 half.py cli 10.0.2.15
sleep 3; cat half.log
echo "--- once sunucu konusur (SSH banner)"
$X python3 -c "import socket;s=socket.create_connection(('github.com',22),10);print(s.recv(64))"
echo "--- dig ile DNS: A ve AAAA"
$X python3 -c "import socket;print(socket.getaddrinfo('discord.com',443,socket.AF_UNSPEC,socket.SOCK_STREAM)[:3])"
echo "--- java is parcaciklari"
ps -o nlwp= -p $(pgrep -f LinuxHarnessKt | head -1)
echo "--- socks.log"; tail -5 socks.log; echo "--- hev.log"; tail -5 hev.log
