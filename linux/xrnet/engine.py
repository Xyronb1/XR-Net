"""Erisim motoru: profili secer, guvenlik duvarini/proxy'yi/DNS'i kurar, test eder.

Windows surumuyle ayni akis:
 1) Hizli yol: bu saglayicida son calisan profil hemen acilir, erisim hemen gelir; test arkadan yapilir.
 2) Yetmezse diger profiller (sadece test soketiyle, kurallara dokunmadan) denenir.
 3) Tam cozen yoksa en cok siteyi acan profil birakilir.
 4) Bekci: acikken baglantiyi izler. Hat giderse bekler, donunce toparlar; siteler tamamen kapanirsa ayari yeniden
    arar; tek site kapandiysa calisan ayari bozmaz. Hata durumunda takili kalmaz, hat gelince yeniden dener.
"""
import json
import threading
import time

from . import common, desync, dns, firewall, probe
from .common import log

OFF, WORKING, ON, ERROR = "off", "working", "on", "error"

# Listedeki adreslerin yaninda IP'si onceden ogrenilecek bilinen alt alan adlari
EXTRA_NAMES = {
    "discord.com": ["gateway.discord.gg", "status.discord.com", "updates.discord.com", "cdn.discordapp.com",
                    "media.discordapp.net", "images-ext-1.discordapp.net", "dl.discordapp.net",
                    "latency.discord.media", "router.discordapp.net"],
    "roblox.com": ["www.roblox.com", "apis.roblox.com", "auth.roblox.com", "users.roblox.com",
                   "setup.rbxcdn.com", "tr.rbxcdn.com", "js.rbxcdn.com", "css.rbxcdn.com"],
}


WATCH_OK, WATCH_RETRY = 30.0, 5.0           # bekci: normal ve sorunluyken kontrol araligi (sn)
ERROR_RETRY_FAST, ERROR_RETRY_SLOW = 10.0, 300.0
PATIENT_TIMEOUT, WATCH_TIMEOUT = 5.0, 4.0
PARTIAL_PATIENCE = 3                        # bazi siteler kapaliyken kabullenmeden once kac tur bakilir


class Cancelled(Exception):
    pass


class Run(object):
    def __init__(self, pid, name, method, use_dns, auto=True):
        self.pid, self.name, self.method, self.use_dns, self.auto = pid, name, desync.full_method(method), use_dns, auto


