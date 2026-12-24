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
        private const string GlyphPin = "\uE718", GlyphMin = "\uE921", GlyphClose = "\uE8BB", GlyphDownload = "\uE896";

        private readonly DpiEngine engine = new DpiEngine();
        private readonly SpeedTest speed = new SpeedTest();
        private readonly bool startHidden;
        private readonly bool previewMode;
        private readonly bool resume;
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

        private readonly ToolTip tip = new DarkTip { InitialDelay = 250, AutoPopDelay = 15000, ReshowDelay = 100 };
        private NotifyIcon tray;
        private ToolStripMenuItem trayToggle;

        private Panel titleBar, content;
        private readonly List<NavItem> navs = new List<NavItem>();
        private readonly List<Panel> pages = new List<Panel>();
        private NavMarker marker;
        private PageSlide slide;
        private int page = -1;
        private GlyphButton pinBtn, updateBtn;

        // Güncelleme
        private readonly Updater updater = new Updater();
        private UpdateView updateView;
        private bool updateLocked;    // erteleme hakkı bitti: kurulana kadar erişim açılmaz
        private string updateAsked;   // bu açılışta uyarısı gösterilen sürüm
        private bool updatePending;   // yeni sürüm var, uyarı pencere açılınca gösterilecek
        private bool connectAfterUpdate;

        // Erişim sayfası
        private readonly LinePing line;
        private HatPanel hat;
        private FlatButton goBtn;
        private SwapText statusLbl, subLbl, profileLbl, ispLbl;
        private RowList siteRows;
        private Label siteHint;
        private FlatButton saveTargets;
        private TextBox targetsBox;
        private Toggle autoToggle;

        // Hızlandırma sayfası
        private SpeedTrace trace;
        private InfoRow pingRow, downRow, upRow;
        private SpeedPhase lastPhase;
        private FlatButton measureBtn, boostBtn, revertBtn;
        private TweakList tweakList;
        private Label tweakHeader, tweakSub;
        private bool tweaksBusy;

        // Gelişmiş sayfası
        private FlatButton[] modeBtns;
        private ConnectMode advMode;
        private Label modeDesc, cmdPreview, advMsg, extrasNote;
        private DarkCombo profileCombo, dnsCombo;
        private TextBox customBox, dnsAddrBox, dnsPortBox, blackBox;
        private Toggle quicToggle, payloadToggle, blackToggle;
        private FlatButton flagBtn;
        private ContextMenuStrip flagMenu;
        private bool advLoading;

        // Günlük sayfası
        private TextBox logBox;
        private string lastNotified = "";

        /// <param name="resume">Güncellenen eski sürüm bağlıydı: pencere açılınca bağlantı sürdürülür.</param>
        public MainForm(bool startHidden, bool previewMode, bool resume = false)
        {
            this.resume = resume;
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
            ClientSize = new Size(Theme.S(960), Theme.S(610));
            DoubleBuffered = true;

            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.logo.ico"))
                if (s != null) Icon = new Icon(s);

            line = new LinePing(() => Visible && page == 0 && WindowState != FormWindowState.Minimized);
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
            updater.Changed += () => Ui(ShowUpdateState);
            Log.Added += text => Ui(() => AppendLog(text));

            pinned = !previewMode && Settings.Store.GetBool("pinned", false);
            ApplyPinnedUi();
            UpdateDpiUi();
            UpdateSpeedUi();
            line.Sampled += lost => hat.Send(lost);
            if (!previewMode) line.Start();
        }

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
            titleBar = new Panel { BackColor = Theme.Bg, Location = new Point(1, 1), Size = new Size(ClientSize.Width - 2, Theme.S(50)) };
            titleBar.MouseDown += DragWindow;
            titleBar.Paint += (s, e) =>
            {
                Theme.Hq(e.Graphics);
                Theme.Draw(e.Graphics, "XR Net", Theme.N(15f), Theme.Text, new RectangleF(Theme.S(25), 0, Theme.S(100), titleBar.Height), StringAlignment.Near);
            };
            Controls.Add(titleBar);

            string[] items = { "Bağlantı", "Hız", "Ayarlar", "Günlük" };
            int nx = Theme.S(122);
            for (int i = 0; i < items.Length; i++)
            {
                int idx = i;
                var n = new NavItem(items[i]) { TabIndex = i };
                n.SetBounds(nx, Theme.S(6), n.TextWidth + Theme.S(30), Theme.S(38));
                nx = n.Right;
                n.Click += (s, e) => SelectPage(idx);
                navs.Add(n);
                titleBar.Controls.Add(n);
            }
            marker = new NavMarker { Bounds = new Rectangle(0, navs[0].Bottom, 1, Theme.S(2)) };
            titleBar.Controls.Add(marker);
            marker.BringToFront();

            var close = new GlyphButton(GlyphClose, null) { AccessibleName = "Tepsiye gizle", TabStop = false, Danger = true, BackColor = Theme.Bg, Size = new Size(Theme.S(46), titleBar.Height) };
            close.Location = new Point(titleBar.Width - close.Width, 0);
            close.Click += (s, e) => Close();
            tip.SetToolTip(close, "Tepsiye gizle (arka planda çalışmaya devam eder).\nTamamen kapatmak için tepsideki simgeye sağ tık > Çıkış.");
            var min = new GlyphButton(GlyphMin, null) { AccessibleName = "Tepsiye küçült", TabStop = false, BackColor = Theme.Bg, Size = new Size(Theme.S(46), titleBar.Height) };
            min.Location = new Point(close.Left - min.Width, 0);
            min.Click += (s, e) => HideToTray();
            tip.SetToolTip(min, "Tepsiye küçült");
            pinBtn = new GlyphButton(GlyphPin, "Başlangıca sabitle") { BackColor = Theme.Bg, Size = new Size(Theme.S(170), titleBar.Height) };
            pinBtn.Location = new Point(min.Left - pinBtn.Width - Theme.S(6), 0);
            pinBtn.Click += (s, e) => TogglePin();
            updateBtn = new GlyphButton(GlyphDownload, "Güncelleme var") { BackColor = Theme.Bg, Size = new Size(Theme.S(150), titleBar.Height), Active = true, Visible = false };
            updateBtn.Location = new Point(pinBtn.Left - updateBtn.Width, 0);
            updateBtn.Click += (s, e) => OpenUpdateView();
            titleBar.Controls.Add(close); titleBar.Controls.Add(min); titleBar.Controls.Add(pinBtn); titleBar.Controls.Add(updateBtn);

            content = new Panel { BackColor = Theme.Bg, Location = new Point(1, titleBar.Bottom), Size = new Size(titleBar.Width, ClientSize.Height - titleBar.Bottom - 1) };
            Controls.Add(content);
            slide = new PageSlide();
            content.Controls.Add(slide);
            updateView = new UpdateView(content.Size);
            updateView.InstallClicked += InstallUpdate;
            updateView.LaterClicked += () => { if (updateLocked) ExitApp(); else CoverWithUpdate(false); };
            content.Controls.Add(updateView);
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
            if (updateLocked) return;
            if (updateView.Visible) CoverWithUpdate(false);
            if (idx == page) return;
            int from = page;
            page = idx;
            // Önce yeni sayfa görünür olur, sonra eskiler gizlenir: arada boş zemin görünmesin
            pages[idx].Visible = true;
            if (from >= 0 && Visible && !previewMode) slide.Play(pages[idx], idx > from ? 1 : -1);
            for (int i = 0; i < pages.Count; i++)
            {
                if (i != idx) pages[i].Visible = false;
                navs[i].Selected = i == idx;
            }
            marker.MoveTo(navs[idx].Left + (navs[idx].Width - navs[idx].TextWidth) / 2, navs[idx].TextWidth, from < 0 || previewMode);
            if (idx == 1 && !tweaksBusy && TweakManager.All.All(t => t.Status == TweakStatus.Unknown)) RefreshTweaks();
        }

        private static Label NewLabel(string text, Font f, Color c, ContentAlignment align)
        {
            return new Label { Text = text, UseCompatibleTextRendering = true, Font = f, ForeColor = c, BackColor = Theme.Bg, AutoSize = false, TextAlign = align };
        }

        // ---------------- Erişim sayfası ----------------

        private void BuildAccessPage()
        {
            var p = NewPage();
            int W = content.Width;

            int x0 = Theme.S(28);

            statusLbl = new SwapText(Theme.N(37f), Theme.Text, StringAlignment.Center) { Bounds = new Rectangle(x0 - Theme.S(9), Theme.S(8), W - x0 * 2, Theme.S(60)) };
            subLbl = new SwapText(Theme.F(11f), Theme.Muted, StringAlignment.Near) { Bounds = new Rectangle(x0 - Theme.S(2), statusLbl.Bottom, W - x0 * 2, Theme.S(24)) };
            p.Controls.Add(statusLbl); p.Controls.Add(subLbl);

            hat = new HatPanel { Bounds = new Rectangle(0, Theme.S(90), W, Theme.S(164)) };
            hat.Click += (s, e) => OnGoClicked();
            p.Controls.Add(hat);

            // Telefondaki sıra: hat, altında büyük düğme. İki yanında hattın uçları: bilgisayar ve sağlayıcı
            goBtn = new FlatButton("Aç", true) { Bounds = new Rectangle((W - Theme.S(320)) / 2, hat.Bottom - Theme.S(4), Theme.S(320), Theme.S(56)), TextSize = 14f };
            goBtn.Click += (s, e) => OnGoClicked();
            p.Controls.Add(goBtn);
            int ey = hat.Bottom + Theme.S(4), half = goBtn.Left - x0 - Theme.S(12);
            var pc = new SwapText(Theme.F(10f, true), Theme.Text, StringAlignment.Center) { Bounds = new Rectangle(x0 - Theme.S(2), ey, half, Theme.S(20)) };
            pc.Set("Bu bilgisayar", Theme.Text);
            profileLbl = new SwapText(Theme.F(9.5f), Theme.Muted, StringAlignment.Center) { Bounds = new Rectangle(x0 - Theme.S(2), pc.Bottom, half, Theme.S(20)) };
            ispLbl = new SwapText(Theme.F(10f, true), Theme.Text, StringAlignment.Center) { AlignRight = true, Bounds = new Rectangle(W - x0 - half, ey, half + Theme.S(2), Theme.S(20)) };
            var net = new SwapText(Theme.F(9.5f), Theme.Muted, StringAlignment.Center) { AlignRight = true, Bounds = new Rectangle(W - x0 - half, ispLbl.Bottom, half + Theme.S(2), Theme.S(20)) };
            net.Set("internet", Theme.Muted);
            p.Controls.Add(pc); p.Controls.Add(profileLbl); p.Controls.Add(ispLbl); p.Controls.Add(net);

            int y = net.Bottom + Theme.S(26), colW = Theme.S(440), rx = x0 + colW + Theme.S(52), rw = W - rx - x0;
            var lineLbl = NewLabel("Hat, son bir dakika", Theme.F(10f, true), Theme.Text, ContentAlignment.MiddleLeft);
            lineLbl.SetBounds(x0 - Theme.S(3), y, colW, Theme.S(22));
            p.Controls.Add(lineLbl);
            var strip = new LineStrip(line) { Bounds = new Rectangle(x0, y + Theme.S(30), colW, Theme.S(124)) };
            tip.SetToolTip(strip, "Saniyede bir gerçek ping. Her çubuk bir paket, kırmızı çizgi kaybolan paket.");
            p.Controls.Add(strip);

            autoToggle = new Toggle("Bilgisayar açılınca kendiliğinden bağlan") { Bounds = new Rectangle(x0, content.Height - Theme.S(52), colW, Theme.S(30)) };
            autoToggle.Checked = previewMode || Settings.Store.GetBool("autoConnect", true);
            autoToggle.CheckedChanged += (s, e) => Settings.Store.SetBool("autoConnect", autoToggle.Checked);
            tip.SetToolTip(autoToggle, "Başlangıca sabitliyken, Windows açılışında son çalışan profil test edilip erişim otomatik açılır.");
            p.Controls.Add(autoToggle);

            var lbl = NewLabel("Sende açılmayan siteler", Theme.F(10f, true), Theme.Text, ContentAlignment.MiddleLeft);
            lbl.SetBounds(rx - Theme.S(3), y, rw, Theme.S(22));
            tip.SetToolTip(lbl, TargetsTip);
            p.Controls.Add(lbl);
            siteRows = new RowList(Theme.S(25)) { Bounds = new Rectangle(rx, lbl.Bottom + Theme.S(4), rw, 0) };
            p.Controls.Add(siteRows);

            targetsBox = DarkInput(p, new Rectangle(rx, 0, rw - Theme.S(96), Theme.S(36)), false);
            targetsBox.AccessibleName = "Sende açılmayan siteler";
            targetsBox.Text = previewMode ? DpiEngine.DefaultTargets : Settings.Store.Get("targets", DpiEngine.DefaultTargets);
            targetsBox.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SaveTargets(); } };
            tip.SetToolTip(targetsBox, TargetsTip);
            saveTargets = new FlatButton("Kaydet", false) { Bounds = new Rectangle(W - x0 - Theme.S(86), 0, Theme.S(86), Theme.S(36)) };
            saveTargets.Click += (s, e) => SaveTargets();
            p.Controls.Add(saveTargets);
            siteHint = NewLabel("Bağlantı bu sitelerle denenir. Virgülle ayır, en fazla 6.", Theme.F(9f), Theme.Muted, ContentAlignment.MiddleLeft);
            siteHint.SetBounds(rx - Theme.S(3), 0, rw, Theme.S(20));
            tip.SetToolTip(siteHint, TargetsTip);
            p.Controls.Add(siteHint);
            ShowSites();
        }

        /// <summary>Test siteleri ve son durumları; altındaki kutu satır sayısına göre yer değiştirir.</summary>
        private void ShowSites()
        {
            var probe = engine.LastProbe;
            var hosts = DpiEngine.ParseHosts(previewMode ? DpiEngine.DefaultTargets : Settings.Store.Get("targets", DpiEngine.DefaultTargets));
            var rows = siteRows.SetLabels(hosts);
            bool trying = engine.State == DpiState.On || engine.State == DpiState.Working;
            for (int i = 0; i < hosts.Count; i++)
            {
                var r = probe.FirstOrDefault(x => x.Host == hosts[i]);
                rows[i].Set(r == null ? (trying ? "deneniyor" : "denenmedi") : r.Ok ? "açılıyor" : r.Detail, r != null && !r.Ok ? Theme.Red : Theme.Muted);
            }
            int y = siteRows.Bottom + Theme.S(8);
            targetsBox.Parent.Top = saveTargets.Top = y;
            siteHint.Top = saveTargets.Bottom + Theme.S(4);
            siteHint.Visible = siteHint.Bottom <= content.Height;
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
            ShowSites();
            subLbl.Set(engine.State == DpiState.On ? "Site listesi kaydedildi. Kapatıp açınca geçerli olur." : "Site listesi kaydedildi.", Theme.Muted);
        }

        private void OnGoClicked()
        {
            if (previewMode) return;
            if (updateLocked) { ShowFromTray(); return; }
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

        private void ShowMode(GoMode m, string action)
        {
            hat.Mode = m;
            goBtn.Text = action;
            goBtn.Primary = m == GoMode.Idle || m == GoMode.Error;
        }

        private void UpdateDpiUi()
        {
            switch (engine.State)
            {
                case DpiState.Working: ShowMode(GoMode.Busy, "Vazgeç"); break;
                case DpiState.On: ShowMode(GoMode.On, "Kapat"); break;
                case DpiState.Error: ShowMode(GoMode.Error, "Tekrar dene"); break;
                default: ShowMode(GoMode.Idle, "Aç"); break;
            }
            hat.Cut = engine.State == DpiState.On && engine.StatusText == "İnternet kesildi";
            statusLbl.Set(engine.StatusText, hat.Cut || engine.State == DpiState.Error ? Theme.Red : Theme.Text);
            subLbl.Set(string.IsNullOrEmpty(engine.SubText) ? "Engelli siteler açılmaz" : engine.SubText, Theme.Muted);

            var isp = engine.Isp;
            ispLbl.Set(isp.Asn == "unknown" ? "Sağlayıcı" : isp.Name, Theme.Text);
            var prof = engine.ActiveProfile;
            profileLbl.Set(prof != null ? prof.Name : engine.State == DpiState.Working ? "yöntem aranıyor" : "hazır", Theme.Muted);
            tip.SetToolTip(profileLbl, engine.ActiveArgs != null ? "goodbyedpi.exe " + engine.ActiveArgs : "Henüz çalışan profil yok");
            ShowSites();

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
            int colW, x0;

            x0 = Theme.S(28); colW = Theme.S(330);
            trace = new SpeedTrace { Bounds = new Rectangle(x0, Theme.S(10), colW, Theme.S(270)) };
            p.Controls.Add(trace);

            var list = new RowList(Theme.S(32)) { Bounds = new Rectangle(x0, trace.Bottom + Theme.S(14), colW, 0) };
            var rows = list.SetLabels(new[] { "Gecikme", "İndirme", "Yükleme" });
            pingRow = rows[0]; downRow = rows[1]; upRow = rows[2];
            p.Controls.Add(list);

            measureBtn = new FlatButton("Hızı ölç", true) { Bounds = new Rectangle(x0, list.Bottom + Theme.S(16), colW, Theme.S(48)), TextSize = 11.5f };
            measureBtn.Click += (s, e) => { if (!previewMode) speed.Start(); };
            p.Controls.Add(measureBtn);
            var srv = NewLabel("Sunucu: Cloudflare", Theme.F(8.5f), Theme.Muted, ContentAlignment.MiddleLeft);
            srv.SetBounds(x0 - Theme.S(3), measureBtn.Bottom + Theme.S(6), colW, Theme.S(20));
            p.Controls.Add(srv);

            int rx = x0 + colW + Theme.S(52);

            int rw = content.Width - rx - Theme.S(24);
            tweakHeader = NewLabel("Ağ ayarları kontrol ediliyor…", Theme.N(14f), Theme.Text, ContentAlignment.MiddleLeft);
            tweakHeader.SetBounds(rx, Theme.S(6), rw, Theme.S(24));
            tweakSub = NewLabel("Ayarın üstüne gel: ne işe yaradığını gösterir.", Theme.F(8.5f), Theme.Muted, ContentAlignment.MiddleLeft);
            tweakSub.SetBounds(rx, tweakHeader.Bottom, rw, Theme.S(18));
            p.Controls.Add(tweakHeader); p.Controls.Add(tweakSub);

            // 35 ayar ekrana sığmaz: liste düğmelerin üstüne kadar uzanır ve kayar.
            int by = content.Height - Theme.S(60);
            int listTop = tweakSub.Bottom + Theme.S(6);
            tweakList = new TweakList(tip) { Bounds = new Rectangle(rx, listTop, rw, by - Theme.S(8) - listTop) };
            tweakList.SetItems(TweakManager.All);
            p.Controls.Add(tweakList);

            boostBtn = new FlatButton("Hızlandır", true) { Bounds = new Rectangle(rx, by, Theme.S(200), Theme.S(38)) };
            boostBtn.Click += (s, e) => ApplyTweaks();
            revertBtn = new FlatButton("Geri al", false) { Bounds = new Rectangle(boostBtn.Right + Theme.S(10), by, Theme.S(110), Theme.S(38)) };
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
            tweakHeader.Text = ok == total ? string.Format("Ağın tam ayarlı, {0}/{1}", ok, total)
                                           : string.Format("{0} ayar eksik, {1}/{2} hazır", total - ok, ok, total);
            boostBtn.Text = ok == total ? "Hepsi hazır" : string.Format("{0} ayarı uygula", total - ok);
            boostBtn.Enabled = ok != total;
            revertBtn.Enabled = TweakManager.HasBackup();
            boostBtn.Invalidate(); revertBtn.Invalidate();
            tweakList.Invalidate();
        }

        private void UpdateSpeedUi()
        {
            switch (speed.Phase)
            {
                case SpeedPhase.Ping: if (lastPhase != SpeedPhase.Ping) trace.Clear(); trace.Caption = "Gecikme ölçülüyor"; break;
                case SpeedPhase.Download: trace.Caption = "Mbps indirme"; if (speed.LiveMbps > 0) trace.Add(speed.LiveMbps, false); break;
                case SpeedPhase.Upload: trace.Caption = "Mbps yükleme"; if (speed.LiveMbps > 0) trace.Add(speed.LiveMbps, true); break;
                case SpeedPhase.Done: trace.Caption = "Mbps indirme"; trace.Show(speed.DownMbps); break;
                case SpeedPhase.Failed: trace.Caption = "Ölçülemedi. " + speed.Error; trace.Show(0); break;
            }
            lastPhase = speed.Phase;
            if (speed.PingMs > 0) pingRow.Set(string.Format("{0:0} ms, dalgalanma {1:0}", speed.PingMs, speed.JitterMs), Theme.Muted);
            if (speed.DownMbps > 0) downRow.Set(Fmt(speed.DownMbps) + " Mbps", Theme.Muted);
            else if (speed.Phase == SpeedPhase.Download) downRow.SetLive(Fmt(speed.LiveMbps) + " Mbps");
            if (speed.UpMbps > 0) upRow.Set(Fmt(speed.UpMbps) + " Mbps", Theme.Muted);
            else if (speed.Phase == SpeedPhase.Upload) upRow.SetLive(Fmt(speed.LiveMbps) + " Mbps");
            measureBtn.Enabled = !speed.Running;
            measureBtn.Text = speed.Running ? "Ölçülüyor" : (speed.Phase == SpeedPhase.Idle ? "Hızı ölç" : "Yeniden ölç");
            if (speed.Phase == SpeedPhase.Failed) tip.SetToolTip(trace, speed.Error);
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
        private static readonly string[] DnsNames = { "Otomatik seç (önerilen)", "Hep Yandex (Roblox resimleri açılmayabilir)", "Özel DNS sunucusu", "Kapalı (sağlayıcının DNS'i)" };

        private void SectionLabel(Panel p, string text, int x, int y, int w)
        {
            var l = NewLabel(text, Theme.F(9.75f, true), Theme.Text, ContentAlignment.MiddleLeft);
            l.SetBounds(x, y, w, Theme.S(20));
            p.Controls.Add(l);
        }

        private TextBox DarkInput(Panel p, Rectangle r, bool multiline)
        {
            var host = new Panel
            {
                BackColor = Theme.Card, Bounds = r,
                Padding = multiline ? new Padding(Theme.S(10), Theme.S(7), Theme.S(4), Theme.S(4)) : new Padding(Theme.S(11), Math.Max(Theme.S(5), (r.Height - Theme.S(18)) / 2), Theme.S(8), 0)
            };
            host.Paint += (s, e) => PaintField(e.Graphics, host);
            var tb = new TextBox
            {
                BorderStyle = BorderStyle.None, BackColor = Theme.Card, ForeColor = Theme.Text, Dock = DockStyle.Fill,
                Font = multiline ? new Font("Consolas", 9f) : Theme.F(9.25f),
                Multiline = multiline, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None, WordWrap = true
            };
            Theme.DarkScroll(tb);
            tb.GotFocus += (s, e) => host.Invalidate();
            tb.LostFocus += (s, e) => host.Invalidate();
            host.Controls.Add(tb);
            p.Controls.Add(host);
            return tb;
        }

        /// <summary>Yazı kutusunun zemini: köşeler yumuşak, yazarken çerçeve belirginleşir.</summary>
        private static void PaintField(Graphics g, Control host)
        {
            g.Clear(Theme.Bg);
            Theme.Hq(g);
            using (var path = Theme.Round(new RectangleF(0.5f, 0.5f, host.Width - 2, host.Height - 2), Theme.S(10)))
            using (var b = new SolidBrush(Theme.Card))
            using (var pen = new Pen(host.ContainsFocus ? Theme.Amp : Theme.Line))
            {
                g.FillPath(b, path);
                g.DrawPath(pen, path);
            }
        }

        private void BuildAdvancedPage()
        {
            var p = NewPage();
            int x0 = Theme.S(28), colW = Theme.S(400);
            int rx = x0 + colW + Theme.S(52), rw = content.Width - rx - Theme.S(28);

            // Sol sütun: bağlanma modu ve komut
            SectionLabel(p, "Bağlanma modu", x0, Theme.S(6), colW);
            modeBtns = new FlatButton[3];
            int bw = (colW - Theme.S(16)) / 3;
            for (int i = 0; i < 3; i++)
            {
                int idx = i;
                modeBtns[i] = new FlatButton(ModeNames[i], false) { Bounds = new Rectangle(x0 + i * (bw + Theme.S(8)), Theme.S(28), bw, Theme.S(32)) };
                modeBtns[i].Click += (s, e) => SetAdvMode((ConnectMode)idx);
                p.Controls.Add(modeBtns[i]);
            }
            modeDesc = NewLabel("", Theme.F(8.5f), Theme.Muted, ContentAlignment.TopLeft);
            modeDesc.SetBounds(x0, Theme.S(66), colW, Theme.S(34));
            p.Controls.Add(modeDesc);

            var plbl = NewLabel("Profil", Theme.F(8.75f, true), Theme.Text, ContentAlignment.MiddleLeft);
            plbl.SetBounds(x0, Theme.S(104), Theme.S(56), Theme.S(26));
            p.Controls.Add(plbl);
            profileCombo = new DarkCombo { Bounds = new Rectangle(x0 + Theme.S(60), Theme.S(104), colW - Theme.S(60), Theme.S(26)) };
            foreach (var prof in DpiEngine.Profiles) profileCombo.Items.Add(prof.Name + "   (" + prof.Core + ")");
            profileCombo.SelectedIndexChanged += (s, e) => AdvChanged();
            p.Controls.Add(profileCombo);

            SectionLabel(p, "Özel parametreler", x0, Theme.S(140), colW);
            customBox = DarkInput(p, new Rectangle(x0, Theme.S(162), colW, Theme.S(62)), true);
            customBox.TextChanged += (s, e) => AdvChanged();
            flagBtn = new FlatButton("+ Parametre ekle", false) { Bounds = new Rectangle(x0, Theme.S(232), Theme.S(170), Theme.S(30)) };
            flagBtn.Click += (s, e) => flagMenu.Show(flagBtn, new Point(0, flagBtn.Height));
            tip.SetToolTip(flagBtn, "GoodbyeDPI'ın bütün seçenekleri, gruplanmış ve Türkçe açıklamalı.");
            p.Controls.Add(flagBtn);
            var allLbl = NewLabel(DpiOptions.Flags.Length + " seçeneğin hepsi menüde", Theme.F(8.5f), Theme.Muted, ContentAlignment.MiddleRight);
            allLbl.SetBounds(flagBtn.Right, Theme.S(232), colW - flagBtn.Width, Theme.S(30));
            p.Controls.Add(allLbl);
            BuildFlagMenu();

            SectionLabel(p, "Çalışacak komut", x0, Theme.S(272), colW);
            var cmdHost = new Panel { Bounds = new Rectangle(x0, Theme.S(296), colW, content.Height - Theme.S(296 + 22)), Padding = new Padding(Theme.S(11), Theme.S(9), Theme.S(9), Theme.S(9)) };
            cmdHost.Paint += (s, e) => PaintField(e.Graphics, cmdHost);
            cmdPreview = new Label { BackColor = Theme.Card, ForeColor = Theme.Muted, Font = new Font("Consolas", 8.75f), AutoSize = false, Dock = DockStyle.Fill };
            cmdHost.Controls.Add(cmdPreview);
            p.Controls.Add(cmdHost);

            // Sağ sütun: ek ayarlar
            SectionLabel(p, "Ek ayarlar", rx, Theme.S(6), rw);
            extrasNote = NewLabel("", Theme.F(8.5f), Theme.Muted, ContentAlignment.MiddleRight);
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

            var alab = NewLabel("Adres", Theme.F(8.5f), Theme.Muted, ContentAlignment.MiddleLeft);
            alab.SetBounds(rx + Theme.S(60), Theme.S(62), Theme.S(44), Theme.S(28));
            p.Controls.Add(alab);
            dnsAddrBox = DarkInput(p, new Rectangle(rx + Theme.S(104), Theme.S(62), Theme.S(140), Theme.S(28)), false);
            var portLbl = NewLabel("Port", Theme.F(8.5f), Theme.Muted, ContentAlignment.MiddleLeft);
            portLbl.SetBounds(rx + Theme.S(252), Theme.S(62), Theme.S(36), Theme.S(28));
            p.Controls.Add(portLbl);
            dnsPortBox = DarkInput(p, new Rectangle(rx + Theme.S(288), Theme.S(62), rw - Theme.S(288), Theme.S(28)), false);
            dnsAddrBox.TextChanged += (s, e) => AdvChanged();
            dnsPortBox.TextChanged += (s, e) => AdvChanged();

            quicToggle = new Toggle("QUIC/HTTP3'ü engelle  (-q)") { Bounds = new Rectangle(rx, Theme.S(100), rw, Theme.S(26)) };
            payloadToggle = new Toggle("Büyük paketleri atla, CPU rahatlar  (--max-payload)") { Bounds = new Rectangle(rx, Theme.S(128), rw, Theme.S(26)) };
            blackToggle = new Toggle("Sadece listedeki sitelere uygula  (--blacklist)") { Bounds = new Rectangle(rx, Theme.S(156), rw, Theme.S(26)) };
            tip.SetToolTip(quicToggle, "Tarayıcılar HTTP/3 (QUIC, UDP) yerine TCP kullanır. Kapalıyken YouTube, Instagram gibi engelsiz siteler daha hızlı açılır;\nengelli bir site tarayıcıda bazen açılıp bazen açılmıyorsa aç. DNS 443. porttaysa (OpenDNS) kendiliğinden eklenir, yoksa paket kaybı olur.");
            tip.SetToolTip(payloadToggle, "Dosya indirme gibi büyük veri paketleri işlenmez; işlemci yükü azalır. Modern modlarda (-5..-9) zaten açık.");
            tip.SetToolTip(blackToggle, "Açıkken GoodbyeDPI sadece aşağıdaki sitelere (ve alt alan adlarına) dokunur, diğer trafik hiç değişmez.");
            foreach (var t in new[] { quicToggle, payloadToggle, blackToggle })
            {
                t.CheckedChanged += (s, e) => AdvChanged();
                p.Controls.Add(t);
            }
            blackBox = DarkInput(p, new Rectangle(rx, Theme.S(190), rw, content.Height - Theme.S(190 + 118)), true);
            blackBox.TextChanged += (s, e) => AdvChanged();
            tip.SetToolTip(blackBox, "Her satıra bir site. Alt alan adları da kapsanır (discord.com → cdn.discord.com).");

            advMsg = NewLabel("", Theme.F(8.25f), Theme.Muted, ContentAlignment.TopLeft);
            advMsg.SetBounds(rx, content.Height - Theme.S(110), rw, Theme.S(44));
            p.Controls.Add(advMsg);

            var reset = new FlatButton("Varsayılan", false) { Bounds = new Rectangle(rx, content.Height - Theme.S(60), Theme.S(110), Theme.S(38)) };
            reset.Click += (s, e) => LoadAdvUi(new DpiOptions(), "Varsayılanlar yüklendi. Kalıcı olması için \"Kaydet ve uygula\"ya bas.");
            var save = new FlatButton("Kaydet ve uygula", true) { Bounds = new Rectangle(reset.Right + Theme.S(10), reset.Top, rw - reset.Width - Theme.S(10), Theme.S(38)) };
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
                ShowAdvMsg(f.Flag + " zaten ekli.", Theme.Amp);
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
            if (err != null) ShowAdvMsg(err, Theme.Amp);
            else if (advMsg.ForeColor == Theme.Amp) ShowAdvMsg("", Theme.Muted);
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
                ShowAdvMsg("Kaydedildi. Erişim yeni ayarla yeniden açılıyor…", Theme.Amp);
            }
            else ShowAdvMsg("Kaydedildi. Bağlantı sayfasında Aç'a basınca bu ayarla açılır.", Theme.Amp);
        }

        // ---------------- Günlük sayfası ----------------

        private void BuildLogPage()
        {
            var p = NewPage();
            int m = Theme.S(28);
            var host = new Panel { BackColor = Theme.Bg, Bounds = new Rectangle(m, Theme.S(12), content.Width - m - Theme.S(12), content.Height - Theme.S(84)) };
            logBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None,
                BackColor = Theme.Bg, ForeColor = Theme.Text, Font = new Font("Consolas", 9.25f), Dock = DockStyle.Fill, WordWrap = true
            };
            logBox.Text = string.Join(Environment.NewLine, Log.Snapshot());
            Theme.DarkScroll(logBox);
            host.Controls.Add(logBox);
            p.Controls.Add(host);

            var copy = new FlatButton("Kopyala", false) { Bounds = new Rectangle(m, host.Bottom + Theme.S(12), Theme.S(110), Theme.S(36)) };
            copy.Click += (s, e) => { if (logBox.Text.Length > 0) Clipboard.SetText(logBox.Text); };
            var folder = new FlatButton("Klasörü aç", false) { Bounds = new Rectangle(copy.Right + Theme.S(10), copy.Top, Theme.S(120), Theme.S(36)) };
            folder.Click += (s, e) => { try { Process.Start("explorer.exe", "\"" + AppPaths.DataDir + "\""); } catch { } };
            var ver = NewLabel("XR Net " + AppPaths.Version, Theme.F(9f), Theme.Muted, ContentAlignment.MiddleRight);
            ver.SetBounds(content.Width - Theme.S(228), copy.Top, Theme.S(200), copy.Height);
            p.Controls.Add(copy); p.Controls.Add(folder); p.Controls.Add(ver);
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
            tray.BalloonTipClicked += (s, e) => ShowFromTray();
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
            bool connect = resume || (startHidden && Settings.Store.GetBool("autoConnect", true));
            // Zorunlu güncelleme bekliyorsa önce ona bakılır; GitHub'a ulaşılamazsa indirme de olamaz, program açılır
            bool checkFirst = Settings.Store.Get(MustKey, "") == AppPaths.Version;
            if (connect && !checkFirst) AutoConnect();
            connectAfterUpdate = checkFirst && connect;
            new System.Threading.Thread(WatchUpdates) { IsBackground = true, Name = "xr-guncelleme" }.Start();
            // Tweak durumunu sessizce önceden oku, sayfa açılınca hazır olsun
            BeginInvoke((Action)RefreshTweaks);
            EnsurePinnedAsync();
        }

        private void AutoConnect()
        {
            if (DpiEngine.LegacyServiceRunning())
            {
                Log.Info("Eski GoodbyeDPI servisi çalıştığı için otomatik bağlanma atlandı");
                if (tray != null) tray.ShowBalloonTip(5000, "XR Net", "Eski GoodbyeDPI servisi çalışıyor. Çakışmasın diye XR Net otomatik açılmadı; simgeye tıklayıp Aç'a bas.", ToolTipIcon.Warning);
            }
            else engine.Start(true);
        }

        // ---------------- Güncelleme ----------------

        private const int FirstCheckMs = 8000, CheckMs = 20000;
        /// <summary>Son kontrolde güncelleme zorunluydu: değer, o sırada çalışan sürüm.</summary>
        private const string MustKey = "updMust";

        /// <summary>Açılışta bakar (internet gelene kadar yeniden dener), sonra saatte bir. Kendi iş parçacığında döner.</summary>
        private void WatchUpdates()
        {
            bool ok = updater.Check(FirstCheckMs);
            if (ok) Ui(() => AnnounceUpdate(true));
            Ui(() =>
            {
                if (!connectAfterUpdate || updateLocked) return;
                connectAfterUpdate = false;
                AutoConnect();
            });
            for (int wait = 30; !IsDisposed;)
            {
                System.Threading.Thread.Sleep(TimeSpan.FromSeconds(!ok ? wait : updateLocked ? 600 : 3600));
                if (!ok) wait = Math.Min(wait * 2, 900);
                bool first = !ok && updater.Found == null;
                ok = updater.Check(CheckMs);
                if (ok) Ui(() => AnnounceUpdate(first));
            }
        }

        /// <param name="startup">Program yeni açıldı: uyarı hemen gösterilir. Değilse pencere bir dahaki açılışını bekler, araya girmez.</param>
        private void AnnounceUpdate(bool startup)
        {
            var found = updater.Found;
            bool must = found != null && found.Forced;
            Settings.Store.Set(MustKey, must ? AppPaths.Version : "");
            if (must) { LockForUpdate(found); return; }
            if (updateLocked) UnlockUpdate(); // zorunlu sürüm yayından kaldırıldı
            if (found == null || updateAsked == found.Name) return;
            bool news = !updatePending;
            updatePending = true;
            if (startup && Visible) AskUpdate();
            else if (news && !Visible && tray != null) tray.ShowBalloonTip(8000, "XR Net " + found.Name + " çıktı", "Güncellemek için tıkla.", ToolTipIcon.None);
        }

        private void AskUpdate()
        {
            updatePending = false;
            if (updateLocked || updater.Found == null || updater.Step == UpdateStep.Downloading || updater.Step == UpdateStep.Installing) return;
            updateAsked = updater.Found.Name;
            OpenUpdateView();
        }

        /// <summary>Erteleme hakkı bitti: güncellenene kadar erişim kapanır, pencerede sadece güncelleme ekranı kalır.</summary>
        private void LockForUpdate(UpdateInfo found)
        {
            if (updateLocked) return;
            updateLocked = true;
            updatePending = false;
            if (engine.State != DpiState.Off) { connectAfterUpdate = true; engine.Stop(); }
            Log.Info("Güncelleme zorunlu: {0} kurulana kadar erişim kapalı", found.Name);
            OpenUpdateView();
            if (!Visible) ShowFromTray();
        }

        private void UnlockUpdate()
        {
            updateLocked = false;
            CoverWithUpdate(false);
            if (!connectAfterUpdate) return;
            connectAfterUpdate = false;
            AutoConnect();
        }

        private void OpenUpdateView()
        {
            if (updater.Found == null) return;
            ShowUpdateState();
            CoverWithUpdate(true);
        }

        /// <summary>Güncelleme ekranını açar ya da kapatır; altta kalan sayfa gizlenir ki klavyeyle ona geçilmesin.</summary>
        private void CoverWithUpdate(bool on)
        {
            updateView.Visible = on;
            if (on) updateView.BringToFront();
            pages[page].Visible = !on;
        }

        private void InstallUpdate()
        {
            if (previewMode) return;
            bool on = engine.State == DpiState.On || engine.State == DpiState.Working;
            updater.Install(!Visible, on || connectAfterUpdate);
        }

        private void ShowUpdateState()
        {
            var step = updater.Step;
            var found = updater.Found;
            updateBtn.Visible = found != null;
            if (found == null) // yeni sürüm yok ya da yayından kaldırıldı
            {
                Settings.Store.Set(MustKey, "");
                updatePending = false;
                if (updateLocked) UnlockUpdate();
                else if (updateView.Visible) CoverWithUpdate(false);
                return;
            }
            updateBtn.Text = step == UpdateStep.Downloading ? "İniyor %" + (int)(updater.Progress * 100)
                : step == UpdateStep.Installing ? "Kuruluyor" : step == UpdateStep.Failed ? "Güncellenemedi" : "Güncelleme var";
            updateBtn.Invalidate();
            updateView.Update(found, step, updater.Progress, updater.Error, updateLocked, found.Left);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (Visible && updatePending) AskUpdate();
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
            line.Dispose();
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
            ShowMode(GoMode.Busy, "Vazgeç");
            statusLbl.Set("Bağlanıyor", Theme.Text); subLbl.Set("Açılıyor: TR Standart + DNS", Theme.Muted);
            Snap(Path.Combine(dir, "1b-erisim-baglaniyor.png"));
            ShowMode(GoMode.On, "Kapat");
            var rnd = new Random(7);
            for (int i = 0; i < LinePing.Keep; i++) line.Add(i == 21 ? float.NaN : 11 + (float)rnd.NextDouble() * 9);
            statusLbl.Set("Erişim açık", Theme.Text); subLbl.Set("2/2 test sitesi açık, 1,4 sn'de bağlandı", Theme.Muted);
            ispLbl.Set("Türk Telekom", Theme.Text); profileLbl.Set("TR Standart + DNS", Theme.Muted);
            foreach (InfoRow r in siteRows.Controls) r.Set("açılıyor", Theme.Muted);
            Snap(Path.Combine(dir, "2-erisim-acik.png"));
            SelectPage(1);
            TweakManager.Refresh();
            UpdateTweakUi();
            for (int i = 0; i < 56; i++) trace.Add(187 * (1 - Math.Exp(-i / 6.0)) + 9 * Math.Sin(i * 1.3), false);
            for (int i = 0; i < 50; i++) trace.Add(21 * (1 - Math.Exp(-i / 5.0)) + Math.Sin(i * 1.7), true);
            trace.SetInstant(187.4); trace.Caption = "Mbps indirme";
            pingRow.Set("9 ms, dalgalanma 2", Theme.Muted); downRow.Set("187 Mbps", Theme.Muted); upRow.Set("21,3 Mbps", Theme.Muted);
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
            var sample = new UpdateInfo { Version = new Version(1, 5, 0), Notes = new[] { "Örnek not: bağlantı daha hızlı toparlanıyor", "Örnek not: yeni indirme göstergesi" } };
            updateBtn.Visible = true;
            CoverWithUpdate(true);
            updateView.Update(sample, UpdateStep.Available, 0, null, false, 2);
            Snap(Path.Combine(dir, "7-guncelleme.png"));
            updateView.Update(sample, UpdateStep.Downloading, 0.43, null, false, 2);
            Snap(Path.Combine(dir, "7b-guncelleme-iniyor.png"));
            updateView.Update(sample, UpdateStep.Available, 0, null, true, 0);
            Snap(Path.Combine(dir, "7c-guncelleme-zorunlu.png"));
            updateBtn.Visible = false;
            CoverWithUpdate(false);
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
            hat.SkipTransitions();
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
