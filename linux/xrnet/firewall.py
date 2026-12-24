"""Guvenlik duvari kurallari: trafigi yerel proxy'ye ve DNS yonlendiricisine cevirir.

Yeni dagitimlarda nftables (nft), eskilerde iptables kullanilir. Tum kurallar kendi tablo/zincirlerimizde
durur; kapatinca hepsi silinir, sistemin diger kurallarina dokunulmaz. Uygulamanin kendi trafigi
MARK ile isaretlidir ve yonlendirilmez.
"""
import ipaddress
import threading

from . import common
from .common import log, run, which

PRIV4 = ["0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
         "172.16.0.0/12", "192.168.0.0/16", "224.0.0.0/4", "240.0.0.0/4"]
PRIV6 = ["::1/128", "fc00::/7", "fe80::/10", "ff00::/8"]
MAX_TARGETS = 4096


class FirewallError(Exception):
    pass


def _is_v6(ip):
    return ":" in ip


def public_ip(text):
    """Gecerli ve internete acik bir IP ise normallestirilmis metni, degilse None."""
    try:
        ip = ipaddress.ip_address(str(text).strip())
    except ValueError:
        return None
    if (ip.is_private or ip.is_loopback or ip.is_link_local or ip.is_multicast or ip.is_unspecified
            or ip.is_reserved):
        return None
    return str(ip)


class Base(object):
    name = "yok"

    def __init__(self):
        self.lock = threading.Lock()
        self.active = False
        self.list_only = True
        self.quic = True
        self.known = set()
        self.v6_nat = True

    def add_targets(self, ips):
        """Listedeki sitelerin IP'lerini ekler (sadece 'sadece listedeki siteler' modunda).

        Gecersiz ve ozel/yerel adresler atilir: zehirli DNS 127.0.0.1 ya da ic ag adresi dondurse bile
        o trafik proxy'ye cekilmez; kurala da sadece dogrulanmis adres metni yazilir.
        """
        with self.lock:
            if not self.active or not self.list_only:
                return
            new = [ip for ip in (public_ip(x) for x in ips) if ip and ip not in self.known]
            if not new:
                return
            if len(self.known) + len(new) > MAX_TARGETS:
                self._flush_targets()
                self.known.clear()
            self.known.update(new)
            self._add(new)

    def _add(self, ips):
        pass

    def _flush_targets(self):
        pass

    def setup(self, dns, list_only, quic):
        with self.lock:
            self._teardown()
            self.known.clear()
            self.list_only, self.quic = list_only, quic
            self._setup(dns, list_only, quic)
            self.active = True

    def teardown(self):
        with self.lock:
            self._teardown()
            self.active = False
            self.known.clear()

    def intact(self):
        """Kurallar yerinde mi? Baska bir arac (nftables servisi, 'nft flush ruleset') hepsini silmis olabilir."""
        with self.lock:
            return not self.active or self._present()

    def _present(self):
        return True

    def _setup(self, dns, list_only, quic):
        pass

    def _teardown(self):
        pass


class Null(Base):
    """Linux disinda (gelistirme) veya test icin: hicbir kural yazmaz."""
    name = "yok (test)"


# ---------------------------------------------------------------- nftables

