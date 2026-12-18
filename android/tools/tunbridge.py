"""Test koprusu (Linux, root): TUN cihazi acar, ayri bir ag alanina (netns 'xr') koyar ve paketleri
LinuxHarness'e (JVM) aktarir. O ag alanindan cikan tum trafik motordan gecer; motorun kendi soketleri
ana ag alaninda oldugu icin tekrar tunele girmez (Android'deki protect() karsiligi).

  sudo python3 tunbridge.py <yontem-id> -- java -cp ... com.xyron.xrnet.core.LinuxHarnessKt
  sonra: sudo ip netns exec xr curl https://discord.com
"""
import fcntl, os, select, struct, subprocess, sys

TUNSETIFF, IFF_TUN, IFF_NO_PI = 0x400454ca, 0x0001, 0x1000
NAME, NS = "xrt0", "xr"


def sh(*a):
    subprocess.run(a, check=False)


def main():
    cmd = sys.argv[sys.argv.index("--") + 1:]
    sh("ip", "netns", "del", NS)
    fd = os.open("/dev/net/tun", os.O_RDWR)
    fcntl.ioctl(fd, TUNSETIFF, struct.pack("16sH", NAME.encode(), IFF_TUN | IFF_NO_PI))
    sh("ip", "netns", "add", NS)
    sh("ip", "link", "set", NAME, "netns", NS)
    for c in (["ip", "link", "set", "lo", "up"], ["ip", "addr", "add", "10.111.0.2/32", "dev", NAME],
              ["ip", "link", "set", NAME, "mtu", "1500", "up"], ["ip", "route", "add", "default", "dev", NAME]):
        sh("ip", "netns", "exec", NS, *c)
    os.makedirs("/etc/netns/" + NS, exist_ok=True)
    with open("/etc/netns/%s/resolv.conf" % NS, "w") as f:
        f.write("nameserver 10.111.0.53\n")
    p = subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE, bufsize=0)
    jin, jout = p.stdin.fileno(), p.stdout.fileno()
    os.set_blocking(jin, False)
    buf, pend = b"", b""
    print("kopru hazir", flush=True)
    try:
        while p.poll() is None:
            # JVM'e yazilacak veri birikirse TUN okumayi durdur (iki yonlu tikanma olmasin)
            rl = [jout] + ([fd] if len(pend) < (1 << 20) else [])
            r, w, _ = select.select(rl, [jin] if pend else [], [], 1.0)
            if fd in r:
                pkt = os.read(fd, 65535)
                pend += struct.pack("!H", len(pkt)) + pkt
            if pend and (jin in w or fd in r):
                try:
                    n = os.write(jin, pend)
                    pend = pend[n:]
                except BlockingIOError:
                    pass
            if jout in r:
                chunk = os.read(jout, 1 << 16)
                if not chunk:
                    break
                buf += chunk
                while len(buf) >= 2:
                    n = struct.unpack("!H", buf[:2])[0]
                    if len(buf) < 2 + n:
                        break
                    try:
                        os.write(fd, buf[2:2 + n])
                    except OSError as e:
                        print("tun yazma hatasi:", e, file=sys.stderr)
                    buf = buf[2 + n:]
    except (KeyboardInterrupt, BrokenPipeError):
        pass
    finally:
        p.kill()
        sh("ip", "netns", "del", NS)


if __name__ == "__main__":
    main()