class Engine(object):
    def __init__(self, store, fw=None, proxy=None, forwarder=None):
        self.store = store
        self.fw = fw
        self.proxy = proxy
        self.fwd = forwarder
        self.lock = threading.RLock()
        self.gen = 0
        self.state = OFF
        self.status = "Kapalı"
        self.sub = "Açmak için düğmeye bas"
        self.profile = None
        self.results = []
        self.isp = {"isp": "", "asn": "", "ip": ""}
        self.active = None
        self.watch_ok = 0
        if self.fwd is not None:
            self.fwd.on_ips = self._learned

    # ---------------------------------------------------- disariya acik

    def snapshot(self):
        with self.lock:
            return {"state": self.state, "status": self.status, "sub": self.sub,
                    "profile": self.profile, "results": [r.to_dict() for r in self.results],
                    "isp": dict(self.isp), "firewall": self.fw.name if self.fw else "yok",
                    "stats": dict(self.proxy.stats) if self.proxy else {}}

    def start(self, wait_network=False):
        with self.lock:
            self.gen += 1
            gen = self.gen
            self._set(gen, WORKING, "Bağlanıyor", "Hazırlanıyor")
        t = threading.Thread(target=self._thread, args=(gen, wait_network), name="engine")
        t.daemon = True
        t.start()

    def stop(self, quiet=False):
        with self.lock:
            self.gen += 1
            self._teardown()
            self.state, self.status, self.sub = OFF, "Kapalı", "Açmak için düğmeye bas"
            self.profile, self.results = None, []
        if not quiet:
            log("Erişim kapatıldı")

    def toggle(self):
        if self.state in (ON, WORKING):
            self.stop()
        else:
            self.start()

    # ---------------------------------------------------- ic isleyis

    def _set(self, gen, state, status, sub):
        with self.lock:
            if gen != self.gen:
                raise Cancelled()
            self.state, self.status, self.sub = state, status, sub

    def _check(self, gen):
        if gen != self.gen:
            raise Cancelled()

    def _thread(self, gen, wait_network):
        self._guarded(gen, lambda: self._run(gen, wait_network))
        self._guarded(gen, lambda: self._watch(gen))

    def _guarded(self, gen, work):
        try:
            work()
        except Cancelled:
            pass
        except firewall.FirewallError as e:
            log("Güvenlik duvarı hatası: %s", e)
            with self.lock:
                if gen == self.gen:
                    self._teardown()
                    self.state, self.status, self.sub = ERROR, "Kural kurulamadı", str(e)[:200]
        except Exception as e:
            log("Beklenmeyen hata: %r", e)
            with self.lock:
                if gen == self.gen:
                    self._teardown()
                    self.state, self.status, self.sub = ERROR, "Hata", str(e)[:200]

    def _cfg(self):
        with self.store.lock:
            return json.loads(json.dumps(self.store.config))

    def upstreams_for(self, run, cfg):
        """Bu profilde sitelerin cozulecegi DNS sunuculari; None = sistemin DNS'i (degistirme)."""
        mode = cfg.get("dns", "auto")
        if mode == "yandex":
            return list(dns.YANDEX)
        if mode == "custom":
            return dns.parse_upstream(cfg.get("dns_custom", "")) or list(dns.YANDEX)
        if mode == "off":
            return None
        return list(dns.AUTO) if run.use_dns else None

    def build_runs(self, cfg):
        mode = cfg.get("mode", "auto")
        if mode == "custom":
            return [Run("custom", "Özel ayar", cfg.get("custom", {}), True, False)]
        if mode == "profile":
            p = desync.find_profile(cfg.get("profile")) or desync.PROFILES[0]
            return [Run(p[0], p[1], p[2], p[3], p[4])]
        runs = [Run(*p) for p in desync.PROFILES if p[4]]
        first = None
        asn = self.isp.get("asn") or self.store.get_state("last_asn", "")
        by_asn = self.store.get_state("profile_by_asn", {}) or {}
        for pid in (by_asn.get(asn), self.store.get_state("last_profile")):
            if pid:
                first = next((r for r in runs if r.pid == pid), None)
                if first is None:
                    p = desync.find_profile(pid)
                    first = Run(*p) if p else None
                if first:
                    break
        if first:
            runs = [first] + [r for r in runs if r.pid != first.pid]
        return runs

    def _run(self, gen, wait_network):
        clock = time.time()
        cfg = self._cfg()
        if wait_network and not self._wait_network(gen):
            return
        self._isp_lookup()
        self.watch_ok = 0
        targets = common.parse_hosts(cfg.get("targets") or [], 6) or list(common.DEFAULT_TARGETS)
        hosts = [common.CONTROL_HOST] + targets
        key = ",".join(targets)
        manual = cfg.get("mode") != "auto"
        runs = self.build_runs(cfg)

        first = runs[0]
        self._set(gen, WORKING, "Bağlanıyor", "Açılıyor: " + first.name)
        self._apply(gen, first, cfg)
        self._set(gen, ON, "Erişim açık", "Hızlı kontrol yapılıyor…")
        res = self._measure(first, hosts, cfg)
        self._check(gen)
        score, known = self._score(res), self._known(first.pid, key)
        if not manual and score < len(targets) and score < known and (score < 0 or known < 1 << 30):
            # Bu ayar daha once calisti ya da internetin kendisi cevap vermedi: cogu zaman hat o an yavastir.
            # Butun profilleri taramadan once daha sabirli bir kez daha bak.
            self._set(gen, ON, "Erişim açık", "Hat yavaş, bir daha bakılıyor…")
            again = self._measure(first, hosts, cfg, PATIENT_TIMEOUT)
            self._check(gen)
            if self._score(again) >= score:
                res, score = again, self._score(again)
            if not res[0].ok and not probe.raw_net_up():
                with self.lock:
                    self._check(gen)
                    self._teardown()
                self._set(gen, ERROR, "İnternet yok", "Gelince kendiliğinden açılacak")
                return
        if manual or score == len(targets) or (score > 0 and score >= known):
            self._accept(gen, first, res, clock, key, not manual)
            return

        self._set(gen, WORKING, "Daha uygun ayar aranıyor",
                  "%s: %d/%d site açıldı, diğer profiller deneniyor" % (first.name, max(0, score), len(targets)))
        best, best_score, best_res = (first if score > 0 else None), score, res
        any_control = res[0].ok
        for i, r in enumerate(runs[1:], 2):
            self._check(gen)
            self._set(gen, WORKING, "Daha uygun ayar aranıyor", "Profil %d/%d deneniyor: %s" % (i, len(runs), r.name))
            res = self._measure(r, hosts, cfg)
            any_control = any_control or res[0].ok
            s = self._score(res)
            if s == len(targets):
                self._apply(gen, r, cfg)
                self._accept(gen, r, res, clock, key, True)
                return
            if s > best_score:
                best, best_score, best_res = r, s, res
        if best is not None and best_score > 0:
            if best is not self.active:
                self._apply(gen, best, cfg)
            self._accept(gen, best, best_res, clock, key, True)
            return
        with self.lock:
            self._check(gen)
            self._teardown()
        if not any_control and not probe.tls_probe(common.CONTROL_HOST, None, None).ok:
            self._set(gen, ERROR, "İnternet yok", "Önce internet bağlantını kontrol et")
        else:
            self._set(gen, ERROR, "Çözüm bulunamadı",
                      "Test siteleri hiçbir profille açılmadı. Adresleri kontrol et ya da Gelişmiş'ten başka ayar dene.")

    def _wait_network(self, gen):
        """Sure siniri yok: Wi-Fi gec baglansa da kendiliginden acilir."""
        self._set(gen, WORKING, "Bağlanıyor", "İnternet bekleniyor")
        raw_only = 0
        while True:
            self._check(gen)
            if probe.tls_probe(common.CONTROL_HOST, None, None, 3.0).ok:
                return True
            # Hat var ama DNS bozuk: Yandex DNS yonlendirmesi bunu zaten duzeltir, bekleme
            raw_only = raw_only + 1 if probe.raw_net_up() else 0
            if raw_only >= 3:
                log("Hat var ama DNS cevap vermiyor, yine de açılıyor")
                return True
            self._sleep(gen, 2)

    def _sleep(self, gen, seconds):
        """Kapat'a basilinca hemen uyanan bekleme."""
        end = time.monotonic() + seconds
        while time.monotonic() < end:
            self._check(gen)
            time.sleep(min(0.25, max(0.0, end - time.monotonic())))
        self._check(gen)

    # ---------------------------------------------------- bekci

    def _watch_probe(self, run):
        """Kontrol sitesi + hedefler; her site proxy'nin o an kullandigi yontemle denenir."""
        cfg = self._cfg()
        targets = common.parse_hosts(cfg.get("targets") or [], 6) or list(common.DEFAULT_TARGETS)
        up = self.upstreams_for(run, cfg)
        learned = self.proxy.site_methods if self.proxy else {}
        return probe.probe_all([common.CONTROL_HOST] + targets, run.method, up, WATCH_TIMEOUT,
                               lambda h: None if h == common.CONTROL_HOST else learned.get(h, run.method))

    def _refresh_line(self):
        """Hat degisti ya da takildi: eski DNS cevaplari ve ogrenilen yontemler birakilir."""
        if self.fwd:
            self.fwd.clear_cache()
        if self.proxy:
            self.proxy.forget()
        dns.flush_system_cache()

    def _show(self, gen, status, sub, results=None):
        with self.lock:
            self._check(gen)
            self.status, self.sub = status, sub
            if results is not None:
                self.results = results

    def _watch(self, gen):
        fails = partial = 0
        net_down = False
        since_error = time.monotonic()
        wait = WATCH_OK
        while True:
            self._check(gen)
            if self.state == ERROR:
                fast = self.status == "İnternet yok"
                self._sleep(gen, ERROR_RETRY_FAST)
                if time.monotonic() - since_error >= (0 if fast else ERROR_RETRY_SLOW) and probe.raw_net_up():
                    log("Bekçi: hata durumundan tekrar bağlanılıyor")
                    self._restart(gen)
                    return
                continue
            self._sleep(gen, wait)
            run = self.active
            if run is None:
                return
            if self.fw and not self.fw.intact():
                # Yoklama kurallardan gecmez, bunu goremez: siteler kullanicida kapanir ama bekci acik sanirdi
                log("Bekçi: güvenlik duvarı kuralları silinmiş, yeniden kuruluyor")
                self._apply(gen, run, self._cfg())
            res = self._watch_probe(run)
            self._check(gen)
            ok, total = sum(1 for r in res[1:] if r.ok), len(res) - 1
            why = ", ".join("%s: %s" % (r.host, r.detail) for r in res if not r.ok)
            if res[0].ok and ok >= self.watch_ok:
                if fails or partial or net_down or ok > self.watch_ok:
                    log("Bekçi: bağlantı normale döndü")
                    self._show(gen, "Erişim açık" if ok == total else "Kısmen açık",
                               "%d/%d test sitesi açık · bağlantı toparlandı" % (ok, total), res[1:])
                fails = partial = 0
                net_down = False
                self.watch_ok = ok
                wait = WATCH_OK
            elif not res[0].ok and not probe.raw_net_up():
                if not net_down:
                    net_down = True
                    log("Bekçi: internet kesildi (%s), geri gelmesi bekleniyor", why)
                    self._show(gen, "İnternet kesildi", "Geri gelince kendiliğinden toparlanacak")
                wait = WATCH_RETRY
            elif net_down:
                # Hat dondu ama siteler acilmadi: baska bir hat olabilir, eskisinden kalanlari birak ve hemen bak
                net_down = False
                fails = 1
                self._refresh_line()
                wait = 1.0
            elif res[0].ok and ok > 0 and not fails:
                partial += 1
                log("Bekçi: bazı siteler kapalı, tur %d: %s", partial, why)
                wait = WATCH_RETRY * 2
                if partial == PARTIAL_PATIENCE - 1:
                    self._refresh_line()
                elif partial >= PARTIAL_PATIENCE:
                    # Ayar calisiyor, sorun buyuk ihtimalle sitede: calisan baglantilari bozma
                    partial, self.watch_ok, wait = 0, ok, WATCH_OK
                    self._show(gen, "Kısmen açık", "%d/%d test sitesi açık · %s cevap vermiyor" % (
                        ok, total, ", ".join(r.host for r in res[1:] if not r.ok)), res[1:])
            else:
                fails += 1
                log("Bekçi: sorun %d/3: %s", fails, why)
                wait = WATCH_RETRY
                if fails == 2:
                    self._show(gen, "Bağlantı toparlanıyor", "DNS ve yöntemler yenileniyor…")
                    self._refresh_line()
                elif fails >= 3:
                    log("Bekçi: en uygun ayar baştan aranıyor")
                    self._restart(gen)
                    return

    def _restart(self, gen):
        """Bekcinin yeniden baslatmasi: kullanici bu arada kapattiysa dokunma."""
        with self.lock:
            self._check(gen)
            self.start()

    def _measure(self, run, hosts, cfg, timeout=probe.PROBE_TIMEOUT):
        t0 = time.time()
        up = self.upstreams_for(run, cfg)
        # Kontrol sitesi (google) hilesiz de acilmali; hileli test sonucu yaniltmasin
        res = probe.probe_all(hosts, run.method, up, timeout, lambda h: None if h == hosts[0] else run.method)
        log("    %s (%d ms): %s", run.pid, int((time.time() - t0) * 1000),
            ", ".join("%s:%s" % (r.host, "ok" if r.ok else r.detail) for r in res))
        return res

    @staticmethod
    def _score(res):
        return sum(1 for r in res[1:] if r.ok) if res[0].ok else -1

    def _known(self, pid, key):
        v = (self.store.get_state("scores", {}) or {}).get(pid)
        if not v or "|" not in v:
            return 1 << 30
        n, k = v.split("|", 1)
        try:
            return int(n) if k == key else 1 << 30
        except ValueError:
            return 1 << 30

    def _accept(self, gen, run, res, clock, key, remember):
        self._check(gen)
        tres = res[1:]
        ok = sum(1 for r in tres if r.ok)
        if remember:
            self.store.set_state("last_profile", run.pid)
            scores = self.store.get_state("scores", {}) or {}
            scores[run.pid] = "%d|%s" % (ok, key)
            self.store.set_state("scores", scores)
            if self.isp.get("asn"):
                by_asn = self.store.get_state("profile_by_asn", {}) or {}
                by_asn[self.isp["asn"]] = run.pid
                self.store.set_state("profile_by_asn", by_asn)
                self.store.set_state("last_asn", self.isp["asn"])
        text = ("Erişim açık" if ok == len(tres) else "İnternet yanıt vermiyor" if not res[0].ok
                else "Açık, siteler açılmadı" if ok == 0 else "Kısmen açık")
        with self.lock:
            self._check(gen)
            self.watch_ok = ok
            self.results = tres
            self.state, self.status = ON, text
            self.sub = "%d/%d test sitesi açık · %.1f sn'de bağlandı" % (ok, len(tres), time.time() - clock)
        log("Kabul: %s (%d/%d)", run.name, ok, len(tres))

    def _apply(self, gen, run, cfg):
        """Profili sisteme uygular: proxy yontemi, DNS, guvenlik duvari kurallari."""
        up = self.upstreams_for(run, cfg)
        list_only = bool(cfg.get("list_only", True))
        sites = common.parse_hosts(cfg.get("sites") or [], 500) or list(common.DEFAULT_SITES)
        dns_redirect = up is not None or list_only
        with self.lock:
            self._check(gen)
            if self.proxy:
                self.proxy.configure(run.method, list_only, sites, cfg.get("mode") == "auto")
                self.proxy.resolve4 = self._resolve4
            if self.fwd:
                self.fwd.clear_cache()
                self.fwd.upstreams = up if up is not None else dns.system_upstreams()
                self.fwd.watch = sites
            if self.fw:
                self.fw.setup(dns_redirect, list_only, bool(cfg.get("quic_block", True)))
            self.active = run
            self.profile = {"id": run.pid, "name": run.name, "method": desync.describe(run.method),
                            "dns": "OpenDNS + Quad9" if up == dns.AUTO else "Yandex 1253" if up == dns.YANDEX else ("özel" if up else "sistem")}
        log("Profil uygulandı: %s [%s] DNS=%s, %s", run.name, desync.describe(run.method),
            self.profile["dns"], "sadece listedekiler" if list_only else "tüm siteler")
        dns.flush_system_cache()
        if list_only:
            t = threading.Thread(target=self._preresolve, args=(gen, sites, self.fwd.upstreams if self.fwd else up))
            t.daemon = True
            t.start()

    def _resolve4(self, host):
        """Sitenin IPv4 adresleri; DNS yonlendiricinin onbelleginden, yoksa sistemden."""
        fwd = self.fwd
        if fwd is None:
            return dns.resolve(host, None)
        return [ip for ip, _ in dns.answer_ips(fwd.answer(dns.build_query(host)[1]) or b"") if ":" not in ip]

    def _preresolve(self, gen, sites, upstreams):
        names = []
        for d in sites:
            for n in [d, "www." + d] + EXTRA_NAMES.get(d, []):
                if n not in names:
                    names.append(n)
        for n in names:
            if gen != self.gen:
                return
            ips = dns.resolve(n, upstreams, 1.5, v6=True)
            if ips:
                self._learned(ips)

    def _learned(self, ips):
        if self.fw is not None:
            self.fw.add_targets(ips)

    def _teardown(self):
        if self.fw:
            try:
                self.fw.teardown()
            except Exception as e:
                log("Kurallar kaldırılamadı: %s", e)
        self.active = None

    def _isp_lookup(self):
        def work():
            try:
                from urllib.request import urlopen
                with urlopen("http://ip-api.com/json/?fields=status,isp,org,as,query", timeout=4) as r:
                    j = json.loads(r.read().decode("utf-8"))
                if j.get("status") == "success":
                    asn = (j.get("as") or "").split(" ")[0]
                    with self.lock:
                        self.isp = {"isp": j.get("isp") or j.get("org") or "", "asn": asn, "ip": j.get("query", "")}
                    if asn:
                        self.store.set_state("last_asn", asn)
            except Exception as e:
                log("Sağlayıcı bilgisi alınamadı: %s", e)
        if not self.isp.get("isp"):
            t = threading.Thread(target=work)
            t.daemon = True
            t.start()