class Nft(Base):
    name = "nftables"

    def _nft(self, text):
        code, out = run(["nft", "-f", "-"], input_text=text)
        if code != 0:
            raise FirewallError("nft: " + out.strip()[-300:])

    def _table(self, fam, dns, list_only, quic, nat=True):
        addr = "ip" if fam == "ip" else "ip6"
        loop = "127.0.0.0/8" if fam == "ip" else "::1"
        priv = ", ".join(PRIV4 if fam == "ip" else PRIV6)
        typ = "ipv4_addr" if fam == "ip" else "ipv6_addr"
        mark = "meta mark 0x%08x return" % common.MARK
        ports = ", ".join(map(str, common.WEB_PORTS))
        L = ["table %s xrnet {" % fam, "  set targets { type %s; }" % typ]
        if nat:
            L += ["  chain nat_out {", "    type nat hook output priority -100; policy accept;", "    " + mark]
            if dns:
                L.append("    udp dport 53 %s daddr != %s redirect to :%d" % (addr, loop, common.DNS_PORT))
            if list_only:
                L.append("    tcp dport { %s } %s daddr @targets redirect to :%d" % (ports, addr, common.PROXY_PORT))
            else:
                L.append("    %s daddr { %s } return" % (addr, priv))
                L.append("    tcp dport { %s } redirect to :%d" % (ports, common.PROXY_PORT))
            L.append("  }")
        L += ["  chain filter_out {", "    type filter hook output priority 0; policy accept;", "    " + mark,
              "    %s daddr { %s } return" % (addr, priv)]
        if not nat:  # IPv6 NAT yoksa listedeki sitelerin IPv6'sini kapat; uygulama IPv4'e duser
            L.append("    meta l4proto { tcp, udp } %s daddr @targets reject" % addr if list_only
                     else "    tcp dport { %s } reject" % ports)
            if dns:  # IPv6 DNS sorgulari yonlendirilemiyor: kapat ki cozumleyici IPv4'ten (bize) sorsun
                L.append("    udp dport 53 reject")
        if quic:
            L.append("    udp dport 443 %s daddr @targets reject" % addr if list_only else "    udp dport 443 reject")
        L += ["  }", "}"]
        return "\n".join(L) + "\n"

    def _setup(self, dns, list_only, quic):
        self._nft(self._table("ip", dns, list_only, quic))
        try:
            self._nft(self._table("ip6", dns, list_only, quic))
            self.v6_nat = True
        except FirewallError as e:
            log("IPv6 NAT kurulamadı (%s); IPv6 için engelleme kuralı kullanılıyor", e)
            self.v6_nat = False
            try:
                self._nft(self._table("ip6", dns, list_only, quic, nat=False))
            except FirewallError as e2:
                log("IPv6 kuralı da kurulamadı: %s", e2)

    def _add(self, ips):
        # IPv4 ve IPv6 ayri: ip6 tablosu kurulamadiysa IPv4 eklemeleri de dusmesin
        for fam, group in (("ip", [ip for ip in ips if not _is_v6(ip)]), ("ip6", [ip for ip in ips if _is_v6(ip)])):
            if not group:
                continue
            try:
                self._nft("add element %s xrnet targets { %s }\n" % (fam, ", ".join(group)))
            except FirewallError as e:
                log("Hedef IP eklenemedi: %s", e)

    def _flush_targets(self):
        run(["nft", "flush set ip xrnet targets"])
        run(["nft", "flush set ip6 xrnet targets"])

    def _present(self):
        code, out = run(["nft", "list", "tables"])
        return code != 0 or "table ip xrnet" in out     # nft'nin kendisi hata verdiyse kural silinmis sayma

    def _teardown(self):
        for fam in ("ip", "ip6", "inet"):
            run(["nft", "delete table %s xrnet" % fam])


# ---------------------------------------------------------------- iptables

