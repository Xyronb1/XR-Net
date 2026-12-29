using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace XRNet
{
    /// <summary>Renkler, ölçek ve çizim yardımcıları.</summary>
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(0, 0, 0);
        public static readonly Color Card = Color.FromArgb(18, 18, 18);     // yazı kutusu, menü, pencere
        public static readonly Color CardHi = Color.FromArgb(44, 44, 44);
        public static readonly Color Line = Color.FromArgb(46, 46, 46);
        public static readonly Color Text = Color.FromArgb(255, 255, 255);
        public static readonly Color Muted = Color.FromArgb(170, 170, 170);
        public static readonly Color Faint = Color.FromArgb(110, 110, 110);
        // Siyah üstüne beyaz; vurgu da beyaz. Kırmızı sadece kopuk hat, kayıp paket ve hata için.
        public static readonly Color Amp = Color.FromArgb(255, 255, 255);
        public static readonly Color OnAmp = Color.FromArgb(0, 0, 0);
        // Hattın kendisi gri kalır ki üstünden geçen beyaz nokta görünsün: Wire akım varken, Idle yokken.
        public static readonly Color Wire = Color.FromArgb(140, 140, 140);
        public static readonly Color Idle = Color.FromArgb(74, 74, 74);
        public static readonly Color Red = Color.FromArgb(242, 131, 108);

        public static float Scale = 1f;
        public static int S(float v) { return (int)Math.Round(v * Scale); }

        private static readonly Dictionary<string, Font> Fonts = new Dictionary<string, Font>();
        // Telefondaki yazı tipleri; exe'nin içinden gelir. Her dosya ayrı koleksiyonda: GDI+ aynı aileden iki dosyayı karıştırıyor.
        private static readonly List<PrivateFontCollection> Loaded = new List<PrivateFontCollection>(); // serbest kalırsa yazı bozulur
        private static readonly FontFamily Body = Load("Roboto-Regular"), BodyBold = Load("Roboto-Bold"),
            Narrow = Load("RobotoCondensed-Regular"), NarrowBold = Load("RobotoCondensed-Bold");

        [DllImport("gdi32.dll")] private static extern IntPtr AddFontMemResourceEx(IntPtr data, int size, IntPtr reserved, out int count);

        private static FontFamily Load(string name)
        {
            using (var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("font." + name + ".ttf"))
            {
                if (s == null) return new FontFamily("Segoe UI");
                var data = new byte[s.Length];
                s.Read(data, 0, data.Length);
                IntPtr mem = Marshal.AllocCoTaskMem(data.Length); // GDI+ belleği kopyalamaz: süreç boyunca durur
                Marshal.Copy(data, 0, mem, data.Length);
                int count;
                AddFontMemResourceEx(mem, data.Length, IntPtr.Zero, out count); // yazı kutuları GDI kullanır
                var set = new PrivateFontCollection();
                set.AddMemoryFont(mem, data.Length);
                Loaded.Add(set);
                return set.Families[0];
            }
        }

        private static Font Make(FontFamily family, float size)
        {
            return new Font(family, size, family.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Point);
        }

        private static Font Cached(string key, Func<Font> make)
        {
            Font f;
            if (!Fonts.TryGetValue(key, out f)) Fonts[key] = f = make();
            return f;
        }

        /// <summary>Gövde yazısı.</summary>
        public static Font F(float size, bool bold = false)
        {
            return Cached("b" + size + bold, () => Make(bold ? BodyBold : Body, size));
        }

        /// <summary>Dar yazı: durum, sayılar ve düğmeler (telefondaki gibi).</summary>
        public static Font N(float size, bool bold = true)
        {
            return Cached("n" + size + bold, () => Make(bold ? NarrowBold : Narrow, size));
        }

        public static Font Icons(float size) { return Cached("i" + size, () => new Font("Segoe MDL2 Assets", size, FontStyle.Regular, GraphicsUnit.Point)); }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr h, string app, string ids);

        /// <summary>Kaydırma çubuğunu koyu yapar (Windows 10 1809+; eskide etkisizdir).</summary>
        public static void DarkScroll(Control c)
        {
            c.HandleCreated += (s, e) => { try { SetWindowTheme(c.Handle, "DarkMode_Explorer", null); } catch (Exception) { } };
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Hq(Graphics g)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        }

        public static void Draw(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment h = StringAlignment.Center, StringAlignment v = StringAlignment.Center)
        {
            // Büyük yazıda ızgaraya oturtma kenarları tırtıklı gösterir
            g.TextRenderingHint = f.SizeInPoints >= 13f ? TextRenderingHint.AntiAlias : TextRenderingHint.ClearTypeGridFit;
            using (var sf = new StringFormat { Alignment = h, LineAlignment = v, Trimming = StringTrimming.EllipsisCharacter })
            using (var b = new SolidBrush(c))
                g.DrawString(s ?? "", f, b, r, sf);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
    }

    internal interface IAnimated
    {
        bool IsDisposed { get; }
        /// <summary>Bir kare ilerletir (dt saniye). true: animasyon sürüyor, saat çalışmaya devam etsin.</summary>
        bool Animate(float dt);
    }

    /// <summary>
    /// Tek ortak animasyon saati. Animasyonlar zamana göre (dt) ilerler; kare gecikse de hız sabit kalır.
    /// Kareleri zamanlayıcı değil ekranın yenilenmesi başlatır: eşit aralıkla gelirler, hareket titremez (60 Hz'de 60, 165 Hz'de 82 kare).
    /// Sadece animasyon varken çalışır; o sürede zamanlayıcı çözünürlüğü 1 ms'ye çekilir (Windows 10 2004+ sadece bu süreci etkiler).
    /// </summary>
    internal static class Animator
    {
        private static readonly List<IAnimated> Items = new List<IAnimated>();
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private const double MinFrame = 0.0075; // hızlı ekranlarda her yenileme değil, bundan sık olmayan ilk yenileme
        private static Control pump;            // kareleri arayüz iş parçacığına taşır
        private static volatile bool running, busy;
        private static volatile int beat;      // her çalışmanın numarası: eski saat iş parçacığı yenisiyle birlikte dönmesin
        private static double last;
        private static bool hiRes;
        /// <summary>Toplam kare sayısı (FPS ölçümü için).</summary>
        public static int Frames;

        /// <summary>Windows'ta "animasyonları göster" kapalıysa false: her şey anında son haline geçer.</summary>
        public static readonly bool Enabled = ClientAnimations();

        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(int action, int param, ref bool value, int flags);

        private static bool ClientAnimations()
        {
            bool on = true;
            try { return !SystemParametersInfo(0x1042, 0, ref on, 0) || on; } // SPI_GETCLIENTAREAANIMATION
            catch (Exception) { return true; }
        }

        [DllImport("dwmapi.dll")] private static extern int DwmFlush();
        [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);

        public static void Run(IAnimated a)
        {
            if (!Items.Contains(a)) Items.Add(a);
            if (running) return;
            if (pump == null) { pump = new Control(); pump.CreateControl(); }
            last = Clock.Elapsed.TotalSeconds;
            if (!hiRes) { try { timeBeginPeriod(1); hiRes = true; } catch { } }
            running = true; busy = false;
            int id = ++beat;
            new Thread(() => Beat(id)) { IsBackground = true, Name = "xr-kare" }.Start();
        }

        /// <summary>Ekran her yenilendiğinde, önceki kare bittiyse yeni kare ister.</summary>
        private static void Beat(int id)
        {
            double sent = 0;
            while (running && id == beat)
            {
                bool synced;
                try { synced = DwmFlush() >= 0; }
                catch (DllNotFoundException) { synced = false; }
                if (!synced) Thread.Sleep(15); // uzak masaüstü vb.: ekran bilgisi yok
                double now = Clock.Elapsed.TotalSeconds;
                if (busy || now - sent < MinFrame) { if (now - sent < 0.001) Thread.Sleep(1); continue; }
                sent = now;
                busy = true;
                try { pump.BeginInvoke((Action<double>)Tick, now); }
                catch (InvalidOperationException) { running = false; } // pencere kapandı
            }
        }

        private static void Tick(double now)
        {
            if (!running) return;
            float dt = Enabled ? (float)Math.Min(0.1, Math.Max(0.001, now - last)) : 10f;
            last = now;
            Frames++;
            Step(dt);
            busy = false;
            if (Items.Count == 0)
            {
                running = false;
                if (hiRes) { try { timeEndPeriod(1); } catch { } hiRes = false; }
            }
        }

        private static void Step(float dt)
        {
            var moved = Items.ToArray();
            foreach (var a in moved)
            {
                bool more;
                try { more = !a.IsDisposed && a.Animate(dt); }
                catch (ObjectDisposedException) { more = false; }
                if (!more) Items.Remove(a);
            }
            foreach (var a in moved)
            {
                var c = a as Control;
                if (c != null && !c.IsDisposed && c.Visible) c.Update(); // boyamayı kuyruğa bırakma: kare hemen ekrana gitsin
            }
        }

        /// <summary>Ekran görüntüsü için animasyonları anında sona sarar.</summary>
        public static void FastForward(float seconds)
        {
            for (float t = 0; t < seconds; t += 1 / 60f) Step(1 / 60f);
        }

        /// <summary>cur değerini target'a doğru en fazla delta kadar yaklaştırır; varmadıysa more=true.</summary>
        public static float Toward(float cur, float target, float delta, ref bool more)
        {
            if (cur < target) cur = Math.Min(target, cur + delta);
            else if (cur > target) cur = Math.Max(target, cur - delta);
            if (cur != target) more = true;
            return cur;
        }

        public static float Ease(float t) { t = Math.Max(0, Math.Min(1, t)); return t * t * (3 - 2 * t); }
    }

    /// <summary>Çift tamponlu, yumuşak hover/basma geçişli temel kontrol.</summary>
    internal class XControl : Control, IAnimated
    {
        protected bool Hover;
        protected bool Down;
        /// <summary>0..1 arası yumuşatılmış hover ve basma değerleri (çizimde renk karıştırmak için).</summary>
        protected float HoverT, DownT;

        public XControl()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.UserPaint | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
        }

        protected void StartAnim() { Animator.Run(this); }

        /// <summary>Sadece gösterge: klavyeyle gezilirken atlanır.</summary>
        protected void MakePassive() { SetStyle(ControlStyles.Selectable, false); TabStop = false; }

        /// <summary>Klavyeyle gelinen kontrolün çerçevesi (fareyle tıklayınca görünmez).</summary>
        protected void DrawFocus(Graphics g, RectangleF r, float radius) { DrawFocus(g, r, radius, Theme.Text); }

        protected void DrawFocus(Graphics g, RectangleF r, float radius, Color c)
        {
            if (!Focused || !ShowFocusCues) return;
            using (var p = Theme.Round(r, radius))
            using (var pen = new Pen(c, Theme.S(1.5f)))
                g.DrawPath(pen, p);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Down = false; StartAnim(); base.OnLostFocus(e); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && TabStop) { Down = true; StartAnim(); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && Down) { Down = false; StartAnim(); e.Handled = true; OnClick(EventArgs.Empty); }
            base.OnKeyUp(e);
        }

        /// <summary>Alt sınıflar kendi animasyonlarını ekler; base çağrısı hover/basma geçişini yapar.</summary>
        public virtual bool Animate(float dt)
        {
            bool more = false;
            HoverT = Animator.Toward(HoverT, Hover ? 1 : 0, dt / 0.14f, ref more);
            DownT = Animator.Toward(DownT, Down ? 1 : 0, dt / 0.08f, ref more);
            Invalidate();
            return more;
        }

        protected override void OnMouseEnter(EventArgs e) { Hover = true; StartAnim(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = false; Down = false; StartAnim(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Down = true; StartAnim(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; StartAnim(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    }

    /// <summary>Üst sıradaki sayfa adı. Seçili sayfanın altındaki akım çizgisini NavMarker kaydırır.</summary>
    internal sealed class NavItem : XControl
    {
        private bool selected;
        private float selT;
        public bool Selected { get { return selected; } set { if (selected == value) return; selected = value; StartAnim(); } }

        public NavItem(string text) { Text = text; AccessibleRole = AccessibleRole.PageTab; }

        /// <summary>Yazının kapladığı genişlik (çizgi bu kadar uzar).</summary>
        public int TextWidth { get { using (var g = CreateGraphics()) return (int)Math.Ceiling(g.MeasureString(Text, Theme.F(10.5f), PointF.Empty, StringFormat.GenericTypographic).Width); } }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            selT = Animator.Toward(selT, selected ? 1 : 0, dt / 0.2f, ref more);
            return more;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            Theme.Draw(g, Text, Theme.F(10.5f), Theme.Mix(Theme.Muted, Theme.Text, Math.Max(Animator.Ease(selT), Animator.Ease(HoverT))), ClientRectangle);
            DrawFocus(g, new RectangleF(Theme.S(2), Theme.S(9), Width - Theme.S(4), Height - Theme.S(18)), Theme.S(8));
        }
    }

    /// <summary>Seçili sayfanın altındaki akım çizgisi: önü hızlı, arkası yavaş gider; kayarken uzar, varınca toplanır.</summary>
    internal sealed class NavMarker : XControl
    {
        private float left, right, toLeft, toRight;

        public NavMarker() { BackColor = Theme.Amp; Cursor = Cursors.Default; MakePassive(); }

        public void MoveTo(int x, int width, bool instant)
        {
            toLeft = x; toRight = x + width;
            if (instant || !Animator.Enabled) { left = toLeft; right = toRight; Place(); }
            else StartAnim();
        }

        private void Place() { SetBounds((int)Math.Round(left), Top, Math.Max(1, (int)Math.Round(right - left)), Height); }

        public override bool Animate(float dt)
        {
            bool forward = toRight > right;
            left += (toLeft - left) * (float)(1 - Math.Exp(-dt * (forward ? 11 : 24)));
            right += (toRight - right) * (float)(1 - Math.Exp(-dt * (forward ? 24 : 11)));
            bool more = Math.Abs(toLeft - left) > 0.4f || Math.Abs(toRight - right) > 0.4f;
            if (!more) { left = toLeft; right = toRight; }
            Place();
            return more;
        }

        protected override void OnPaint(PaintEventArgs e) { }
    }

    /// <summary>Başlık çubuğu düğmesi (simge ve isteğe bağlı yazı).</summary>
    internal sealed class GlyphButton : XControl
    {
        public string Glyph;
        public bool Danger;
        private bool active;
        public bool Active { get { return active; } set { active = value; Invalidate(); } }

        /// <param name="glyph">Simge yazı tipindeki karakter; null ise GitHub simgesi çizilir.</param>
        public GlyphButton(string glyph, string text) { Glyph = glyph; Text = text ?? ""; AccessibleRole = AccessibleRole.PushButton; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            var r = ClientRectangle;
            if (HoverT > 0.01f)
            {
                Color hc = Danger ? Color.FromArgb(196, 43, 28) : Theme.CardHi;
                using (var b = new SolidBrush(Color.FromArgb((int)(255 * Animator.Ease(HoverT)), hc)))
                    g.FillRectangle(b, r);
            }
            Color c = Theme.Mix(active ? Theme.Text : Theme.Muted, Theme.Text, HoverT);
            DrawFocus(g, new RectangleF(Theme.S(3), Theme.S(6), r.Width - Theme.S(6), r.Height - Theme.S(12)), Theme.S(8));
            if (Text.Length == 0)
            {
                Theme.Draw(g, Glyph, Theme.Icons(9), c, r);
                return;
            }
            float iconW = Theme.S(26);
            var size = g.MeasureString(Text, Theme.F(9f));
            float x = (r.Width - iconW - size.Width) / 2;
            float mark = Theme.S(15);
            if (Glyph == null) GitHubMark.Draw(g, new RectangleF(x + (iconW - mark) / 2, (r.Height - mark) / 2, mark, mark), c);
            else Theme.Draw(g, Glyph, Theme.Icons(10.5f), c, new RectangleF(x, 0, iconW, r.Height));
            Theme.Draw(g, Text, Theme.F(9f), c, new RectangleF(x + iconW - Theme.S(4), 0, size.Width + Theme.S(4), r.Height), StringAlignment.Near);
        }
    }

    /// <summary>GitHub simgesi (Primer Octicons "mark-github", MIT): 16x16 alanda eğriler.</summary>
    internal static class GitHubMark
    {
        private static readonly float[] P =
        {
            6.766f, 11.328f, 4.703f, 11.078f, 3.25f, 9.594f, 3.25f, 7.672f, 3.25f, 6.891f, 3.531f, 6.047f, 4f, 5.484f,
            3.797f, 4.969f, 3.828f, 3.875f, 4.063f, 3.422f, 4.688f, 3.344f, 5.531f, 3.672f, 6.031f, 4.125f, 6.625f, 3.938f,
            7.25f, 3.844f, 8.016f, 3.844f, 8.781f, 3.844f, 9.406f, 3.938f, 9.969f, 4.109f, 10.453f, 3.672f, 11.313f, 3.344f,
            11.938f, 3.422f, 12.156f, 3.844f, 12.188f, 4.937f, 11.984f, 5.469f, 12.484f, 6.062f, 12.75f, 6.859f, 12.75f, 7.672f,
            12.75f, 9.594f, 11.297f, 11.047f, 9.203f, 11.312f, 9.734f, 11.656f, 10.093f, 12.406f, 10.093f, 13.266f, 10.093f, 13.808f,
            10.093f, 14.349f, 10.093f, 14.891f, 10.093f, 15.359f, 10.484f, 15.625f, 10.953f, 15.438f, 13.781f, 14.359f, 16f, 11.53f,
            16f, 8.03f, 16f, 3.61f, 12.406f, 0f, 7.984f, 0f, 3.563f, 0f, 0f, 3.61f, 0f, 8.031f,
            -0.009f, 11.347f, 2.058f, 14.314f, 5.172f, 15.453f, 5.594f, 15.609f, 6f, 15.328f, 6f, 14.906f, 6f, 14.489f,
            6f, 14.073f, 6f, 13.656f, 5.781f, 13.75f, 5.5f, 13.812f, 5.25f, 13.812f, 4.219f, 13.812f, 3.61f, 13.25f,
            3.172f, 12.203f, 3f, 11.781f, 2.812f, 11.531f, 2.453f, 11.484f, 2.266f, 11.469f, 2.203f, 11.391f, 2.203f, 11.297f,
            2.203f, 11.109f, 2.516f, 10.969f, 2.828f, 10.969f, 3.281f, 10.969f, 3.672f, 11.25f, 4.078f, 11.829f, 4.391f, 12.281f,
            4.718f, 12.484f, 5.109f, 12.484f, 5.5f, 12.484f, 5.75f, 12.344f, 6.109f, 11.984f, 6.375f, 11.719f, 6.579f, 11.484f,
            6.766f, 11.328f
        };

        public static void Draw(Graphics g, RectangleF r, Color c)
        {
            float k = r.Width / 16f;
            var pts = new PointF[P.Length / 2];
            for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(r.X + P[i * 2] * k, r.Y + P[i * 2 + 1] * k);
            using (var path = new GraphicsPath())
            using (var b = new SolidBrush(c))
            {
                path.AddBeziers(pts);
                path.CloseFigure();
                g.FillPath(b, path);
            }
        }
    }

    /// <summary>Metin değişince eskisi yukarı çekilir, yenisi alttan gelir.</summary>
    internal sealed class SwapText : XControl
    {
        private readonly Font font;
        private readonly StringAlignment valign;
        private string shown = "", old = "";
        private Color color, oldColor;
        private float t = 1f;

        /// <summary>true: yazı sağa yaslanır.</summary>
        public bool AlignRight;

        public SwapText(Font font, Color color, StringAlignment valign)
        {
            this.font = font; this.color = oldColor = color; this.valign = valign;
            Cursor = Cursors.Default;
            AccessibleRole = AccessibleRole.StaticText;
            MakePassive();
        }

        public void Set(string text, Color c)
        {
            text = text ?? "";
            if (text == shown && c == color) return;
            old = shown; oldColor = color;
            bool moved = text != shown;
            shown = text; color = c;
            Text = text;
            t = moved && Visible && Animator.Enabled ? 0f : 1f;
            StartAnim();
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            t = Animator.Toward(t, 1f, dt / 0.26f, ref more);
            return more;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float k = Animator.Ease(t), shift = Math.Min(Height, Theme.S(26)) * 0.5f;
            var side = AlignRight ? StringAlignment.Far : StringAlignment.Near;
            if (t < 1f) Theme.Draw(g, old, font, Theme.Mix(oldColor, BackColor, Math.Min(1f, k * 1.7f)), new RectangleF(0, -shift * k, Width, Height), side, valign);
            Theme.Draw(g, shown, font, Theme.Mix(BackColor, color, k), new RectangleF(0, shift * (1 - k), Width, Height), side, valign);
        }
    }

    /// <summary>
    /// Hız testi: büyük sayı ve ölçülen anlık hızın çizgisi. İndirme beyaz, yükleme akım renginde çizilir;
    /// ölçek en yüksek değere göre yumuşakça büyür.
    /// </summary>
    internal sealed class SpeedTrace : XControl
    {
        private const int Samples = 56;
        private readonly List<float> down = new List<float>(), up = new List<float>();
        private double target, value;
        private float top = 10f;
        private int skipped;
        private string caption = "Mbps, henüz ölçülmedi";
        public bool Empty = true;

        public SpeedTrace() { Cursor = Cursors.Default; AccessibleRole = AccessibleRole.Graphic; MakePassive(); }

        public string Caption { get { return caption; } set { caption = value; AccessibleName = value; Invalidate(); } }

        public void Clear() { down.Clear(); up.Clear(); skipped = 0; target = value = 0; top = 10f; Empty = false; Invalidate(); }

        public void Add(double mbps, bool upload)
        {
            target = Math.Max(0, mbps);
            // Yüklemenin ilk anı hattı değil, dolan tamponu gösterir: çizgiye girmez
            if (upload && skipped < 2) { skipped++; StartAnim(); return; }
            (upload ? up : down).Add((float)target);
            StartAnim();
        }

        /// <summary>Sonucu yazar; çizgi olduğu gibi kalır.</summary>
        public void Show(double mbps) { target = Math.Max(0, mbps); Empty = false; StartAnim(); }

        public void SetInstant(double v) { target = value = Math.Max(0, v); top = Peak(); Empty = false; Invalidate(); }

        private float Peak() { return Math.Max(10f, down.Concat(up).DefaultIfEmpty(0f).Max()) * 1.08f; }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            float k = Animator.Enabled ? (float)(1 - Math.Exp(-dt * 7.5)) : 1f;
            value += (target - value) * k;
            if (Math.Abs(target - value) < Math.Max(0.02, target * 0.001)) value = target; else more = true;
            float peak = Peak();
            top += (peak - top) * k;
            if (Math.Abs(peak - top) < peak * 0.002f) top = peak; else more = true;
            return more;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            string num = Empty ? "–" : value >= 100 ? value.ToString("0") : value.ToString("0.0");
            Theme.Draw(g, num, Theme.N(56f, false), Empty ? Theme.Faint : Theme.Text, new RectangleF(-Theme.S(16), -Theme.S(8), Width + Theme.S(16), Theme.S(82)), StringAlignment.Near);
            Theme.Draw(g, caption, Theme.F(10f), Theme.Muted, new RectangleF(-Theme.S(2), Theme.S(70), Width, Theme.S(22)), StringAlignment.Near);

            var r = new RectangleF(0, Theme.S(106), Width - 1, Height - Theme.S(112));
            using (var pen = new Pen(Theme.Line))
                for (int i = 0; i < 3; i++) g.DrawLine(pen, r.X, r.Y + r.Height * i / 2, r.Right, r.Y + r.Height * i / 2);
            Trace(g, r, up, Theme.Wire);
            Trace(g, r, down, Theme.Text);
        }

        private void Trace(Graphics g, RectangleF r, List<float> v, Color c)
        {
            if (v.Count == 0) return;
            float n = Math.Max(Samples, v.Count) - 1;
            var pts = v.Select((x, i) => new PointF(r.X + r.Width * i / n, r.Bottom - r.Height * Math.Min(1f, x / top))).ToArray();
            using (var pen = new Pen(c, Theme.S(2.5f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                if (pts.Length > 1) g.DrawCurve(pen, pts, 0.35f);
            float d = Theme.S(4);
            var end = pts[pts.Length - 1];
            using (var b = new SolidBrush(c)) g.FillEllipse(b, end.X - d, end.Y - d, d * 2, d * 2);
        }
    }

    /// <summary>Yumuşak köşeli düğme: ana iş beyaz dolgulu, diğerleri sadece çizgi. Basınca hafifçe çöker.</summary>
    internal sealed class FlatButton : XControl
    {
        private bool primary;
        private float fillT, pressT;
        public float TextSize = 9.5f;
        public bool Primary { get { return primary; } set { if (primary == value) return; primary = value; StartAnim(); } }

        public FlatButton(string text, bool primary)
        {
            Text = text; this.primary = primary; fillT = primary ? 1 : 0;
            AccessibleRole = AccessibleRole.PushButton;
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            fillT = Animator.Toward(fillT, primary ? 1 : 0, dt / 0.22f, ref more);
            pressT = Animator.Toward(pressT, Down ? 1 : 0, dt / (Down ? 0.06f : 0.18f), ref more);
            return more;
        }

        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float sink = Animator.Ease(pressT) * Theme.S(1.5f);
            var r = new RectangleF(1 + sink, 1 + sink, Width - 3 - sink * 2, Height - 3 - sink * 2);
            float f = Enabled ? Animator.Ease(fillT) : 0f, h = Animator.Ease(HoverT);
            using (var p = Theme.Round(r, Math.Min(r.Height * 0.34f, Theme.S(15))))
            {
                if (f < 1f) using (var pen = new Pen(Color.FromArgb((int)(255 * (1 - f)), Theme.Mix(Enabled ? Theme.CardHi : Theme.Card, Theme.Faint, Enabled ? 0.35f + h * 0.65f : 0f)), 1.4f * Theme.Scale))
                    g.DrawPath(pen, p);
                if (f > 0f)
                {
                    using (var b = new SolidBrush(Color.FromArgb((int)(255 * f), Theme.Mix(Theme.Amp, Theme.Muted, h * 0.3f))))
                        g.FillPath(b, p);
                }
            }
            Theme.Draw(g, Text, Theme.N(TextSize + 1f), Enabled ? Theme.Mix(Theme.Text, Theme.OnAmp, f) : Theme.Faint, r);
            DrawFocus(g, RectangleF.Inflate(r, -Theme.S(3), -Theme.S(3)), Theme.S(10), f > 0.5f ? Theme.OnAmp : Theme.Amp);
        }
    }

    /// <summary>Alt alta satırlar; kutu yok, aralarını ince çizgi ayırır. Satır sayısı değişebilir.</summary>
    internal sealed class RowList : Panel
    {
        private readonly List<InfoRow> rows = new List<InfoRow>();
        private readonly int rowHeight;

        public RowList(int rowHeight) { this.rowHeight = rowHeight; DoubleBuffered = true; BackColor = Theme.Bg; }

        /// <summary>Satırları bu adlarla kurar (aynıysa dokunmaz) ve yüksekliği ayarlar.</summary>
        public IList<InfoRow> SetLabels(IList<string> labels)
        {
            if (labels.SequenceEqual(rows.Select(r => r.Label))) return rows;
            SuspendLayout();
            foreach (var r in rows) { Controls.Remove(r); r.Dispose(); }
            rows.Clear();
            for (int i = 0; i < labels.Count; i++)
            {
                var row = new InfoRow(labels[i], i < labels.Count - 1) { Bounds = new Rectangle(0, i * rowHeight, Width, rowHeight) };
                rows.Add(row);
                Controls.Add(row);
            }
            Height = labels.Count * rowHeight;
            ResumeLayout();
            return rows;
        }
    }

    /// <summary>Ad solda, değer sağda; değer değişince yumuşakça yer değiştirir.</summary>
    internal sealed class InfoRow : XControl
    {
        private readonly string label;
        private readonly bool line;
        public string Label { get { return label; } }
        private string value = "–", old = "";
        private Color color = Theme.Muted, oldColor = Theme.Muted;
        private float t = 1f;

        public InfoRow(string label, bool line)
        {
            this.label = label; this.line = line;
            Cursor = Cursors.Default;
            AccessibleRole = AccessibleRole.StaticText; AccessibleName = label;
            MakePassive();
        }

        public void Set(string v, Color c)
        {
            v = v ?? "";
            if (v == value && c == color) return;
            t = v != value && Visible && Animator.Enabled ? 0f : 1f;
            old = value; oldColor = color;
            value = v; color = c;
            AccessibleName = label + ": " + v;
            StartAnim();
        }

        /// <summary>Hızla değişen sayılar için: geçiş yapmadan yazar.</summary>
        public void SetLive(string v) { value = v; color = Theme.Text; t = 1f; AccessibleName = label + ": " + v; Invalidate(); }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            t = Animator.Toward(t, 1f, dt / 0.24f, ref more);
            return more;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float lw = Width * 0.42f, k = Animator.Ease(t), shift = Theme.S(9);
            Theme.Draw(g, label, Theme.F(9.75f), Theme.Text, new RectangleF(-Theme.S(2), 0, lw, Height), StringAlignment.Near);
            if (t < 1f) Theme.Draw(g, old, Theme.F(9.75f), Theme.Mix(oldColor, BackColor, Math.Min(1f, k * 1.7f)), new RectangleF(lw, -shift * k, Width - lw, Height), StringAlignment.Far);
            Theme.Draw(g, value, Theme.F(9.75f), Theme.Mix(BackColor, color, k), new RectangleF(lw, shift * (1 - k), Width - lw, Height), StringAlignment.Far);
            if (line) using (var pen = new Pen(Theme.Line)) g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
        }
    }

    /// <summary>Sayfa geçişi: yeni sayfanın görüntüsü kısa bir mesafe kayarak belirir, sonra gerçek sayfa kalır.</summary>
    internal sealed class PageSlide : XControl
    {
        private Bitmap shot;
        private float t = 1f;
        private int dir;

        public PageSlide() { Visible = false; Cursor = Cursors.Default; MakePassive(); }

        public void Play(Control page, int direction)
        {
            if (!Animator.Enabled || page.Width <= 0 || page.Height <= 0) return;
            if (shot != null) shot.Dispose();
            shot = new Bitmap(page.Width, page.Height);
            page.DrawToBitmap(shot, new Rectangle(0, 0, page.Width, page.Height));
            dir = direction; t = 0f;
            Bounds = page.Bounds;
            Visible = true;
            BringToFront();
            StartAnim();
        }

        public override bool Animate(float dt)
        {
            t = Math.Min(1f, t + dt / 0.2f);
            if (t >= 1f)
            {
                Visible = false;
                if (shot != null) { shot.Dispose(); shot = null; }
                return false;
            }
            Invalidate();
            return true;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (shot == null) return;
            float k = 1 - (1 - t) * (1 - t) * (1 - t);
            e.Graphics.DrawImageUnscaled(shot, 0, (int)Math.Round((1 - k) * Theme.S(18) * dir));
            using (var b = new SolidBrush(Color.FromArgb((int)(255 * (1 - k)), Theme.Bg))) e.Graphics.FillRectangle(b, ClientRectangle);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && shot != null) { shot.Dispose(); shot = null; }
            base.Dispose(disposing);
        }
    }

    /// <summary>Hızlandırma ayarları listesi: fare tekerleği / kaydırma çubuğu ile yumuşak kayar,
    /// satır üstüne gelince açıklama ipucu gösterir.</summary>
    internal sealed class TweakList : XControl
    {
        private readonly ToolTip tip;
        private List<Tweak> items = new List<Tweak>();
        private int hoverRow = -1;
        private float scrollY, targetY;
        private bool dragging;
        private int dragStartY;
        private float dragStartScroll;
        public int RowHeight { get { return Theme.S(26); } }

        public TweakList(ToolTip tip)
        {
            this.tip = tip; Cursor = Cursors.Default;
            AccessibleRole = AccessibleRole.List; AccessibleName = "Ağ ayarları";
        }

        public void SetItems(List<Tweak> list) { items = list; ScrollTo(0, true); }

        private int ContentHeight { get { return items.Count * RowHeight; } }
        private float MaxScroll { get { return Math.Max(0, ContentHeight - Height); } }
        private bool CanScroll { get { return MaxScroll > 0; } }
        private int BarWidth { get { return Theme.S(5); } }

        private RectangleF ThumbRect()
        {
            float h = Math.Max(Theme.S(28), Height * (float)Height / Math.Max(1, ContentHeight));
            float y = MaxScroll <= 0 ? 0 : (Height - h) * (scrollY / MaxScroll);
            return new RectangleF(Width - BarWidth - Theme.S(1), y, BarWidth, h);
        }

        private void ScrollTo(float y, bool instant)
        {
            targetY = Math.Max(0, Math.Min(MaxScroll, y));
            if (instant) scrollY = targetY;
            StartAnim();
            Invalidate();
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            float d = targetY - scrollY;
            if (Math.Abs(d) > 0.5f) { scrollY += d * Math.Min(1f, dt * 16f); more = true; }
            else scrollY = targetY;
            return more;
        }

        protected override void OnResize(EventArgs e) { ScrollTo(targetY, true); base.OnResize(e); }

        protected override void OnMouseEnter(EventArgs e) { if (CanScroll && !Focused) Focus(); base.OnMouseEnter(e); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollTo(targetY - e.Delta / 120f * RowHeight * 3, false);
            base.OnMouseWheel(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (CanScroll && e.X >= Width - BarWidth - Theme.S(8))
            {
                var th = ThumbRect();
                // Çubuğun boş yerine tıklanınca o noktaya atla, sonra sürükle
                if (e.Y < th.Top || e.Y > th.Bottom) ScrollTo((e.Y - th.Height / 2) / Math.Max(1f, Height - th.Height) * MaxScroll, true);
                dragging = true; dragStartY = e.Y; dragStartScroll = scrollY;
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e) { dragging = false; base.OnMouseUp(e); }

        protected override bool IsInputKey(Keys k) { return k == Keys.Up || k == Keys.Down || base.IsInputKey(k); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int rows = e.KeyCode == Keys.Down ? 1 : e.KeyCode == Keys.Up ? -1 : e.KeyCode == Keys.PageDown ? 8 : e.KeyCode == Keys.PageUp ? -8 : 0;
            if (rows != 0) { ScrollTo(targetY + rows * RowHeight, false); e.Handled = true; }
            base.OnKeyDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
            {
                float track = Math.Max(1f, Height - ThumbRect().Height);
                ScrollTo(dragStartScroll + (e.Y - dragStartY) / track * MaxScroll, true);
            }
            int row = (int)((e.Y + scrollY) / RowHeight);
            if (row >= items.Count || (CanScroll && e.X >= Width - BarWidth - Theme.S(8))) row = -1;
            if (row != hoverRow)
            {
                hoverRow = row;
                tip.SetToolTip(this, row >= 0 ? items[row].Description : "");
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e) { hoverRow = -1; base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            int rh = RowHeight;
            int rowW = CanScroll ? Width - BarWidth - Theme.S(8) : Width - 1;
            int first = Math.Max(0, (int)(scrollY / rh)), last = Math.Min(items.Count - 1, (int)((scrollY + Height) / rh));
            for (int i = first; i <= last; i++)
            {
                var t = items[i];
                var row = new RectangleF(0, i * rh - scrollY, rowW, rh);
                if (i == hoverRow)
                    using (var p = Theme.Round(row, Theme.S(8)))
                    using (var b = new SolidBrush(Theme.Card))
                        g.FillPath(b, p);
                else if (i > 0 && i - 1 != hoverRow)
                    using (var pen = new Pen(Theme.Card)) g.DrawLine(pen, Theme.S(8), row.Y, rowW - Theme.S(8), row.Y);

                Color c; string state;
                switch (t.Status)
                {
                    case TweakStatus.Applied: c = Theme.Muted; state = "hazır"; break;
                    case TweakStatus.Missing: c = Theme.Amp; state = "eksik"; break;
                    case TweakStatus.Failed: c = Theme.Red; state = "hata"; break;
                    case TweakStatus.Unsupported: c = Theme.Muted; state = "bu PC'de yok"; break;
                    default: c = Theme.Muted; state = "…"; break;
                }
                var titleColor = t.Status == TweakStatus.Unsupported ? Theme.Muted : Theme.Text;
                Theme.Draw(g, t.Title, Theme.F(9f), titleColor, new RectangleF(Theme.S(8), row.Y, rowW - Theme.S(104), row.Height), StringAlignment.Near);
                Theme.Draw(g, state, Theme.F(8.75f), c, new RectangleF(rowW - Theme.S(98), row.Y, Theme.S(90), row.Height), StringAlignment.Far);
            }

            if (CanScroll)
            {
                var th = ThumbRect();
                var track = new RectangleF(th.X, 0, th.Width, Height);
                using (var p = Theme.Round(track, th.Width / 2))
                using (var b = new SolidBrush(Theme.Card))
                    g.FillPath(b, p);
                using (var p = Theme.Round(th, th.Width / 2))
                using (var b = new SolidBrush(dragging ? Theme.Text : Theme.Faint))
                    g.FillPath(b, p);
            }
        }
    }

    /// <summary>Açma/kapama anahtarı (şalterin küçüğü) + yazı. Kol yayla kapanır.</summary>
    internal sealed class Toggle : XControl
    {
        private bool on;
        private float onT, vel;
        public event EventHandler CheckedChanged;
        public bool Checked
        {
            get { return on; }
            set
            {
                if (on == value) return;
                on = value;
                if (IsHandleCreated && Visible) StartAnim(); else { onT = on ? 1 : 0; Invalidate(); }
                AccessibilityNotifyClients(AccessibleEvents.StateChange, -1);
                var h = CheckedChanged; if (h != null) h(this, EventArgs.Empty);
            }
        }

        public Toggle(string text) { Text = text; }

        protected override AccessibleObject CreateAccessibilityInstance() { return new ToggleAccess(this); }

        private sealed class ToggleAccess : ControlAccessibleObject
        {
            private readonly Toggle owner;
            public ToggleAccess(Toggle t) : base(t) { owner = t; }
            public override AccessibleRole Role { get { return AccessibleRole.CheckButton; } }
            public override AccessibleStates State { get { return base.State | (owner.on ? AccessibleStates.Checked : AccessibleStates.None); } }
        }

        public override bool Animate(float dt)
        {
            bool more = base.Animate(dt);
            float goal = on ? 1f : 0f;
            for (float left = Math.Min(dt, 0.05f); left > 0; left -= 0.008f)
            {
                float h = Math.Min(left, 0.008f);
                vel += ((goal - onT) * 520f - vel * 24f) * h;
                onT += vel * h;
            }
            if (!Animator.Enabled || (Math.Abs(goal - onT) < 0.004f && Math.Abs(vel) < 0.05f)) { onT = goal; vel = 0; } else more = true;
            return more;
        }

        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; Theme.Hq(g);
            float w = Theme.S(42), h = Theme.S(24);
            var track = new RectangleF(1, (Height - h) / 2, w, h);
            HatPanel.DrawSmall(g, track, onT);
            Theme.Draw(g, Text, Theme.F(9.5f), Theme.Text, new RectangleF(w + Theme.S(10), 0, Width - w - Theme.S(10), Height), StringAlignment.Near);
            DrawFocus(g, new RectangleF(track.X - 1, track.Y - Theme.S(2), Width - 2, track.Height + Theme.S(4)), Theme.S(9));
        }
    }

    /// <summary>Koyu ipucu balonu.</summary>
    internal sealed class DarkTip : ToolTip
    {
        public DarkTip()
        {
            OwnerDraw = true;
            BackColor = Theme.CardHi; ForeColor = Theme.Text;
            Draw += (s, e) => { e.DrawBackground(); e.DrawBorder(); e.DrawText(TextFormatFlags.Left | TextFormatFlags.VerticalCenter); };
        }
    }

    /// <summary>Koyu temalı açılır liste.</summary>
    internal sealed class DarkCombo : ComboBox
    {
        public DarkCombo()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.Card;
            ForeColor = Theme.Text;
            Font = Theme.F(9f);
            ItemHeight = Theme.S(20);
            IntegralHeight = false;
            MaxDropDownItems = 16;
        }

        /// <summary>Çerçeveyi ve oku Windows açık renkle çizer; üstüne temaya uygunu çizilir.</summary>
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0xF && m.Msg != 0x317 && m.Msg != 0x318) return; // WM_PAINT, WM_PRINT, WM_PRINTCLIENT
            using (var g = m.Msg == 0xF ? Graphics.FromHwnd(Handle) : Graphics.FromHdc(m.WParam))
            {
                int bw = SystemInformation.VerticalScrollBarWidth + 2;
                using (var b = new SolidBrush(Theme.Card)) g.FillRectangle(b, Width - bw, 0, bw, Height);
                using (var p = new Pen(Theme.Card, 5)) g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var corner = new GraphicsPath())
                using (var bg = new SolidBrush(Theme.Bg))
                using (var round = Theme.Round(new RectangleF(0.5f, 0.5f, Width - 2, Height - 2), Theme.S(9)))
                {
                    corner.AddRectangle(new Rectangle(-1, -1, Width + 2, Height + 2));
                    corner.AddPath(round, false);
                    g.FillPath(bg, corner);
                    using (var pen = new Pen(Focused ? Theme.Amp : Theme.Line)) g.DrawPath(pen, round);
                }
                float cx = Width - bw / 2f - 1, cy = Height / 2f + Theme.S(1), a = Theme.S(3.5f);
                using (var pen = new Pen(Enabled ? Theme.Text : Theme.Muted, Theme.S(1.4f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(pen, new[] { new PointF(cx - a, cy - a / 2), new PointF(cx, cy + a / 2), new PointF(cx + a, cy - a / 2) });
            }
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool edit = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool sel = (e.State & DrawItemState.Selected) != 0 && !edit;
            using (var b = new SolidBrush(sel ? Theme.CardHi : Theme.Card)) e.Graphics.FillRectangle(b, e.Bounds);
            Color fg = !Enabled ? Theme.Muted : Theme.Text;
            var r = new Rectangle(e.Bounds.X + Theme.S(6), e.Bounds.Y, e.Bounds.Width - Theme.S(8), e.Bounds.Height);
            TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font, r, fg,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>Koyu sağ tık / tepsi menüsü renkleri.</summary>
    internal sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Card; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Card; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Card; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Card; } }
        public override Color MenuBorder { get { return Theme.Line; } }
        public override Color MenuItemBorder { get { return Theme.Line; } }
        public override Color MenuItemSelected { get { return Theme.CardHi; } }
        public override Color MenuItemSelectedGradientBegin { get { return Theme.CardHi; } }
        public override Color MenuItemSelectedGradientEnd { get { return Theme.CardHi; } }
        public override Color MenuItemPressedGradientBegin { get { return Theme.CardHi; } }
        public override Color MenuItemPressedGradientEnd { get { return Theme.CardHi; } }
        public override Color SeparatorDark { get { return Theme.Line; } }
        public override Color SeparatorLight { get { return Theme.Card; } }
    }

    internal sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer() : base(new DarkMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = !e.Item.Enabled ? Theme.Muted : Theme.Text;
            // Açıklama (kısayol metni) sağa yaslı değil, sabit bir sütunda sola yaslı ve soluk çizilsin
            var mi = e.Item as ToolStripMenuItem;
            if (mi != null && mi.Tag is int && !string.IsNullOrEmpty(mi.ShortcutKeyDisplayString) && e.Text == mi.ShortcutKeyDisplayString)
            {
                int x = (int)mi.Tag;
                e.TextColor = mi.Selected ? Theme.Text : Theme.Muted;
                e.TextFormat = (e.TextFormat & ~TextFormatFlags.Right) | TextFormatFlags.Left;
                e.TextRectangle = new Rectangle(x, e.TextRectangle.Y, Math.Max(Theme.S(20), mi.Width - x - Theme.S(8)), e.TextRectangle.Height);
            }
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Muted;
            base.OnRenderArrow(e);
        }
    }

    /// <summary>Koyu temalı onay penceresi.</summary>
    internal sealed class DarkDialog : Form
    {
        private DarkDialog(string title, string body, string okText, string cancelText)
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            BackColor = Theme.Card;
            Font = Theme.F(9f);
            int w = Theme.S(430);
            Size bodySize;
            using (var g = CreateGraphics())
                bodySize = Size.Ceiling(g.MeasureString(body, Theme.F(9.25f), w - Theme.S(48)));
            ClientSize = new Size(w, Theme.S(120) + bodySize.Height);

            var titleLbl = new Label { Text = title, UseCompatibleTextRendering = true, Font = Theme.N(14f), ForeColor = Theme.Text, AutoSize = false,
                Location = new Point(Theme.S(24), Theme.S(18)), Size = new Size(w - Theme.S(48), Theme.S(28)) };
            var bodyLbl = new Label { Text = body, UseCompatibleTextRendering = true, Font = Theme.F(9.25f), ForeColor = Theme.Muted, AutoSize = false,
                Location = new Point(Theme.S(24), Theme.S(52)), Size = new Size(w - Theme.S(48), bodySize.Height + Theme.S(4)) };
            var ok = new FlatButton(okText, true) { BackColor = Theme.Card, Size = new Size(Theme.S(130), Theme.S(36)) };
            ok.Location = new Point(w - Theme.S(24) - ok.Width, ClientSize.Height - Theme.S(54));
            ok.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            Controls.Add(titleLbl); Controls.Add(bodyLbl); Controls.Add(ok);
            if (cancelText != null)
            {
                var cancel = new FlatButton(cancelText, false) { BackColor = Theme.Card, Size = new Size(Theme.S(100), Theme.S(36)) };
                cancel.Location = new Point(ok.Left - Theme.S(10) - cancel.Width, ok.Top);
                cancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };
                Controls.Add(cancel);
            }
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) { DialogResult = DialogResult.Cancel; Close(); } };
        }

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; } // CS_DROPSHADOW
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var pen = new Pen(Theme.Line)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        public static bool Ask(IWin32Window owner, string title, string body, string okText, string cancelText)
        {
            using (var d = new DarkDialog(title, body, okText, cancelText))
            {
                if (owner == null) d.StartPosition = FormStartPosition.CenterScreen;
                return d.ShowDialog(owner) == DialogResult.OK;
            }
        }
    }
}
