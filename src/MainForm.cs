using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace XRNet
{
    internal sealed class MainForm : Form
    {
        private const string GlyphShield = "", GlyphBolt = "", GlyphLog = "", GlyphPin = "",
            GlyphMin = "", GlyphClose = "", GlyphGlobe = "", GlyphGear = "", GlyphCheck = "";

        private readonly DpiEngine engine = new DpiEngine();
        private readonly SpeedTest speed = new SpeedTest();
        private readonly bool startHidden;
        private readonly bool previewMode;
        private bool pinned;
        private bool exiting;
        private bool initialized;

        private const string PinInfo =
            "XR Net bilgisayar açılışına sistem düzeyinde (yönetici yetkisiyle, UAC sormadan) eklenir:\n\n" +
            "•  Uygulama Program Files\\XR Net klasörüne kopyalanır.\n" +
            "•  Windows açılınca arka planda başlar, görev çubuğunda hiç görünmez.\n" +
            "•  Logosu sadece sağ alttaki gizli simgeler okunda (^) durur; tıklayınca pencere açılır.\n" +
            "•  \"Otomatik aç\" açıksa erişim de kendiliğinden açılır.\n\n" +
            "X'e basınca uygulama kapanmaz, tepsiye iner. Tamamen kapatmak için tepsideki simgeye sağ tıklayıp Çıkış'ı seç.";

        private const string TargetsTip =
            "XR Net Discord'u, Roblox'u veya başka bir uygulamayı açıp kapatmaz.\n" +
            "Bu adreslere sadece 2-3 saniyelik bir HTTPS bağlantı testi (DNS + TLS el sıkışması) yapar;\n" +
            "sayfa indirmez. Hangi siteler sende açılmıyorsa onları yaz (virgülle, en fazla 6).";

        private readonly ToolTip tip = new ToolTip { InitialDelay = 250, AutoPopDelay = 15000, ReshowDelay = 100 };
        private NotifyIcon tray;
        private ToolStripMenuItem trayToggle;
        private Image logo;

        private Panel sidebar, titleBar, content;
        private readonly List<NavItem> navs = new List<NavItem>();
        private readonly List<Panel> pages = new List<Panel>();
        private Label titleLbl;
        private GlyphButton pinBtn;

        // Erişim sayfası
        private GoButton goBtn;
        private Label statusLbl, subLbl;
        private InfoCard ispCard, profileCard, sitesCard;
        private TextBox targetsBox;
        private Toggle autoToggle;

        // Hızlandırma sayfası
        private Gauge gauge;
        private StatCell pingCell, downCell, upCell;
        private PillButton measureBtn, boostBtn, revertBtn;
        private TweakList tweakList;
        private Label tweakHeader, tweakSub;
        private bool tweaksBusy;

        // Gelişmiş sayfası
        private PillButton[] modeBtns;
        private ConnectMode advMode;
        private Label modeDesc, cmdPreview, advMsg, extrasNote;
        private DarkCombo profileCombo, dnsCombo;
        private TextBox customBox, dnsAddrBox, dnsPortBox, blackBox;
        private Toggle quicToggle, payloadToggle, blackToggle;
        private PillButton flagBtn;
        private ContextMenuStrip flagMenu;
        private bool advLoading;

        // Günlük sayfası
        private TextBox logBox;
        private string lastNotified = "";

        public MainForm(bool startHidden, bool previewMode)
        {
            this.startHidden = startHidden;
            this.previewMode = previewMode;
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) Theme.Scale = g.DpiX / 96f;

            Text = AppPaths.AppName;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.F(9f);
            AutoScaleMode = AutoScaleMode.None;
            ClientSize = new Size(Theme.S(860), Theme.S(520));
            DoubleBuffered = true;

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.logo.ico"))
                if (s != null) Icon = new Icon(s);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.logo256.png"))
                if (s != null) logo = Image.FromStream(new MemoryStream(ReadAll(s)));

            BuildChrome();
            BuildAccessPage();
            BuildBoostPage();
            BuildAdvancedPage();
            BuildLogPage();
            BuildTray();
            SelectPage(0);
            // Uygulama görev çubuğunda hiç görünmez; sadece sağ alttaki tepsi simgesi (gizli simgeler oku) kalır.
            ShowInTaskbar = previewMode;

            engine.Changed += () => Ui(UpdateDpiUi);
            speed.Changed += () => Ui(UpdateSpeedUi);
            Log.Added += line => Ui(() => AppendLog(line));

            pinned = !previewMode && Settings.Store.GetBool("pinned", false);
            ApplyPinnedUi();
            UpdateDpiUi();
            UpdateSpeedUi();
        }

        private static byte[] ReadAll(Stream s) { var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }

        private void Ui(Action a)
        {
            if (IsDisposed) return;
            if (!IsHandleCreated) return;
            try { BeginInvoke(a); } catch (InvalidOperationException) { }
        }

        // ---------------- Pencere çerçevesi ----------------

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000;            // CS_DROPSHADOW
                cp.Style |= 0x20000 | 0x80000;       // WS_MINIMIZEBOX | WS_SYSMENU: görev çubuğundan küçültme çalışsın
                return cp;
            }
        }

        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        private void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            ReleaseCapture();
            SendMessage(Handle, 0xA1, (IntPtr)2, IntPtr.Zero); // WM_NCLBUTTONDOWN, HTCAPTION
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        private void BuildChrome()
        {
            sidebar = new Panel { BackColor = Theme.Side, Location = new Point(1, 1), Size = new Size(Theme.S(84), ClientSize.Height - 2) };
            sidebar.Paint += (s, e) =>
            {
                Theme.Hq(e.Graphics);
                if (logo != null)
                {
                    int ls = Theme.S(42);
                    e.Graphics.DrawImage(logo, new Rectangle((sidebar.Width - ls) / 2, Theme.S(16), ls, ls));
                }
                Theme.Draw(e.Graphics, "v1.1", Theme.F(7f), Theme.Line, new RectangleF(0, sidebar.Height - Theme.S(26), sidebar.Width, Theme.S(18)));
            };
            sidebar.MouseDown += DragWindow;
            Controls.Add(sidebar);

            string[][] items = { new[] { GlyphShield, "Erişim" }, new[] { GlyphBolt, "Hızlandır" }, new[] { GlyphGear, "Gelişmiş" }, new[] { GlyphLog, "Günlük" } };
            for (int i = 0; i < items.Length; i++)
            {
                int idx = i;
                var n = new NavItem(items[i][0], items[i][1])
                {
                    Location = new Point(0, Theme.S(84) + i * Theme.S(74)),
                    Size = new Size(sidebar.Width, Theme.S(70))
                };
                n.Click += (s, e) => SelectPage(idx);
                navs.Add(n);
                sidebar.Controls.Add(n);
            }

            int left = sidebar.Right;
            titleBar = new Panel { BackColor = Theme.Bg, Location = new Point(left, 1), Size = new Size(ClientSize.Width - left - 1, Theme.S(46)) };
            titleBar.MouseDown += DragWindow;
            Controls.Add(titleBar);

            titleLbl = new Label
            {
                Text = "XR Net", Font = Theme.F(11f, true), ForeColor = Theme.Text, AutoSize = false,
                Location = new Point(Theme.S(20), 0), Size = new Size(Theme.S(380), titleBar.Height), TextAlign = ContentAlignment.MiddleLeft
            };
            titleLbl.MouseDown += DragWindow;
            titleBar.Controls.Add(titleLbl);

            var close = new GlyphButton(GlyphClose, null) { Danger = true, BackColor = Theme.Bg, Size = new Size(Theme.S(46), titleBar.Height) };
            close.Location = new Point(titleBar.Width - close.Width, 0);
            close.Click += (s, e) => Close();
            tip.SetToolTip(close, "Tepsiye gizle (arka planda çalışmaya devam eder).\nTamamen kapatmak için tepsideki simgeye sağ tık > Çıkış.");
            var min = new GlyphButton(GlyphMin, null) { BackColor = Theme.Bg, Size = new Size(Theme.S(46), titleBar.Height) };
            min.Location = new Point(close.Left - min.Width, 0);
            min.Click += (s, e) => HideToTray();
            tip.SetToolTip(min, "Tepsiye küçült");
            pinBtn = new GlyphButton(GlyphPin, "Başlangıca sabitle") { BackColor = Theme.Bg, Size = new Size(Theme.S(170), titleBar.Height) };
            pinBtn.Location = new Point(min.Left - pinBtn.Width - Theme.S(6), 0);
            pinBtn.Click += (s, e) => TogglePin();
            titleBar.Controls.Add(close); titleBar.Controls.Add(min); titleBar.Controls.Add(pinBtn);

            content = new Panel { BackColor = Theme.Bg, Location = new Point(left, titleBar.Bottom), Size = new Size(titleBar.Width, ClientSize.Height - titleBar.Bottom - 1) };
            Controls.Add(content);
        }

        private Panel NewPage()
        {
            var p = new Panel { BackColor = Theme.Bg, Dock = DockStyle.Fill, Visible = false };
            content.Controls.Add(p);
            pages.Add(p);
            return p;
        }

        private void SelectPage(int idx)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == idx;
                navs[i].Selected = i == idx;
            }
            string[] titles = { "Erişim", "Ağ hızlandırma", "Gelişmiş GoodbyeDPI ayarları", "Günlük" };
            titleLbl.Text = "XR Net  ·  " + titles[idx];
            if (idx == 1 && !tweaksBusy && TweakManager.All.All(t => t.Status == TweakStatus.Unknown)) RefreshTweaks();
        }

        private static Label NewLabel(string text, Font f, Color c, ContentAlignment align)
        {
            return new Label { Text = text, Font = f, ForeColor = c, BackColor = Theme.Bg, AutoSize = false, TextAlign = align };
        }

        // ---------------- Erişim sayfası ----------------

        private void BuildAccessPage()
        {
            var p = NewPage();
            int W = content.Width;

            goBtn = new GoButton { Size = new Size(Theme.S(236), Theme.S(236)) };
            goBtn.Location = new Point((W - goBtn.Width) / 2, Theme.S(2));
            goBtn.Click += (s, e) => OnGoClicked();
            p.Controls.Add(goBtn);

            statusLbl = NewLabel("Kapalı", Theme.F(15f, true), Theme.Text, ContentAlignment.MiddleCenter);
            statusLbl.SetBounds(0, goBtn.Bottom, W, Theme.S(32));
            subLbl = NewLabel("", Theme.F(9f), Theme.Muted, ContentAlignment.MiddleCenter);
            subLbl.SetBounds(Theme.S(20), statusLbl.Bottom, W - Theme.S(40), Theme.S(22));
            p.Controls.Add(statusLbl); p.Controls.Add(subLbl);

            int gap = Theme.S(12), x0 = Theme.S(24);
            int cw = (W - x0 * 2 - gap * 2) / 3, cy = subLbl.Bottom + Theme.S(12), ch = Theme.S(66);
            ispCard = new InfoCard(GlyphGlobe, "Sağlayıcı") { Bounds = new Rectangle(x0, cy, cw, ch) };
            profileCard = new InfoCard(GlyphGear, "Profil") { Bounds = new Rectangle(x0 + cw + gap, cy, cw, ch) };
            sitesCard = new InfoCard(GlyphCheck, "Test siteleri") { Bounds = new Rectangle(x0 + (cw + gap) * 2, cy, cw, ch) };
            tip.SetToolTip(sitesCard, "Bu siteler HTTPS ile gerçekten açılabiliyor mu diye test edilir.");
            p.Controls.Add(ispCard); p.Controls.Add(profileCard); p.Controls.Add(sitesCard);

            int ry = cy + ch + Theme.S(16);
            var lbl = NewLabel("Açılmayan siteler", Theme.F(8.75f, true), Theme.Muted, ContentAlignment.MiddleLeft);
            lbl.SetBounds(x0, ry, Theme.S(130), Theme.S(32));
            p.Controls.Add(lbl);

            var boxHost = new Panel { BackColor = Theme.Card, Bounds = new Rectangle(lbl.Right, ry, Theme.S(380), Theme.S(32)), Padding = new Padding(Theme.S(12), Theme.S(8), Theme.S(10), 0) };
            boxHost.Paint += (s, e) => { using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, boxHost.Width - 1, boxHost.Height - 1); };
            targetsBox = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Font = Theme.F(9.5f), Dock = DockStyle.Fill };
            targetsBox.Text = previewMode ? DpiEngine.DefaultTargets : Settings.Store.Get("targets", DpiEngine.DefaultTargets);
            boxHost.Controls.Add(targetsBox);
            p.Controls.Add(boxHost);
            tip.SetToolTip(targetsBox, TargetsTip);
            tip.SetToolTip(lbl, TargetsTip);

            var save = new PillButton("Kaydet", false) { Bounds = new Rectangle(boxHost.Right + Theme.S(10), ry, Theme.S(96), Theme.S(32)) };
            save.Click += (s, e) => SaveTargets();
            p.Controls.Add(save);

            autoToggle = new Toggle("Bilgisayar açılınca erişimi otomatik aç") { Bounds = new Rectangle(x0, ry + Theme.S(44), Theme.S(330), Theme.S(26)) };
            autoToggle.Checked = previewMode || Settings.Store.GetBool("autoConnect", true);
            autoToggle.CheckedChanged += (s, e) => Settings.Store.SetBool("autoConnect", autoToggle.Checked);
            tip.SetToolTip(autoToggle, "Başlangıca sabitliyken, Windows açılışında son çalışan profil test edilip erişim otomatik açılır.");
            p.Controls.Add(autoToggle);

            var hint = NewLabel("Uygulama açmaz, sadece 2-3 sn'lik bağlantı testi yapar.", Theme.F(8f), Theme.Muted, ContentAlignment.MiddleRight);
            tip.SetToolTip(hint, TargetsTip);
            hint.SetBounds(autoToggle.Right, ry + Theme.S(44), W - autoToggle.Right - x0, Theme.S(26));
            p.Controls.Add(hint);
        }

        private void SaveTargets()
        {
            var hosts = DpiEngine.ParseHosts(targetsBox.Text);
            if (hosts.Count == 0)
            {
                DarkDialog.Ask(this, "Geçersiz liste", "En az bir site adresi yaz. Örnek: discord.com, roblox.com", "Tamam", null);
                return;
            }
            targetsBox.Text = string.Join(", ", hosts);
            Settings.Store.Set("targets", targetsBox.Text);
            Log.Info("Test siteleri: {0}", targetsBox.Text);
            subLbl.Text = "Site listesi kaydedildi. Yeni ayar için erişimi kapatıp tekrar aç.";
        }

        private void OnGoClicked()
        {
            if (previewMode) return;
            switch (engine.State)
            {
                case DpiState.Working: engine.Cancel(); break;
                case DpiState.On: engine.Stop(); break;
                default:
                    if (targetsBox.Text.Trim().Length > 0 && targetsBox.Text != Settings.Store.Get("targets", DpiEngine.DefaultTargets))
                        SaveTargets();
                    if (!ResolveLegacyService()) return;
                    engine.Start(false);
                    break;
            }
        }

        /// <summary>Eski GoodbyeDPI servisi çalışıyorsa kullanıcıya sorup durdurur. false: başlatma iptal.</summary>
        private bool ResolveLegacyService()
        {
            if (!DpiEngine.LegacyServiceInstalled()) return true;
            if (!DarkDialog.Ask(this, "Eski GoodbyeDPI servisi kurulu",
                "Bilgisayarında önceden .cmd ile sistem başlangıcına kurulmuş bir GoodbyeDPI servisi var. XR Net ile aynı anda çalışırsa ikisi çakışır ve siteler açılmayabilir.\n\n" +
                "Servis durdurulup sistemden kaldırılsın mı? Önce ayarı ProgramData\\XRNet klasörüne .reg olarak yedeklenir; istersen çift tıklayıp geri kurabilirsin.",
                "Kaldır ve devam et", "Vazgeç")) return false;
            try { DpiEngine.RemoveLegacyService(); return true; }
            catch (Exception ex)
            {
                DarkDialog.Ask(this, "Servis durdurulamadı", ex.Message, "Tamam", null);
                return false;
            }
        }

        private void UpdateDpiUi()
        {
            switch (engine.State)
            {
                case DpiState.Working: goBtn.Mode = GoMode.Busy; goBtn.MainText = "DUR"; goBtn.SubText = "taranıyor"; break;
                case DpiState.On: goBtn.Mode = GoMode.On; goBtn.MainText = "KAPAT"; goBtn.SubText = "● aktif"; break;
                case DpiState.Error: goBtn.Mode = GoMode.Error; goBtn.MainText = "AÇ"; goBtn.SubText = "tekrar dene"; break;
                default: goBtn.Mode = GoMode.Idle; goBtn.MainText = "AÇ"; goBtn.SubText = "otomatik"; break;
            }
            goBtn.Invalidate();
            statusLbl.Text = engine.StatusText;
            bool healing = engine.State == DpiState.On && (engine.StatusText == "İnternet kesildi" || engine.StatusText == "Bağlantı toparlanıyor");
            statusLbl.ForeColor = healing ? Theme.Amber : engine.State == DpiState.On ? Theme.Green : engine.State == DpiState.Error ? Theme.Red : Theme.Text;
            subLbl.Text = engine.SubText;

            var isp = engine.Isp;
            ispCard.Set(isp.Asn == "unknown" ? "Henüz tespit edilmedi" : isp.Name, Theme.Text);
            var prof = engine.ActiveProfile;
            profileCard.Set(prof != null ? prof.Name : (engine.State == DpiState.Working ? "Aranıyor…" : "—"), prof != null ? Theme.Cyan : Theme.Muted);
            tip.SetToolTip(profileCard, engine.ActiveArgs != null ? "goodbyedpi.exe " + engine.ActiveArgs : "Henüz çalışan profil yok");
            var probe = engine.LastProbe;
            if (probe.Count == 0) sitesCard.Set("Test edilmedi", Theme.Muted);
            else
            {
                int ok = probe.Count(r => r.Ok);
                sitesCard.Set(string.Format("{0}/{1} açılıyor", ok, probe.Count), ok == probe.Count ? Theme.Green : ok == 0 ? Theme.Red : Theme.Amber);
                tip.SetToolTip(sitesCard, string.Join("\n", probe.Select(r => (r.Ok ? "✓ " : "✗ ") + r.Host + (r.Ok ? "" : "  (" + r.Detail + ")"))));
            }

            if (tray != null)
            {
                string t = "XR Net — " + engine.StatusText;
                tray.Text = t.Length > 63 ? t.Substring(0, 63) : t;
                trayToggle.Text = engine.State == DpiState.On ? "Erişimi kapat" : engine.State == DpiState.Working ? "Taramayı durdur" : "Erişimi aç";
            }
            // Pencere gizliyken sadece sonuç değişince bildir (ara adımlarda balon yağmuru olmasın)
            bool final = engine.State == DpiState.Error || (engine.State == DpiState.On && !engine.SubText.EndsWith("…"));
            string key = engine.State + "|" + engine.StatusText;
            if (final && key != lastNotified)
            {
                lastNotified = key;
                // Pencere gizliyken başarı bildirimi yok; sadece hata olursa haber ver
                if (!Visible && tray != null && engine.State == DpiState.Error)
                    tray.ShowBalloonTip(3000, "XR Net", engine.StatusText + (engine.SubText.Length > 0 ? "\n" + engine.SubText : ""),
                        engine.State == DpiState.Error ? ToolTipIcon.Warning : ToolTipIcon.Info);
            }
            else if (!final) lastNotified = "";
        }

        // ---------------- Hızlandırma sayfası ----------------

        private void BuildBoostPage()
        {
            var p = NewPage();
            int colW = Theme.S(320), x0 = Theme.S(16);

            gauge = new Gauge { Bounds = new Rectangle(x0, Theme.S(4), colW, Theme.S(262)) };
            p.Controls.Add(gauge);

            int cellW = colW / 3, cy = gauge.Bottom + Theme.S(2);
            pingCell = new StatCell("PING", "ms", Theme.Amber) { Bounds = new Rectangle(x0, cy, cellW, Theme.S(60)) };
            downCell = new StatCell("İNDİRME", "Mbps", Theme.Cyan) { Bounds = new Rectangle(x0 + cellW, cy, cellW, Theme.S(60)) };
            upCell = new StatCell("YÜKLEME", "Mbps", Color.FromArgb(232, 121, 249)) { Bounds = new Rectangle(x0 + cellW * 2, cy, cellW, Theme.S(60)) };
            p.Controls.Add(pingCell); p.Controls.Add(downCell); p.Controls.Add(upCell);

            measureBtn = new PillButton("HIZ ÖLÇ", true) { Size = new Size(Theme.S(190), Theme.S(40)) };
            measureBtn.Location = new Point(x0 + (colW - measureBtn.Width) / 2, pingCell.Bottom + Theme.S(12));
            measureBtn.Click += (s, e) => { if (!previewMode) speed.Start(); };
            p.Controls.Add(measureBtn);
            var srv = NewLabel("Sunucu: Cloudflare (en yakın)", Theme.F(7.5f), Theme.Line, ContentAlignment.MiddleCenter);
            srv.SetBounds(x0, measureBtn.Bottom + Theme.S(4), colW, Theme.S(18));
            p.Controls.Add(srv);

            // Ayırıcı çizgi
            int rx = x0 + colW + Theme.S(18);
            var sep = new Panel { BackColor = Theme.Card, Bounds = new Rectangle(rx - Theme.S(10), Theme.S(14), 1, content.Height - Theme.S(28)) };
            p.Controls.Add(sep);

            int rw = content.Width - rx - Theme.S(20);
            tweakHeader = NewLabel("Ağ ayarları kontrol ediliyor…", Theme.F(10.5f, true), Theme.Text, ContentAlignment.MiddleLeft);
            tweakHeader.SetBounds(rx, Theme.S(6), rw, Theme.S(24));
            tweakSub = NewLabel("Ayarın üstüne gel: ne işe yaradığını gösterir.", Theme.F(8f), Theme.Muted, ContentAlignment.MiddleLeft);
            tweakSub.SetBounds(rx, tweakHeader.Bottom, rw, Theme.S(18));
            p.Controls.Add(tweakHeader); p.Controls.Add(tweakSub);

            // 35 ayar ekrana sığmaz: liste düğmelerin üstüne kadar uzanır ve kayar.
            int by = content.Height - Theme.S(52);
            int listTop = tweakSub.Bottom + Theme.S(6);
            tweakList = new TweakList(tip) { Bounds = new Rectangle(rx, listTop, rw, by - Theme.S(8) - listTop) };
            tweakList.SetItems(TweakManager.All);
            p.Controls.Add(tweakList);

            boostBtn = new PillButton("HIZLANDIR", true) { Bounds = new Rectangle(rx, by, Theme.S(200), Theme.S(38)) };
            boostBtn.Click += (s, e) => ApplyTweaks();
            revertBtn = new PillButton("Geri al", false) { Bounds = new Rectangle(boostBtn.Right + Theme.S(10), by, Theme.S(110), Theme.S(38)) };
            revertBtn.Click += (s, e) => RevertTweaks();
            tip.SetToolTip(boostBtn, "Sadece eksik ayarları uygular. Her ayarın önceki hali yedeklenir.");
            tip.SetToolTip(revertBtn, "XR Net'in değiştirdiği ayarları ilk hallerine döndürür.");
            p.Controls.Add(boostBtn); p.Controls.Add(revertBtn);
        }

        private void RefreshTweaks()
        {
            RunTweakJob(() => { TweakManager.Refresh(); return -1; }, null);
        }

        private void ApplyTweaks()
        {
            if (previewMode || tweaksBusy) return;
            int missing = TweakManager.Usable.Count(t => t.Status != TweakStatus.Applied);
            if (missing == 0) { tweakSub.Text = "Tüm ayarlar zaten yapılmış, yapacak bir şey yok."; return; }
            if (!DarkDialog.Ask(this, "Ağı hızlandır",
                string.Format("{0} eksik ayar uygulanacak. Her ayarın şu anki hali yedeklenir, \"Geri al\" ile tek tıkla eski haline dönebilirsin.\n\nBazı ayarlar bilgisayar yeniden başlayınca tam etkili olur.", missing),
                "Uygula", "Vazgeç")) return;
            RunTweakJob(TweakManager.ApplyMissing, n => string.Format("{0} ayar uygulandı. Tam etki için bilgisayarı yeniden başlat.", n));
        }

        private void RevertTweaks()
        {
            if (previewMode || tweaksBusy) return;
            if (!TweakManager.HasBackup()) { tweakSub.Text = "Geri alınacak bir değişiklik yok."; return; }
            if (!DarkDialog.Ask(this, "Ayarları geri al", "XR Net'in değiştirdiği tüm ağ ayarları ilk hallerine döndürülecek.", "Geri al", "Vazgeç")) return;
            RunTweakJob(TweakManager.RestoreAll, n => string.Format("{0} ayar eski haline döndü. Tam etki için yeniden başlat.", n));
        }

        private void RunTweakJob(Func<int> job, Func<int, string> done)
        {
            tweaksBusy = true;
            boostBtn.Enabled = revertBtn.Enabled = false;
            tweakHeader.Text = "Ağ ayarları kontrol ediliyor…";
            Task.Run(job).ContinueWith(t => Ui(() =>
            {
                tweaksBusy = false;
                UpdateTweakUi();
                if (t.IsFaulted) tweakSub.Text = "Hata: " + t.Exception.GetBaseException().Message;
                else if (done != null) tweakSub.Text = done(t.Result);
            }));
        }

        private void UpdateTweakUi()
        {
            int ok = TweakManager.Usable.Count(t => t.Status == TweakStatus.Applied);
            int total = TweakManager.Usable.Count();
            tweakHeader.Text = ok == total ? string.Format("Ağın tam ayarlı  ·  {0}/{1}", ok, total)
                                           : string.Format("{0} ayar eksik  ·  {1}/{2} hazır", total - ok, ok, total);
            tweakHeader.ForeColor = ok == total ? Theme.Green : Theme.Text;
            boostBtn.Text = ok == total ? "HEPSİ HAZIR" : string.Format("HIZLANDIR ({0})", total - ok);
            boostBtn.Enabled = ok != total;
            revertBtn.Enabled = TweakManager.HasBackup();
            boostBtn.Invalidate(); revertBtn.Invalidate();
            tweakList.Invalidate();
        }

        private void UpdateSpeedUi()
        {
            switch (speed.Phase)
            {
                case SpeedPhase.Ping: gauge.Caption = "PING ÖLÇÜLÜYOR"; gauge.UploadColors = false; gauge.Value = 0; break;
                case SpeedPhase.Download: gauge.Caption = "İNDİRME"; gauge.UploadColors = false; gauge.Value = speed.LiveMbps; break;
                case SpeedPhase.Upload: gauge.Caption = "YÜKLEME"; gauge.UploadColors = true; gauge.Value = speed.LiveMbps; break;
                case SpeedPhase.Done: gauge.Caption = "İNDİRME SONUCU"; gauge.UploadColors = false; gauge.Value = speed.DownMbps; break;
                case SpeedPhase.Failed: gauge.Caption = "ÖLÇÜLEMEDİ"; gauge.Value = 0; break;
                default: gauge.Caption = "HAZIR"; gauge.Value = 0; break;
            }
            if (speed.PingMs > 0) pingCell.Set(speed.PingMs.ToString("0"), "ms · jitter " + speed.JitterMs.ToString("0"));
            if (speed.DownMbps > 0) downCell.Set(Fmt(speed.DownMbps), null);
            else if (speed.Phase == SpeedPhase.Download) downCell.Set(Fmt(speed.LiveMbps), null);
            if (speed.UpMbps > 0) upCell.Set(Fmt(speed.UpMbps), null);
            else if (speed.Phase == SpeedPhase.Upload) upCell.Set(Fmt(speed.LiveMbps), null);
            measureBtn.Enabled = !speed.Running;
            measureBtn.Text = speed.Running ? "ÖLÇÜLÜYOR…" : (speed.Phase == SpeedPhase.Idle ? "HIZ ÖLÇ" : "TEKRAR ÖLÇ");
            if (speed.Phase == SpeedPhase.Failed) tip.SetToolTip(gauge, speed.Error);
            measureBtn.Invalidate();
        }

        private static string Fmt(double mbps) { return mbps >= 100 ? mbps.ToString("0") : mbps.ToString("0.0"); }

        // ---------------- Gelişmiş sayfası ----------------

        private static readonly string[] ModeNames = { "Otomatik", "Profil seç", "Özel" };
        private static readonly string[] ModeDescs =
        {
            "Son çalışan profil anında açılır, 2-3 sn'de doğrulanır. Siteler açılmazsa diğer profiller sırayla denenir.",
            "Seçtiğin profil test beklemeden doğrudan açılır. Sağdaki ek ayarlar komuta eklenir.",
            "goodbyedpi.exe'ye yazdığın parametreler aynen verilir. Tüm seçenekler \"+ Parametre ekle\" menüsünde."
        };
        private static readonly string[] DnsNames = { "Profile göre (önerilen)", "Hep Yandex DNS (77.88.8.8:1253)", "Özel DNS sunucusu", "Kapalı (sağlayıcının DNS'i)" };

        private void SectionLabel(Panel p, string text, int x, int y, int w)
        {
            var l = NewLabel(text, Theme.F(7.75f, true), Theme.Muted, ContentAlignment.MiddleLeft);
            l.SetBounds(x, y, w, Theme.S(20));
            p.Controls.Add(l);
        }

        private TextBox DarkInput(Panel p, Rectangle r, bool multiline)
        {
            var host = new Panel
            {
                BackColor = Theme.Card, Bounds = r,
                Padding = multiline ? new Padding(Theme.S(10), Theme.S(7), Theme.S(4), Theme.S(4)) : new Padding(Theme.S(8), Theme.S(6), Theme.S(6), 0)
            };
            host.Paint += (s, e) => { using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, host.Width - 1, host.Height - 1); };
            var tb = new TextBox
            {
                BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                Font = multiline ? new Font("Consolas", 9f) : Theme.F(9.25f),
                Multiline = multiline, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, WordWrap = true
            };
            host.Controls.Add(tb);
            p.Controls.Add(host);
            return tb;
        }

        private void BuildAdvancedPage()
        {
            var p = NewPage();
            int x0 = Theme.S(24), colW = Theme.S(350);
            int rx = x0 + colW + Theme.S(28), rw = content.Width - rx - Theme.S(24);

            // Sol sütun: bağlanma modu ve komut
            SectionLabel(p, "BAĞLANMA MODU", x0, Theme.S(6), colW);
            modeBtns = new PillButton[3];
            int bw = (colW - Theme.S(16)) / 3;
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                modeBtns[i] = new PillButton(ModeNames[i], false) { Bounds = new Rectangle(x0 + i * (bw + Theme.S(8)), Theme.S(28), bw, Theme.S(32)) };
                modeBtns[i].Click += (s, e) => SetAdvMode((ConnectMode)idx);
                p.Controls.Add(modeBtns[i]);
            }
            modeDesc = NewLabel("", Theme.F(8f), Theme.Muted, ContentAlignment.TopLeft);
            modeDesc.SetBounds(x0, Theme.S(66), colW, Theme.S(34));
            p.Controls.Add(modeDesc);

            var plbl = NewLabel("Profil", Theme.F(8.75f, true), Theme.Text, ContentAlignment.MiddleLeft);
            plbl.SetBounds(x0, Theme.S(104), Theme.S(56), Theme.S(26));
            p.Controls.Add(plbl);
            profileCombo = new DarkCombo { Bounds = new Rectangle(x0 + Theme.S(60), Theme.S(104), colW - Theme.S(60), Theme.S(26)) };
            foreach (var prof in DpiEngine.Profiles) profileCombo.Items.Add(prof.Name + "   (" + prof.Core + ")");
            profileCombo.SelectedIndexChanged += (s, e) => AdvChanged();
            p.Controls.Add(profileCombo);

            SectionLabel(p, "ÖZEL PARAMETRELER", x0, Theme.S(140), colW);
            customBox = DarkInput(p, new Rectangle(x0, Theme.S(162), colW, Theme.S(62)), true);
            customBox.TextChanged += (s, e) => AdvChanged();
            flagBtn = new PillButton("+ Parametre ekle", false) { Bounds = new Rectangle(x0, Theme.S(232), Theme.S(170), Theme.S(30)) };
            flagBtn.Click += (s, e) => flagMenu.Show(flagBtn, new Point(0, flagBtn.Height));
            tip.SetToolTip(flagBtn, "GoodbyeDPI'ın bütün seçenekleri, gruplanmış ve Türkçe açıklamalı.");
            p.Controls.Add(flagBtn);
            var allLbl = NewLabel(DpiOptions.Flags.Length + " seçeneğin hepsi menüde", Theme.F(7.75f), Theme.Muted, ContentAlignment.MiddleRight);
            allLbl.SetBounds(flagBtn.Right, Theme.S(232), colW - flagBtn.Width, Theme.S(30));
            p.Controls.Add(allLbl);
            BuildFlagMenu();

            SectionLabel(p, "ÇALIŞACAK KOMUT", x0, Theme.S(272), colW);
            cmdPreview = new Label
            {
                BackColor = Theme.Card, ForeColor = Theme.Cyan, Font = new Font("Consolas", 8.25f), AutoSize = false,
                Bounds = new Rectangle(x0, Theme.S(294), colW, Theme.S(118)), Padding = new Padding(Theme.S(10), Theme.S(8), Theme.S(8), Theme.S(6))
            };
            p.Controls.Add(cmdPreview);

            // Sağ sütun: ek ayarlar
            SectionLabel(p, "EK AYARLAR", rx, Theme.S(6), rw);
            extrasNote = NewLabel("", Theme.F(7.75f), Theme.Muted, ContentAlignment.MiddleRight);
            extrasNote.SetBounds(rx + Theme.S(80), Theme.S(6), rw - Theme.S(80), Theme.S(20));
            p.Controls.Add(extrasNote);

            var dlbl = NewLabel("DNS", Theme.F(8.75f, true), Theme.Text, ContentAlignment.MiddleLeft);
            dlbl.SetBounds(rx, Theme.S(30), Theme.S(56), Theme.S(26));
            p.Controls.Add(dlbl);
            dnsCombo = new DarkCombo { Bounds = new Rectangle(rx + Theme.S(60), Theme.S(30), rw - Theme.S(60), Theme.S(26)) };
            dnsCombo.Items.AddRange(DnsNames);
            dnsCombo.SelectedIndexChanged += (s, e) => AdvChanged();
            tip.SetToolTip(dnsCombo, "Sağlayıcının DNS'i engelli sitelere sahte cevap verir. GoodbyeDPI DNS isteklerini başka bir sunucuya,\nfarklı bir porta yönlendirerek bunu aşar (--dns-addr / --dns-port, IPv6 için --dnsv6-addr / --dnsv6-port).");
            p.Controls.Add(dnsCombo);

            var alab = NewLabel("Adres", Theme.F(8f), Theme.Muted, ContentAlignment.MiddleLeft);
            alab.SetBounds(rx + Theme.S(60), Theme.S(62), Theme.S(44), Theme.S(28));
            p.Controls.Add(alab);
            dnsAddrBox = DarkInput(p, new Rectangle(rx + Theme.S(104), Theme.S(62), Theme.S(140), Theme.S(28)), false);
            var portLbl = NewLabel("Port", Theme.F(8f), Theme.Muted, ContentAlignment.MiddleLeft);
            portLbl.SetBounds(rx + Theme.S(252), Theme.S(62), Theme.S(36), Theme.S(28));
            p.Controls.Add(portLbl);
            dnsPortBox = DarkInput(p, new Rectangle(rx + Theme.S(288), Theme.S(62), rw - Theme.S(288), Theme.S(28)), false);
            dnsAddrBox.TextChanged += (s, e) => AdvChanged();
            dnsPortBox.TextChanged += (s, e) => AdvChanged();

            quicToggle = new Toggle("QUIC/HTTP3'ü engelle  (-q)") { Bounds = new Rectangle(rx, Theme.S(100), rw, Theme.S(26)) };
            payloadToggle = new Toggle("Büyük paketleri atla, CPU rahatlar  (--max-payload)") { Bounds = new Rectangle(rx, Theme.S(128), rw, Theme.S(26)) };
            blackToggle = new Toggle("Sadece listedeki sitelere uygula  (--blacklist)") { Bounds = new Rectangle(rx, Theme.S(156), rw, Theme.S(26)) };
            tip.SetToolTip(quicToggle, "Tarayıcılar HTTP/3 (QUIC, UDP) yerine TCP kullanır; GoodbyeDPI sadece TCP'deki engeli aşabildiği için önerilir.");
            tip.SetToolTip(payloadToggle, "Dosya indirme gibi büyük veri paketleri işlenmez; işlemci yükü azalır. Modern modlarda (-5..-9) zaten açık.");
            tip.SetToolTip(blackToggle, "Açıkken GoodbyeDPI sadece aşağıdaki sitelere (ve alt alan adlarına) dokunur, diğer trafik hiç değişmez.");
            foreach (var t in new[] { quicToggle, payloadToggle, blackToggle })
            {
                t.CheckedChanged += (s, e) => AdvChanged();
                p.Controls.Add(t);
            }
            blackBox = DarkInput(p, new Rectangle(rx, Theme.S(188), rw, Theme.S(108)), true);
            blackBox.TextChanged += (s, e) => AdvChanged();
            tip.SetToolTip(blackBox, "Her satıra bir site. Alt alan adları da kapsanır (discord.com → cdn.discord.com).");

            advMsg = NewLabel("", Theme.F(8.25f), Theme.Muted, ContentAlignment.TopLeft);
            advMsg.SetBounds(rx, Theme.S(304), rw, Theme.S(44));
            p.Controls.Add(advMsg);

            var reset = new PillButton("Varsayılan", false) { Bounds = new Rectangle(rx, content.Height - Theme.S(60), Theme.S(110), Theme.S(38)) };
            reset.Click += (s, e) => LoadAdvUi(new DpiOptions(), "Varsayılanlar yüklendi. Kalıcı olması için \"Kaydet ve uygula\"ya bas.");
            var save = new PillButton("KAYDET VE UYGULA", true) { Bounds = new Rectangle(reset.Right + Theme.S(10), reset.Top, rw - reset.Width - Theme.S(10), Theme.S(38)) };
            save.Click += (s, e) => SaveAdvanced();
            p.Controls.Add(reset); p.Controls.Add(save);

            LoadAdvUi(previewMode ? new DpiOptions() : DpiOptions.Load(), null);
        }

        private void BuildFlagMenu()
        {
            var renderer = new DarkMenuRenderer();
            flagMenu = new ContextMenuStrip { Renderer = renderer, Font = Theme.F(9f) };
            foreach (var grp in DpiOptions.Flags.GroupBy(f => f.Group))
            {
                var parent = new ToolStripMenuItem(grp.Key);
                int descX = Theme.S(28) + grp.Max(f => TextRenderer.MeasureText(f.Insert, flagMenu.Font).Width);
                foreach (var f in grp)
                {
                    var info = f;
                    var item = new ToolStripMenuItem(f.Insert) { ShortcutKeyDisplayString = f.Desc + "      ", Tag = descX };
                    item.Click += (s, e) => InsertFlag(info);
                    parent.DropDownItems.Add(item);
                }
                var dd = parent.DropDown as ToolStripDropDownMenu;
                if (dd != null) { dd.Renderer = renderer; dd.ShowImageMargin = false; }
                flagMenu.Items.Add(parent);
            }
        }

        private static bool IsModeset(string t) { return t.Length == 2 && t[0] == '-' && char.IsDigit(t[1]); }

        /// <summary>Menüden seçilen seçeneği özel parametre kutusuna ekler. Hazır mod (-1..-9) tek olur.</summary>
        private void InsertFlag(FlagInfo f)
        {
            if (advMode != ConnectMode.Custom) return;
            string text = customBox.Text.Replace("\r", " ").Replace("\n", " ").Trim();
            var tokens = DpiOptions.Tokenize(text);
            if (IsModeset(f.Flag))
            {
                text = string.Join(" ", text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Where(t => !IsModeset(t)));
                customBox.Text = f.Insert + (text.Length > 0 ? " " + text : "");
            }
            else if (tokens.Contains(f.Flag) || tokens.Any(t => t.StartsWith(f.Flag + "=", StringComparison.Ordinal)))
            {
                ShowAdvMsg(f.Flag + " zaten ekli.", Theme.Amber);
                return;
            }
            else customBox.Text = (text.Length > 0 ? text + " " : "") + f.Insert;

            customBox.Focus();
            int q = customBox.Text.LastIndexOf('?');
            if (f.Insert.EndsWith("?") && q >= 0) customBox.Select(q, 1);
            else customBox.Select(customBox.TextLength, 0);
            if (f.Flag == "--blacklist") ShowAdvMsg("Site listesini sağdaki kutuya yaz (her satıra bir site).", Theme.Muted);
        }

        private void LoadAdvUi(DpiOptions o, string msg)
        {
            advLoading = true;
            profileCombo.SelectedIndex = Math.Max(0, Array.FindIndex(DpiEngine.Profiles, x => x.Id == o.ProfileId));
            customBox.Text = o.CustomArgs;
            dnsCombo.SelectedIndex = Math.Max(0, Array.IndexOf(DpiOptions.DnsModes, o.Dns));
            dnsAddrBox.Text = o.DnsAddr;
            dnsPortBox.Text = o.DnsPort;
            quicToggle.Checked = o.Quic;
            payloadToggle.Checked = o.MaxPayload;
            blackToggle.Checked = o.BlacklistOn;
            blackBox.Text = (o.Blacklist ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n");
            advLoading = false;
            SetAdvMode(o.Mode);
            ShowAdvMsg(msg ?? "", Theme.Muted);
        }

        private DpiOptions ReadAdvUi()
        {
            return new DpiOptions
            {
                Mode = advMode,
                ProfileId = DpiEngine.Profiles[Math.Max(0, profileCombo.SelectedIndex)].Id,
                CustomArgs = customBox.Text.Replace("\r", " ").Replace("\n", " ").Trim(),
                Dns = DpiOptions.DnsModes[Math.Max(0, dnsCombo.SelectedIndex)],
                DnsAddr = dnsAddrBox.Text.Trim(),
                DnsPort = dnsPortBox.Text.Trim(),
                Quic = quicToggle.Checked,
                MaxPayload = payloadToggle.Checked,
                BlacklistOn = blackToggle.Checked,
                Blacklist = blackBox.Text
            };
        }

        private void SetAdvMode(ConnectMode m)
        {
            advMode = m;
            for (int i = 0; i < modeBtns.Length; i++) { modeBtns[i].Primary = i == (int)m; modeBtns[i].Invalidate(); }
            modeDesc.Text = ModeDescs[(int)m];
            profileCombo.Enabled = m == ConnectMode.Profile;
            bool custom = m == ConnectMode.Custom;
            customBox.ReadOnly = !custom;
            customBox.ForeColor = custom ? Theme.Text : Theme.Muted;
            flagBtn.Enabled = custom;
            extrasNote.Text = custom ? "Özel modda komuta eklenmez" : "Otomatik ve Profil modunda eklenir";
            AdvChanged();
        }

        private void AdvChanged()
        {
            if (advLoading || cmdPreview == null) return;
            bool dnsCustom = dnsCombo.SelectedIndex == 2;
            dnsAddrBox.ReadOnly = dnsPortBox.ReadOnly = !dnsCustom;
            dnsAddrBox.ForeColor = dnsPortBox.ForeColor = dnsCustom ? Theme.Text : Theme.Muted;

            var o = ReadAdvUi();
            var order = previewMode ? DpiEngine.Profiles.Where(x => x.AutoScan).ToList() : DpiEngine.AutoOrder();
            cmdPreview.Text = o.Describe(order);
            string err = o.Validate();
            if (err != null) ShowAdvMsg(err, Theme.Amber);
            else if (advMsg.ForeColor == Theme.Amber) ShowAdvMsg("", Theme.Muted);
        }

        private void ShowAdvMsg(string text, Color c)
        {
            advMsg.Text = text;
            advMsg.ForeColor = c;
        }

        private void SaveAdvanced()
        {
            if (previewMode) return;
            var o = ReadAdvUi();
            string err = o.Validate();
            if (err != null) { ShowAdvMsg(err, Theme.Red); return; }
            o.Save();
            Log.Info("Gelişmiş ayarlar kaydedildi: mod={0} | {1}", o.Mode, cmdPreview.Text.Replace("\n", " "));
            if (engine.State == DpiState.On || engine.State == DpiState.Working)
            {
                engine.Stop();
                engine.Start(false);
                ShowAdvMsg("Kaydedildi. Erişim yeni ayarla yeniden açılıyor…", Theme.Green);
            }
            else ShowAdvMsg("Kaydedildi. Erişim sayfasında AÇ'a basınca bu ayarla açılır.", Theme.Green);
        }

        // ---------------- Günlük sayfası ----------------

        private void BuildLogPage()
        {
            var p = NewPage();
            int m = Theme.S(20);
            var host = new Panel { BackColor = Theme.Card, Bounds = new Rectangle(m, Theme.S(8), content.Width - m * 2, content.Height - Theme.S(70)), Padding = new Padding(Theme.S(12)) };
            logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Theme.Card, ForeColor = Theme.Muted, Font = new Font("Consolas", 8.75f), Dock = DockStyle.Fill, WordWrap = true
            };
            logBox.Text = string.Join(Environment.NewLine, Log.Snapshot());
            host.Controls.Add(logBox);
            p.Controls.Add(host);

            var copy = new PillButton("Kopyala", false) { Bounds = new Rectangle(m, host.Bottom + Theme.S(12), Theme.S(110), Theme.S(36)) };
            copy.Click += (s, e) => { if (logBox.Text.Length > 0) Clipboard.SetText(logBox.Text); };
            var folder = new PillButton("Klasörü aç", false) { Bounds = new Rectangle(copy.Right + Theme.S(10), copy.Top, Theme.S(120), Theme.S(36)) };
            folder.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + AppPaths.DataDir + "\""); } catch { } };
            p.Controls.Add(copy); p.Controls.Add(folder);
        }

        private void AppendLog(string line)
        {
            if (logBox.TextLength > 200000) logBox.Text = logBox.Text.Substring(100000);
            logBox.AppendText((logBox.TextLength > 0 ? Environment.NewLine : "") + line);
        }

        // ---------------- Tepsi ve başlangıç ----------------

        private void BuildTray()
        {
            if (previewMode) return;
            var menu = new ContextMenuStrip { Renderer = new DarkMenuRenderer(), Font = Theme.F(9f) };
            menu.Items.Add("XR Net'i aç", null, (s, e) => ShowFromTray());
            trayToggle = new ToolStripMenuItem("Erişimi aç", null, (s, e) => OnGoClicked());
            menu.Items.Add(trayToggle);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Çıkış", null, (s, e) => ExitApp());
            tray = new NotifyIcon { Icon = SmallIcon(), Text = "XR Net", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) ShowFromTray(); };
        }

        private Icon SmallIcon()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.logo.ico"))
                return s != null ? new Icon(s, SystemInformation.SmallIconSize) : SystemIcons.Application;
        }

        private void ApplyPinnedUi()
        {
            pinBtn.Active = pinned;
            pinBtn.Text = pinned ? "Başlangıçta sabit" : "Başlangıca sabitle";
            tip.SetToolTip(pinBtn, pinned
                ? "Sabit: Windows açılınca XR Net yönetici olarak sessizce başlar, görev çubuğunda görünmez, sadece sağ alttaki gizli simgeler okunda (^) durur. Kaldırmak için tıkla."
                : "Başlangıca sabitle: XR Net Windows açılışında yönetici olarak sessizce başlar, görev çubuğunda görünmez, sadece sağ alttaki gizli simgeler okunda (^) logosu durur.");
            pinBtn.Invalidate();
        }

        private void TogglePin()
        {
            if (previewMode) return;
            if (!pinned)
            {
                if (!DarkDialog.Ask(this, "Başlangıca sabitle",
                    PinInfo,
                    "Sabitle", "Vazgeç")) return;
                try { Startup.Pin(); pinned = true; }
                catch (Exception ex) { DarkDialog.Ask(this, "Sabitlenemedi", ex.Message, "Tamam", null); return; }
            }
            else
            {
                if (!DarkDialog.Ask(this, "Sabitlemeyi kaldır",
                    "XR Net artık Windows açılışında kendiliğinden başlamayacak. Elle açtığında yine tepside çalışır.", "Kaldır", "Vazgeç")) return;
                try { Startup.Unpin(); pinned = false; }
                catch (Exception ex) { DarkDialog.Ask(this, "Kaldırılamadı", ex.Message, "Tamam", null); return; }
            }
            ApplyPinnedUi();
        }

        // Sessizce tepsiye iner; bildirim gösterilmez
        private void HideToTray()
        {
            Hide();
        }

        public void ShowFromTray()
        {
            if (IsDisposed) return;
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            ForceForeground();
        }

        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, IntPtr pid);
        [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);

        /// <summary>
        /// Pencereyi gerçekten öne getirir. Windows arka plandaki bir sürecin öne geçmesini engeller;
        /// o anki ön pencerenin girdi kuyruğuna kısa süre bağlanınca izin verir.
        /// </summary>
        private void ForceForeground()
        {
            IntPtr fg = GetForegroundWindow();
            uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, IntPtr.Zero);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try
            {
                ShowWindow(Handle, 9); // SW_RESTORE
                BringWindowToTop(Handle);
                SetForegroundWindow(Handle);
            }
            finally { if (attached) AttachThreadInput(me, fgThread, false); }
            Activate();
        }

        private void ExitApp()
        {
            exiting = true;
            Close();
        }

        protected override void SetVisibleCore(bool value)
        {
            // --tray ile açılışta pencere hiç görünmeden tepside başla
            if (startHidden && !IsHandleCreated)
            {
                CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ForceForeground();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // ShowInTaskbar değişince handle yeniden oluşur: açılış işleri sadece bir kez
            if (previewMode || initialized) return;
            initialized = true;
            if (startHidden && Settings.Store.GetBool("autoConnect", true))
            {
                if (DpiEngine.LegacyServiceRunning())
                {
                    Log.Info("Eski GoodbyeDPI servisi çalıştığı için otomatik bağlanma atlandı");
                    if (tray != null) tray.ShowBalloonTip(5000, "XR Net", "Eski GoodbyeDPI servisi çalışıyor. Çakışmasın diye XR Net otomatik açılmadı; simgeye tıklayıp AÇ'a bas.", ToolTipIcon.Warning);
                }
                else engine.Start(true);
            }
            // Tweak durumunu sessizce önceden oku, sayfa açılınca hazır olsun
            BeginInvoke((Action)RefreshTweaks);
            EnsurePinnedAsync();
        }

        /// <summary>
        /// İlk çalıştırmada kendini başlangıca sabitler (kullanıcı sonra kaldırırsa bir daha zorlamaz).
        /// Sabitliyse Program Files'taki kopyayı bu sürümle günceller.
        /// </summary>
        private void EnsurePinnedAsync()
        {
            Task.Run(() =>
            {
                bool isPinned = Startup.IsPinned();
                bool autoPinned = false;
                string error = null;
                if (!isPinned && !Settings.Store.GetBool("autoPinDone", false))
                {
                    try
                    {
                        Startup.Pin();
                        isPinned = autoPinned = true;
                        Settings.Store.SetBool("autoPinDone", true);
                    }
                    catch (Exception ex) { error = ex.Message; Log.Info("Otomatik sabitleme başarısız: {0}", ex.Message); }
                }
                else if (isPinned) Startup.RefreshInstalledCopy();
                Settings.Store.SetBool("pinned", isPinned);
                Ui(() =>
                {
                    pinned = isPinned;
                    ApplyPinnedUi();
                    if (tray == null) return;
                    if (autoPinned)
                        tray.ShowBalloonTip(5000, "XR Net başlangıca sabitlendi",
                            "Windows açılınca arka planda başlar, görev çubuğunda görünmez. Simge sağ alttaki gizli simgeler okunda (^).", ToolTipIcon.Info);
                    else if (error != null)
                        tray.ShowBalloonTip(5000, "XR Net", "Başlangıca sabitlenemedi: " + error, ToolTipIcon.Warning);
                });
            });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // X / Alt+F4: kapanmaz, tepsiye iner. Gerçek çıkış sadece tepsi menüsünden (veya Windows kapanırken).
            if (!exiting && !previewMode && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            engine.Dispose();
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            base.OnFormClosed(e);
        }

        // ---------------- Önizleme (test için ekran görüntüsü) ----------------

        public void SaveScreens(string dir)
        {
            Directory.CreateDirectory(dir);
            // Erişim sayfası: kapalı ve örnek "aktif" görünüm
            SelectPage(0);
            Snap(Path.Combine(dir, "1-erisim-kapali.png"));
            goBtn.Mode = GoMode.On; goBtn.MainText = "KAPAT"; goBtn.SubText = "● aktif";
            statusLbl.Text = "Erişim açık"; statusLbl.ForeColor = Theme.Green; subLbl.Text = "2 engelli site açıldı";
            ispCard.Set("Türk Telekom", Theme.Text); profileCard.Set("TR Standart + DNS", Theme.Cyan); sitesCard.Set("2/2 açılıyor", Theme.Green);
            Snap(Path.Combine(dir, "2-erisim-acik.png"));
            SelectPage(1);
            TweakManager.Refresh();
            UpdateTweakUi();
            gauge.SetInstant(187.4); gauge.Caption = "İNDİRME";
            pingCell.Set("9", "ms · jitter 2"); downCell.Set("187", null); upCell.Set("21.3", null);
            Snap(Path.Combine(dir, "3-hizlandir.png"));
            SelectPage(2);
            Snap(Path.Combine(dir, "4-gelismis-otomatik.png"));
            SetAdvMode(ConnectMode.Custom);
            InsertFlag(DpiOptions.Flags.First(f => f.Flag == "--frag-by-sni"));
            Snap(Path.Combine(dir, "4b-gelismis-ozel.png"));
            flagMenu.Show(this, new Point(-10000, -10000));
            var grp = (ToolStripMenuItem)flagMenu.Items[1];
            grp.ShowDropDown();
            Application.DoEvents();
            SnapStrip(grp.DropDown, Path.Combine(dir, "4c-parametre-menusu.png"));
            flagMenu.Close();
            SetAdvMode(ConnectMode.Auto);
            SelectPage(3);
            Snap(Path.Combine(dir, "5-gunluk.png"));
            var d = new DarkDialog_Preview();
            d.Run(this, Path.Combine(dir, "6-sabitle-dialog.png"));
        }

        private static void SnapStrip(Control c, string path)
        {
            if (c.Width <= 0 || c.Height <= 0) return;
            using (var bmp = new Bitmap(c.Width, c.Height))
            {
                c.DrawToBitmap(bmp, new Rectangle(0, 0, c.Width, c.Height));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private void Snap(string path)
        {
            Animator.FastForward(1.5f);
            goBtn.SkipTransitions();
            Application.DoEvents();
            using (var bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        /// <summary>Önizleme modunda sabitle penceresinin görüntüsünü alır.</summary>
        private sealed class DarkDialog_Preview
        {
            public void Run(Form owner, string path)
            {
                var t = new Timer { Interval = 300 };
                t.Tick += (s, e) =>
                {
                    t.Stop();
                    var f = Application.OpenForms.Cast<Form>().LastOrDefault(x => x != owner);
                    if (f != null)
                    {
                        using (var bmp = new Bitmap(f.Width, f.Height))
                        {
                            f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                            bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                        }
                        f.Close();
                    }
                    t.Dispose();
                };
                t.Start();
                DarkDialog.Ask(owner, "Başlangıca sabitle",
                    PinInfo,
                    "Sabitle", "Vazgeç");
            }
        }
    }
}