class Iptables(Base):
    name = "iptables"

    def __init__(self):
        Base.__init__(self)
        self.have6 = which("ip6tables") is not None
        code, out = run(["iptables", "-w", "-L", "-n"], timeout=10)
        self.wait = ["-w"] if code == 0 or "-w" not in out else []

    def _ipt(self, v6, args, check=True):
        code, out = run(["ip6tables" if v6 else "iptables"] + self.wait + args, timeout=10)
        if code != 0 and check:
            raise FirewallError(("ip6tables " if v6 else "iptables ") + " ".join(args) + ": " + out.strip()[-200:])
        return code == 0

    def _chains(self, v6, dns, list_only, quic, nat=True):
        loop = "::1/128" if v6 else "127.0.0.0/8"
        priv = PRIV6 if v6 else PRIV4
        mark = ["-m", "mark", "--mark", str(common.MARK), "-j", "RETURN"]
        ports = ",".join(map(str, common.WEB_PORTS))
        redir = ["-j", "REDIRECT", "--to-ports", str(common.PROXY_PORT)]
        if nat:
            self._ipt(v6, ["-t", "nat", "-N", "XRNET"])
            self._ipt(v6, ["-t", "nat", "-A", "XRNET"] + mark)
            if dns:
                self._ipt(v6, ["-t", "nat", "-A", "XRNET", "-p", "udp", "--dport", "53", "!", "-d", loop,
                               "-j", "REDIRECT", "--to-ports", str(common.DNS_PORT)])
            if list_only:
                self._ipt(v6, ["-t", "nat", "-N", "XRNET_T"])
                self._ipt(v6, ["-t", "nat", "-A", "XRNET", "-p", "tcp", "-m", "multiport",
                               "--dports", ports, "-j", "XRNET_T"])
            else:
                for net in priv:
                    self._ipt(v6, ["-t", "nat", "-A", "XRNET", "-d", net, "-j", "RETURN"])
                self._ipt(v6, ["-t", "nat", "-A", "XRNET", "-p", "tcp", "-m", "multiport", "--dports", ports] + redir)
            self._ipt(v6, ["-t", "nat", "-I", "OUTPUT", "1", "-j", "XRNET"])
        self._ipt(v6, ["-N", "XRNET_F"])
        self._ipt(v6, ["-A", "XRNET_F"] + mark)
        for net in priv:
            self._ipt(v6, ["-A", "XRNET_F", "-d", net, "-j", "RETURN"])
        if list_only:
            self._ipt(v6, ["-N", "XRNET_FT"])
            self._ipt(v6, ["-A", "XRNET_F", "-j", "XRNET_FT"])
        elif not nat:
            self._ipt(v6, ["-A", "XRNET_F", "-p", "tcp", "-m", "multiport", "--dports", ports, "-j", "REJECT"])
        if not nat and dns:  # IPv6 DNS yonlendirilemiyor: kapat, cozumleyici IPv4 sunucuya (bize) dussun
            self._ipt(v6, ["-A", "XRNET_F", "-p", "udp", "--dport", "53", "-j", "REJECT"])
        if quic and not list_only:
            self._ipt(v6, ["-A", "XRNET_F", "-p", "udp", "--dport", "443", "-j", "REJECT"])
        self._ipt(v6, ["-I", "OUTPUT", "1", "-j", "XRNET_F"])

    def _setup(self, dns, list_only, quic):
        self._chains(False, dns, list_only, quic)
        self.v6_nat = False
        if self.have6:
            try:
                self._chains(True, dns, list_only, quic)
                self.v6_nat = True
            except FirewallError as e:
                log("IPv6 NAT kurulamadı (%s); IPv6 için engelleme kuralı kullanılıyor", e)
                self._remove(True)
                try:
                    self._chains(True, dns, list_only, quic, nat=False)
                except FirewallError as e2:
                    log("IPv6 kuralı da kurulamadı: %s", e2)

    def _add(self, ips):
        for ip in ips:
            v6 = _is_v6(ip)
            if v6 and not self.have6:
                continue
            if not v6 or self.v6_nat:
                self._ipt(v6, ["-t", "nat", "-A", "XRNET_T", "-d", ip, "-j", "REDIRECT",
                               "--to-ports", str(common.PROXY_PORT)], check=False)
            if v6 and not self.v6_nat:
                self._ipt(v6, ["-A", "XRNET_FT", "-d", ip, "-p", "tcp", "-j", "REJECT"], check=False)
            if self.quic:
                self._ipt(v6, ["-A", "XRNET_FT", "-d", ip, "-p", "udp", "--dport", "443", "-j", "REJECT"], check=False)

    def _flush_targets(self):
        for v6 in (False, True):
            if v6 and not self.have6:
                continue
            self._ipt(v6, ["-t", "nat", "-F", "XRNET_T"], check=False)
            self._ipt(v6, ["-F", "XRNET_FT"], check=False)

    def _remove(self, v6):
        while self._ipt(v6, ["-t", "nat", "-D", "OUTPUT", "-j", "XRNET"], check=False):
            pass
        while self._ipt(v6, ["-D", "OUTPUT", "-j", "XRNET_F"], check=False):
            pass
        for table, chain in (("nat", "XRNET"), ("nat", "XRNET_T"), ("filter", "XRNET_F"), ("filter", "XRNET_FT")):
            self._ipt(v6, ["-t", table, "-F", chain], check=False)
            self._ipt(v6, ["-t", table, "-X", chain], check=False)

    def _present(self):
        return (self._ipt(False, ["-t", "nat", "-C", "OUTPUT", "-j", "XRNET"], check=False)
                and self._ipt(False, ["-C", "OUTPUT", "-j", "XRNET_F"], check=False))

    def _teardown(self):
        self._remove(False)
        if self.have6:
            self._remove(True)


def detect():
    """Kullanilabilir guvenlik duvari arka ucunu secer."""
    if not common.IS_LINUX or common.os.environ.get("XRNET_NOFW"):
        return Null()
    if which("nft"):
        code, out = run(["nft", "list", "tables"], timeout=10)
        if code == 0:
            return Nft()
        log("nft çalışmadı (%s), iptables deneniyor", out.strip()[:120])
    if which("iptables"):
        return Iptables()
    raise FirewallError("nftables veya iptables bulunamadı. Paket yöneticinle 'nftables' kur.")
